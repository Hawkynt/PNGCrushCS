using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Ivr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ivr;

[TestFixture]
public sealed class IvrContainerTests {

  [Test]
  [Category("Unit")]
  public void RecordAndCollectionExposeRealMediaStreamsAndPackets() {
    foreach (var file in new[] { _Record(), _Collection(_Record()) }) {
      Assert.That(IvrContainer.MatchesSignature(file), Is.True);
      var container = IvrContainer.FromBytes(file);
      var streams = IvrContainer.Streams(container);
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("RV10")));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("cook")));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(44100));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ivr));
      Assert.That(IvrContainer.Metadata(container).Title, Is.EqualTo("Recording"));
      var packets = IvrContainer.ReadPackets(container).ToArray();
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, 20 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
      Assert.That(IvrContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
      Assert.That(VideoFormatRegistry.AllFormats.Single(f => f.Name == "Ivr").MatchesSignature!(file), Is.True);
      file[0] ^= 1;
      Assert.That(IvrContainer.MatchesSignature(file), Is.Not.True);
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPacketReportsErrorAfterCompletePackets() {
    var file = _Record()[..^10];
    using var packets = IvrContainer.ReadPackets(IvrContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void RemuxKeepsAudioAndVideoAndSliceBoundaries() {
    var original = IvrContainer.FromBytes(_Record());
    var streams = IvrContainer.Streams(original);
    CodedPacket[] packets = [
      new(0, new byte[] { 1, 2, 3, 4 }, 10, FragmentOffsets: new[] { 0, 2 }),
      new(1, new byte[] { 5, 6 }, 20),
    ];
    var file = VideoIO.Mux<IvrWriter>(streams, packets, IvrContainer.Metadata(original));
    var roundTrip = IvrContainer.FromBytes(file);
    var actual = IvrContainer.ReadPackets(roundTrip).ToArray();
    Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(actual.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, 20 }));
    Assert.That(actual[0].FragmentOffsets, Is.EqualTo(new[] { 0, 2 }));
    Assert.That(IvrContainer.Metadata(roundTrip).Title, Is.EqualTo("Recording"));
  }

  [Test]
  [Category("Unit")]
  public void ImpossiblePropertyLengthIsRejected() {
    var file = _Record();
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(10), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => IvrContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void SingleDescriptionMltiAndRawPropertiesSurviveFormatSpecificRemux() {
    var original = IvrContainer.FromBytes(_Record(mlti: true));
    Assert.That(IvrContainer.Streams(original)[0].Codec, Is.EqualTo(CodecTag.FromCharacters("RV10")));
    var writer = IvrWriter.Create(original);
    foreach (var packet in IvrContainer.ReadPackets(original))
      writer.WritePacket(packet);
    var copy = IvrContainer.FromBytes(writer.Finish());
    Assert.That(copy.Properties.Select(p => p.Key), Is.EqualTo(original.Properties.Select(p => p.Key)));
    Assert.That(copy.Properties.Select(p => p.Value.ToArray()), Is.EqualTo(original.Properties.Select(p => p.Value.ToArray())));
    Assert.That(copy.Properties.Select(p => p.KeyBytes!.Value.ToArray()), Is.EqualTo(original.Properties.Select(p => p.KeyBytes!.Value.ToArray())));
    Assert.That(copy.StreamProperties[0].Select(p => p.Value.ToArray()),
      Is.EqualTo(original.StreamProperties[0].Select(p => p.Value.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void LargeFrameUsesLongFragmentNumbersWithoutLosingSlices() {
    var original = IvrContainer.FromBytes(_Record());
    var data = Enumerable.Range(0, 70000).Select(i => (byte)i).ToArray();
    var file = VideoIO.Mux<IvrWriter>(IvrContainer.Streams(original),
      [new CodedPacket(0, data, 10, FragmentOffsets: new[] { 0, 35000 })]);
    var packet = IvrContainer.ReadPackets(IvrContainer.FromBytes(file)).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(data));
    Assert.That(packet.FragmentOffsets, Is.EqualTo(new[] { 0, 35000 }));
  }

  [Test]
  [Category("Unit")]
  public void UnknownStreamOrdinalAndInvalidDataOffsetAreRejected() {
    var file = _Record();
    var marker = file.AsSpan().IndexOf(new byte[] { 8, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 10 });
    Assert.That(marker, Is.GreaterThanOrEqualTo(8));
    var badOffset = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt64BigEndian(badOffset.AsSpan(marker - 8), ulong.MaxValue);
    Assert.Throws<InvalidDataException>(() => IvrContainer.FromBytes(badOffset));
    BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(marker + 14), 2);
    Assert.Throws<InvalidDataException>(() => IvrContainer.ReadPackets(IvrContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void IncompleteFragmentAtEndMarkerIsDropped() {
    // A recording that stops mid-picture (SherwinWilliamsCommercial.ivr in the public corpus does)
    // loses that picture and keeps everything before it, as FFmpeg's demuxer does.
    var file = _Record(firstPayload: new byte[] { 0, 1, 0x40, 4, 0x40, 0, 1, 0xAA });
    var packets = IvrContainer.ReadPackets(IvrContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1 }));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedRecordsFailCleanly() {
    var original = _Record();
    var random = new Random(1483);
    for (var trial = 0; trial < 400; ++trial) {
      var file = (byte[])original.Clone();
      if (trial % 4 == 0)
        file = file[..random.Next(file.Length)];
      else
        for (var flips = random.Next(1, 6); flips > 0; --flips)
          file[random.Next(file.Length)] ^= (byte)(1 << random.Next(8));
      if (trial % 7 == 0 && file.Length > 20)
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(random.Next(file.Length - 4)), 0xFFFFFFF0);
      try {
        var container = IvrContainer.FromBytes(file);
        _ = IvrContainer.Streams(container);
        _ = IvrContainer.ReadPackets(container).ToArray();
      } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      }
    }
  }

  private static byte[] _Record(bool mlti = false, byte[]? firstPayload = null) {
    using var output = new MemoryStream();
    output.Write(".REC"u8);
    output.WriteByte(0);
    _U32(output, 3);
    _Property(output, 3, "StreamCount", [0, 0, 0, 2]);
    _Property(output, 4, "UnknownBinary", [0x00, 0xFE, 0xC0]);
    _Property(output, 5, "Title", "Recording"u8.ToArray());

    var video = new byte[34];
    BinaryPrimitives.WriteUInt32BigEndian(video, 34);
    "VIDORV10"u8.CopyTo(video.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(video.AsSpan(12), 16);
    BinaryPrimitives.WriteUInt16BigEndian(video.AsSpan(14), 8);
    BinaryPrimitives.WriteUInt32BigEndian(video.AsSpan(22), 25u << 16);
    if (mlti) {
      using var wrapper = new MemoryStream();
      wrapper.Write("MLTI"u8);
      wrapper.Write(new byte[] { 0, 1, 0, 0, 0, 1 });
      _U32(wrapper, (uint)video.Length);
      wrapper.Write(video);
      video = wrapper.ToArray();
    }
    var audio = new byte[72];
    ".ra"u8.CopyTo(audio);
    audio[3] = 0xFD;
    BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(4), 5);
    BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(54), 44100);
    BinaryPrimitives.WriteUInt16BigEndian(audio.AsSpan(60), 2);
    "cook"u8.CopyTo(audio.AsSpan(0x42));
    foreach (var (mime, opaque) in new[] { ("video/x-pn-realvideo", video), ("audio/x-pn-realaudio", audio) }) {
      output.WriteByte(1);
      _U32(output, 2);
      _Property(output, 5, "MimeType", Encoding.ASCII.GetBytes(mime));
      _Property(output, 4, "OpaqueData", opaque);
    }

    output.WriteByte(6);
    output.Write(new byte[12]);
    _U64(output, (ulong)output.Position + 8);
    output.WriteByte(8);
    _U64(output, 0);
    _Packet(output, 0, 10, firstPayload ?? [0x40, 0, 1, 2, 3]);
    _Packet(output, 1, 20, [4, 5]);
    output.WriteByte(7);
    _U64(output, 0);
    return output.ToArray();
  }

  private static byte[] _Collection(byte[] record) {
    using var output = new MemoryStream();
    output.Write(".R1M"u8);
    output.Write(new byte[] { 0, 1, 1 });
    _U32(output, 0);
    output.Write(new byte[5]);
    _U64(output, (ulong)output.Position + 16);
    _U64(output, 0);
    output.WriteByte(1);
    _U32(output, 0);
    output.WriteByte(2);
    output.Write(new byte[16]);
    output.Write(record);
    return output.ToArray();
  }

  private static void _Packet(Stream output, ushort index, uint timestamp, byte[] payload) {
    output.WriteByte(2);
    _U32(output, timestamp);
    output.WriteByte((byte)(index >> 8));
    output.WriteByte((byte)index);
    _U32(output, 0);
    _U32(output, (uint)payload.Length);
    _U32(output, 0);
    output.Write(payload);
  }

  private static void _Property(Stream output, byte type, string key, byte[] value) {
    output.WriteByte(type);
    var bytes = Encoding.ASCII.GetBytes(key);
    _U32(output, (uint)bytes.Length);
    output.Write(bytes);
    _U32(output, (uint)value.Length);
    output.Write(value);
  }

  private static void _U32(Stream output, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    output.Write(bytes);
  }

  private static void _U64(Stream output, ulong value) {
    Span<byte> bytes = stackalloc byte[8];
    BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
    output.Write(bytes);
  }
}
