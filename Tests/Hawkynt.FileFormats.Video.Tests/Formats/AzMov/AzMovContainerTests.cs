using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.AzMov;
using FileFormat.Core;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.AzMov;

[TestFixture]
public sealed class AzMovContainerTests {

  [Test]
  [Category("Unit")]
  public void SignatureDistinguishesGameMovFromQuickTime() {
    var file = _File(_Group(_Chunk(1, new byte[16])));
    Assert.That(AzMovContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.AzMov));
    Assert.That(AzMovContainer.MatchesSignature(new byte[] { 0, 0, 0, 20, 102, 116, 121, 112 }), Is.Not.True);
    file[0] ^= 1;
    Assert.That(AzMovContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void PaletteAndAudioStayWithTheirGroupsDuringRemux() {
    var palette = _Chunk(4, new byte[768]);
    var intra = _Chunk(1, new byte[16]);
    var changed = _Chunk(4, Enumerable.Repeat((byte)12, 768).ToArray());
    var skip = _Chunk(2, []);
    var pcm = new byte[] { 0, 128, 255 };
    var file = _File(_Group(palette, _Chunk(6, pcm), intra), _Group(changed, skip, _Chunk(6, [42])));
    var container = AzMovContainer.FromBytes(file);
    var streams = AzMovContainer.Streams(container);
    var packets = AzMovContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("azmov"));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(4));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(12, 1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 3 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(palette.Concat(intra).ToArray()));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(pcm));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(changed.Concat(skip).ToArray()));
      Assert.That(packets[2].IsKeyFrame, Is.False);
    });

    var remuxed = VideoIO.Mux<AzMovWriter>(streams, packets, AzMovContainer.Metadata(container));
    Assert.That(remuxed, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncationDoesNotHideEarlierCompleteGroups() {
    var file = _File(_Group(_Chunk(1, new byte[16])), _Group(_Chunk(5, [1, 2, 3])));
    var container = AzMovContainer.FromBytes(file[..^1]);
    using var packets = AzMovContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.PresentationTimestamp, Is.Zero);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunkIsRefusedByNumber() {
    var file = _File(_Group(_Chunk(7, [])));
    var container = AzMovContainer.FromBytes(file);
    Assert.That(() => AzMovContainer.ReadPackets(container).ToArray(),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("7"));
  }

  [Test]
  [Category("Unit")]
  public void HuffmanGroupExpandsLeastSignificantBitFirst() {
    var chunk = _Chunk(1, new byte[16]);
    // A complete 8-bit binary tree with leaves 0..255, internal nodes 256..510.
    var packed = new byte[2056 + chunk.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(packed, (uint)chunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 510);
    for (var n = 256; n <= 510; ++n) {
      var i = n - 256;
      BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(8 + n * 4), (ushort)(i * 2));
      BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(10 + n * 4), (ushort)(i * 2 + 1));
    }
    for (var i = 0; i < chunk.Length; ++i) {
      var value = chunk[i];
      for (var bit = 0; bit < 8; ++bit)
        packed[2056 + i] |= (byte)(((value >> bit) & 1) << (7 - bit));
    }
    var group = new byte[16 + packed.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(group, 0xEE9901CF);
    BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(6), (uint)chunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(10), (uint)packed.Length);
    packed.CopyTo(group, 16);
    var packet = AzMovContainer.ReadPackets(AzMovContainer.FromBytes(_File(group))).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(chunk));
  }

  [Test]
  [Category("Unit")]
  public void RawPaletteAndSkipDecodeWithoutMutatingPriorFrame() {
    var palette = new byte[768];
    palette[3] = 63;
    var updated = new byte[768];
    updated[4] = 63;
    var file = _File(_Group(_Chunk(4, palette), _Chunk(1, Enumerable.Repeat((byte)1, 16).ToArray())),
      _Group(_Chunk(4, updated), _Chunk(3, [])));
    var container = AzMovContainer.FromBytes(file);
    var decoder = AzMovVideoDecoder.Create(AzMovContainer.Streams(container)[0]);
    var packets = AzMovContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(Enumerable.Repeat((byte)1, 16).ToArray()));
      Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
      Assert.That(first.Palette![3], Is.EqualTo(255));
      Assert.That(second.Palette![3], Is.Zero);
      Assert.That(second.Palette![4], Is.EqualTo(255));
    });
  }

  [Test]
  [Category("Unit")]
  public void AllFourInterModesUseDocumentedDisplacementsAndRuns() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"),
      Width = 16, Height = 4,
    };
    var decoder = AzMovVideoDecoder.Create(stream);
    var indices = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
    var first = _Chunk(4, new byte[768]).Concat(_Chunk(1, indices)).ToArray();
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    // mode 3 literal, mode 0 current-frame copy left four pixels,
    // mode 2 previous-frame copy left four pixels, mode 1 skip one block.
    var inter = new byte[] { 0x63 }.Concat(Enumerable.Repeat((byte)99, 16))
      .Concat(new byte[] { 123, 191, 0x37, 1 }).ToArray();
    Assert.That(decoder.TryDecode(new(0, _Chunk(5, inter)), out var frame), Is.True);
    var expected = (byte[])indices.Clone();
    for (var y = 0; y < 4; ++y) {
      Array.Fill(expected, (byte)99, y * 16, 8);
      indices.AsSpan(y * 16 + 4, 4).CopyTo(expected.AsSpan(y * 16 + 8, 4));
    }
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void MalformedInterBlockIsRejected() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"), Width = 4, Height = 4,
    };
    var decoder = AzMovVideoDecoder.Create(stream);
    var first = _Chunk(4, new byte[768]).Concat(_Chunk(1, new byte[16])).ToArray();
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Chunk(5, [3, 1])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Chunk(5, [2, 0])), out _));
  }

  private static byte[] _File(params byte[][] groups) {
    var header = new byte[30];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAB12EF90);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)groups.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 12);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 4);
    header[12] = 123;
    return header.Concat(groups.SelectMany(g => g)).ToArray();
  }

  private static byte[] _Group(params byte[][] chunks) {
    var body = chunks.SelectMany(c => c).ToArray();
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xEE9901CF);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), (uint)body.Length);
    header[14] = 47;
    return header.Concat(body).ToArray();
  }

  private static byte[] _Chunk(ushort kind, byte[] payload) {
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0x0123FEDC);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), kind);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), (uint)payload.Length);
    header[10] = 99;
    return header.Concat(payload).ToArray();
  }
}
