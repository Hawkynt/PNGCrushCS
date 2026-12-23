using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.M95;

namespace Hawkynt.FileFormats.Video.Tests.Formats.M95;

[TestFixture]
public sealed class M95ContainerTests {

  internal static byte[] Fixture(int blocks = 1) {
    var file = new byte[4096 + blocks * 2048];
    for (var i = 0; i < blocks; ++i) {
      var index = file.AsSpan(i * 4, 4);
      BinaryPrimitives.WriteUInt16LittleEndian(index, (ushort)(2 + i));
      index[2] = 1;
      index[3] = 2;
      var block = file.AsSpan(4096 + i * 2048, 2048);
      BinaryPrimitives.WriteUInt32LittleEndian(block, 92);
      BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 96);
      BinaryPrimitives.WriteUInt32LittleEndian(block[56..], 920);
      BinaryPrimitives.WriteUInt32LittleEndian(block[60..], 0x12345678);
      BinaryPrimitives.WriteUInt32LittleEndian(block[64..], 869);
      BinaryPrimitives.WriteUInt32LittleEndian(block[80..], 100);
      new byte[] { 0, 0, 0x88, (byte)(11 + i), 0, 0, 0x33, (byte)(22 + i) }.CopyTo(block[92..]);
      block[100] = (byte)(i % 2 == 0 ? 1 : 0);
      block.Slice(101, 768).Fill((byte)(42 + i));
      var wave = block[869..];
      "RIFF"u8.CopyTo(wave);
      BinaryPrimitives.WriteUInt32LittleEndian(wave[4..], 40);
      "WAVEfmt "u8.CopyTo(wave[8..]);
      BinaryPrimitives.WriteUInt32LittleEndian(wave[16..], 16);
      BinaryPrimitives.WriteUInt16LittleEndian(wave[20..], 1);
      BinaryPrimitives.WriteUInt16LittleEndian(wave[22..], 1);
      BinaryPrimitives.WriteUInt32LittleEndian(wave[24..], 22050);
      BinaryPrimitives.WriteUInt32LittleEndian(wave[28..], 22050);
      BinaryPrimitives.WriteUInt16LittleEndian(wave[32..], 1);
      BinaryPrimitives.WriteUInt16LittleEndian(wave[34..], 8);
      "data"u8.CopyTo(wave[36..]);
      BinaryPrimitives.WriteUInt32LittleEndian(wave[40..], 4);
      new byte[] { 128, 129, 127, 128 }.CopyTo(wave[44..]);
      block[920] = 0xAB;
    }
    return file;
  }

  [Test]
  [Category("Unit")]
  public void IndexedPicturesAndWavePayloadHaveIndependentTimingAndPaletteChanges() {
    var file = Fixture(2);
    var container = M95Container.FromBytes(file);
    var streams = M95Container.Streams(container);
    var packets = M95Container.ReadPackets(container).ToArray();
    var video = packets.Where(p => p.StreamIndex == 0).ToArray();
    var audio = packets.Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.M95));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("m95"));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(4));
      Assert.That(streams[0].TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(video.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2, 3 }));
      Assert.That(video[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0x88, 11 }));
      Assert.That(video[1].Data.ToArray()[..5], Is.EqualTo(new byte[] { 1, 0, 0, 0x33, 22 }));
      Assert.That(video[1].Data.Length, Is.EqualTo(5 + 768));
      Assert.That(M95Container.PaletteForPacket(video[0]).IsEmpty, Is.True);
      Assert.That(M95Container.PaletteForPacket(video[1]).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)42, 768)));
      Assert.That(M95Container.PaletteForPacket(video[2]).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)43, 768)));
      Assert.That(M95Container.PaletteForPacket(video[3]).IsEmpty, Is.True);
      Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 4 }));
      Assert.That(audio.Select(p => p.Duration), Is.EqualTo(new long?[] { 4, 4 }));
      Assert.That(audio[0].Data.ToArray(), Is.EqualTo(new byte[] { 128, 129, 127, 128 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesOpaqueBlockBytesAndRejectsChangedOrMissingPackets() {
    var file = Fixture(2);
    var container = M95Container.FromBytes(file);
    var streams = M95Container.Streams(container);
    var packets = M95Container.ReadPackets(container).ToArray();
    Assert.That(VideoIO.Mux<M95Writer>(streams, packets), Is.EqualTo(file));

    var changed = packets.ToArray();
    changed[1] = changed[1] with { Data = new byte[] { 9, 8, 7, 6 } };
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<M95Writer>(streams, changed));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<M95Writer>(streams, packets.SkipLast(1)));
    // A picture without a template starts a new block; one too short for its palette flag is refused.
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<M95Writer>(streams,
      [new CodedPacket(0, new byte[] { 1, 2 })]));
  }

  [Test]
  [Category("Unit")]
  public void PaletteTravelsInsideThePicturePacketThroughAnotherMuxer() {
    var container = M95Container.FromBytes(Fixture());
    var streams = M95Container.Streams(container);
    var packets = M95Container.ReadPackets(container).ToArray();
    Assert.That(M95Container.PaletteForPacket(packets[1]).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)42, 768)));

    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = streams[0].Codec, Width = 320, Height = 192, TimeBase = new Rational(1, 15),
    };
    var matroska = VideoIO.Mux<FileFormat.Matroska.MatroskaWriter>([video], packets.Where(p => p.StreamIndex == 0));
    var copied = FileFormat.Matroska.MatroskaContainer.ReadPackets(FileFormat.Matroska.MatroskaContainer.FromBytes(matroska), 0).ToArray();
    Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Where(p => p.StreamIndex == 0).Select(p => p.Data.ToArray())));
    Assert.That(M95Container.PaletteForPacket(copied[1]).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)42, 768)));

    var changed = packets.ToArray();
    changed[1] = changed[1] with { Data = M95Container.PicturePayload(new byte[] { 0, 0, 0x33, 22 }, new byte[768]) };
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<M95Writer>(streams, changed));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedSecondPictureDoesNotDiscardFirstCompletePicture() {
    var container = M95Container.FromBytes(Fixture()[..(4096 + 98)]);
    using var packets = M95Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 0x88, 11 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void DamagedIndexAndOverlappingPictureOffsetsAreRefused() {
    var file = Fixture();
    Assert.That(M95Container.MatchesSignature(file), Is.True);
    file[0] ^= 1;
    Assert.That(M95Container.MatchesSignature(file), Is.Not.True);
    file[0] = 1;
    Assert.Throws<InvalidDataException>(() => M95Container.FromBytes(file));

    file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4096 + 4), 92);
    var container = M95Container.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => M95Container.ReadPackets(container).ToArray());
  }
}
