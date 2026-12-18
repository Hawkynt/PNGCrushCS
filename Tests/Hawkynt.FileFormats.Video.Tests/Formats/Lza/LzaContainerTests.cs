using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lza;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lza;

[TestFixture]
public sealed class LzaContainerTests {

  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void PaletteAndLzoFramesRetainTimingAndDecodeExactLines(int version) {
    var palette = _Palette();
    // Two literal bytes, then a short overlapping match of length four, then end.
    var first = _Pixels(version, 0, 1, [2, 1, 2, 97, 0, 33, 0, 0]);
    var second = _Pixels(version, 1, 1, [3, 3, 4, 5, 33, 0, 0]);
    var bytes = _File(version, palette, first, second);
    var container = LzaContainer.FromBytes(bytes);
    var stream = LzaContainer.Streams(container).Single();
    var packets = LzaContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Lza));
      Assert.That(stream.CodecId, Is.EqualTo("LZANIM"));
      Assert.That(stream.Width, Is.EqualTo(3));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(1000, 40)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("LZA ")));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { (byte)version }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { null, 0, 40 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { null, 0, 40 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { null, 40, 40 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.All.False);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(palette));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(first));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(second));
      Assert.That(LzaContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Format == VideoFormat.Lza), Is.True);
      Assert.That(VideoFormatRegistry.Detect(new byte[bytes.Length]), Is.Not.EqualTo(VideoFormat.Lza));
    });

    var pictures = VideoIO.Decode(packets, stream, VideoFormatRegistry.CreateDecoder).Select(p => p.Image).ToArray();
    Assert.Multiple(() => {
      Assert.That(pictures, Has.Length.EqualTo(2));
      Assert.That(pictures[0].PixelData, Is.EqualTo(new byte[] { 1, 2, 1, 2, 1, 2 }));
      Assert.That(pictures[1].PixelData, Is.EqualTo(new byte[] { 1, 2, 1, 3, 4, 5 }));
      Assert.That(pictures[0].Palette![3..6], Is.EqualTo(new byte[] { 255, 130, 4 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void SparseUpdatesRetainSkippedPixelsAndPaletteChangesApplyToTheNextFrame() {
    var update = _Pixels(2, 0, 2, [1, 2, 7, 8, 2, 1, 9]);
    var palette = _Palette();
    palette[6] = 15;
    var container = LzaContainer.FromBytes(_File(2, _Palette(), _Pixels(2, 0, 1, [6, 1, 2, 3, 4, 5, 6, 33, 0, 0]), palette, update));
    var stream = LzaContainer.Streams(container).Single();
    var pictures = VideoIO.Decode(LzaContainer.ReadPackets(container), stream, VideoFormatRegistry.CreateDecoder).Select(p => p.Image).ToArray();
    Assert.That(pictures, Has.Length.EqualTo(2));
    Assert.That(pictures[0].Palette![3], Is.EqualTo(255));
    Assert.That(pictures[1].PixelData, Is.EqualTo(new byte[] { 1, 7, 8, 4, 5, 9 }));
    Assert.That(pictures[1].Palette![3], Is.EqualTo(60));
  }

  [Test]
  [Category("Unit")]
  public void Lzo1c9ReferenceVectorsDecodeExactly() {
    // Compressed with the independent LZO 2.10 lzo1c_9_compress implementation.
    // 600 alternating bytes exercise extended matches; 768 cycling bytes exercise
    // an extended literal run followed by a match with a two-byte distance.
    var first = Enumerable.Range(0, 600).Select(i => (byte)(1 + i % 2)).ToArray();
    var second = Enumerable.Range(0, 768).Select(i => (byte)(i & 255)).ToArray();
    byte[] firstCompressed = Convert.FromHexString("020102200000360200210000");
    byte[] secondCompressed = [0, 224, .. Enumerable.Range(0, 256).Select(i => (byte)i), 32, 0, 223, 0, 4, 33, 0, 0];
    foreach (var (expected, compressed) in new[] { (first, firstCompressed), (second, secondCompressed) }) {
      var bytes = _File(2, _Pixels(2, 0, 1, compressed));
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(9), 24);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(11), (ushort)(expected.Length / 24));
      var container = LzaContainer.FromBytes(bytes);
      var pictures = VideoIO.Decode(LzaContainer.ReadPackets(container), LzaContainer.Streams(container).Single(), VideoFormatRegistry.CreateDecoder).ToArray();
      Assert.That(pictures.Single().Image.PixelData, Is.EqualTo(expected));
    }
  }

  [Test]
  [Category("Unit")]
  public void BadFramingIsRefusedLazily() {
    var bytes = _File(2, _Pixels(2, 0, 1, [3, 1, 2, 3, 33, 0, 0]));
    Assert.Throws<InvalidDataException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(bytes[..^1])).ToArray());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(23), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(bytes)).ToArray());
    Assert.Throws<NotSupportedException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(_File(2, [3, 0, 0]))).ToArray());
    Assert.Throws<InvalidDataException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(_File(2, [2, 0, 0]))).ToArray());
    Assert.Throws<NotSupportedException>(() => LzaContainer.FromBytes(_File(3)));
    var extra = _File(2, _Pixels(2, 0, 1, [3, 1, 2, 3, 33, 0, 0]), _Pixels(2, 0, 1, [3, 1, 2, 3, 33, 0, 0]));
    BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(7), 1);
    Assert.Throws<InvalidDataException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(extra)).ToArray());
    BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(7), 3);
    Assert.Throws<InvalidDataException>(() => LzaContainer.ReadPackets(LzaContainer.FromBytes(extra)).ToArray());
    Assert.Throws<InvalidDataException>(() => LzaContainer.FromBytes(new byte[16]));
  }

  [TestCase(new byte[] { 2, 1, 2, 33, 0, 0 })] // partial line
  [TestCase(new byte[] { 3, 1, 2, 3 })] // no end marker
  [TestCase(new byte[] { 64, 0, 33, 0, 0 })] // before start
  [TestCase(new byte[] { 3, 1, 2, 3, 33, 0, 0, 0 })] // trailing input
  [Category("Unit")]
  public void InvalidLzoBlocksAreRefused(byte[] block) {
    var container = LzaContainer.FromBytes(_File(2, _Pixels(2, 0, 1, block)));
    var stream = LzaContainer.Streams(container).Single();
    Assert.Throws<InvalidDataException>(() => VideoIO.Decode(LzaContainer.ReadPackets(container), stream, VideoFormatRegistry.CreateDecoder).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void SparseOverrunAndUnknownMethodAreRefused() {
    var bad = LzaContainer.FromBytes(_File(2, _Pixels(2, 0, 2, [6, 1, 9])));
    Assert.Throws<InvalidDataException>(() => VideoIO.Decode(LzaContainer.ReadPackets(bad), LzaContainer.Streams(bad).Single(), VideoFormatRegistry.CreateDecoder).ToArray());
    var unknown = LzaContainer.FromBytes(_File(2, _Pixels(2, 0, 3, [0])));
    Assert.Throws<NotSupportedException>(() => VideoIO.Decode(LzaContainer.ReadPackets(unknown), LzaContainer.Streams(unknown).Single(), VideoFormatRegistry.CreateDecoder).ToArray());
  }

  [Test]
  [Category("Conformance")]
  public void OriginalCarSampleMatchesPublishedHeaderAndFirstRecordWhenAvailable() {
    var path = Environment.GetEnvironmentVariable("LZA_CAR01_SAMPLE");
    if (string.IsNullOrEmpty(path) || !File.Exists(path))
      Assert.Inconclusive("Set LZA_CAR01_SAMPLE to CAR01.LZA from the original LZANIM2.ZIP.");
    var bytes = File.ReadAllBytes(path!);
    var container = LzaContainer.FromBytes(bytes);
    var stream = LzaContainer.Streams(container).Single();
    var packets = LzaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(bytes, Has.Length.EqualTo(69892));
      Assert.That(stream.Width, Is.EqualTo(78));
      Assert.That(stream.Height, Is.EqualTo(29));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(72));
      Assert.That(packets, Has.Length.EqualTo(73));
      Assert.That(packets.Count(p => p.Duration == 40), Is.EqualTo(72));
      Assert.That(packets[0].Data.Length, Is.EqualTo(771));
      Assert.That(packets[1].Data.Length, Is.EqualTo(955));
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Lza));
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(packets[1].Data.Span[10..])).ToLowerInvariant(),
        Is.EqualTo("b5ca5401cbcd75b3d530bd45a23e8d0c96f2712e25841f43bf111fc8519383ba"));
      var firstPicture = VideoIO.Decode(packets.Take(2), stream, VideoFormatRegistry.CreateDecoder).Last().Image;
      Assert.That(firstPicture.PixelData, Has.Length.EqualTo(2262));
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(firstPicture.PixelData)).ToLowerInvariant(),
        Is.EqualTo("3382407160d41b89178cad4ec30ba5e5a6a0734ed408d8608945a2e4332f622c"));
      Array.Clear(bytes, 0, 16);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.Not.EqualTo(VideoFormat.Lza));
    });
  }

  private static byte[] _Palette() {
    var record = new byte[771];
    record[0] = 2;
    record[1] = 1;
    record[6] = 63;
    record[7] = 32;
    record[8] = 1;
    return record;
  }

  private static byte[] _Pixels(int version, ushort skip, byte method, byte[] block) {
    var at = version == 1 ? 5 : 6;
    var record = new byte[at + 4 + block.Length];
    record[0] = 1;
    record[1] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(3), skip);
    if (version != 1)
      record[5] = method;
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(at), (uint)block.Length);
    block.CopyTo(record, at + 4);
    return record;
  }

  private static byte[] _File(int version, params byte[][] records) {
    var header = new byte[17];
    "LZANIM"u8.CopyTo(header);
    header[6] = (byte)version;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(7), (ushort)records.Count(r => r.Length > 0 && r[0] == 1));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(9), 3);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(11), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(13), 40);
    return [.. header, .. records.SelectMany(r => r)];
  }
}
