using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class AgmVideoCodecTests {
  private static MediaStreamInfo _Stream(int variant, int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters($"AGM{variant}"),
    Handler = CodecTag.FromCharacters($"AGM{variant}"), BitsPerPixel = 24,
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  private static byte[] _Raw(params byte[] payload) {
    var data = new byte[12 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), data.Length - 8);
    payload.CopyTo(data, 12);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void GivenRgbDifferences_WhenDecoded_ThenRowsAndChannelsAreRestored() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(10, 20, 30, 250, 5, 226), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 4, 25, 0, 10, 20, 30 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenYuvDifferences_WhenDecoded_ThenPlanesAreRestored() {
    var decoder = AgmVideoDecoder.Create(_Stream(5, 2, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(10, 20, 30, 40, 50, 60), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 30, 40, 10, 20, 50, 60 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenInterChain_WhenDecoded_ThenReferenceIsPreserved() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 2));
    Assert.That(decoder.TryDecode(new(0, _Raw(1, 2, 3, 4, 5, 6), IsKeyFrame: true), out var first), Is.True);
    for (var i = 0; i < 32; ++i) {
      Assert.That(decoder.TryDecode(new(0, _Raw(2, 0, 0, 0x77, 0, 0, 0, 0)), out var next), Is.True);
      Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
    }
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [TestCase(0, 128)]
  [TestCase(1, 128)]
  [TestCase(2, 128)]
  [TestCase(3, 0)]
  [TestCase(6, 128)]
  [TestCase(7, 0)]
  [Category("Unit")]
  public void GivenZeroDct_WhenDecoded_ThenVariantBiasAndCropAreApplied(int variant, int expected) {
    var stream = _Stream(variant, 13, 11);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = AgmVideoDecoder.Create(stream);
    // One 10-bit skip code (prefix 4/3), covers all coefficients of each plane.
    var data = new byte[38];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 30);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 16);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 16);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 50);
    for (var i = 0; i < 3; ++i) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20 + i * 4), 2);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32 + i * 2), 0x1FFC);
    }
    Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(13 * 11 + 2 * 7 * 6));
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingReferenceOrTruncatedKey_WhenDecoded_ThenRejected() {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 1));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Raw()), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Raw(1, 2), IsKeyFrame: true), out _));
  }

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenBgrPictures_WhenEncodedAndMuxed_ThenRegistryDecodesExactly(int width, int height) {
    var encoder = AgmVideoEncoder.Create(_Stream(4, width, height));
    var pixels = new byte[width * height * 3];
    new Random(1511).NextBytes(pixels);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    Assert.That(VideoFormatRegistry.DecodeFrames(avi).Single().Image.PixelData, Is.EqualTo(pixels));
  }

  private sealed class _Bits {
    private readonly List<byte> _bytes = [];
    private int _position;
    public void Put(uint value, int count) {
      for (var i = 0; i < count; ++i, ++this._position) {
        if ((this._position & 7) == 0)
          this._bytes.Add(0);
        this._bytes[^1] |= (byte)(((value >> i) & 1) << (this._position & 7));
      }
    }
    public byte[] Bytes => this._bytes.ToArray();
  }

  private static byte[] _Huffman(bool indexed) {
    var bits = new _Bits();
    bits.Put(3, 32);
    bits.Put(indexed ? 1u : 0u, 1);
    bits.Put(0, 1);
    if (indexed) {
      bits.Put(1, 3);
      bits.Put(0, 4);
      bits.Put(2, 4);
    }
    for (var i = 0; i < 256; ++i)
      bits.Put(i < 4 ? indexed ? 1u : 2u : 0u, indexed ? 3 : 4);
    // Four equally long leaves: 1, 2, 3 traverse right/right, left/left, left/right.
    bits.Put(3, 2);
    bits.Put(0, 2);
    bits.Put(2, 2);
    var payload = bits.Bytes;
    var packet = new byte[8 + payload.Length];
    BinaryPrimitives.WriteInt32LittleEndian(packet, 1);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), payload.Length);
    payload.CopyTo(packet, 8);
    return packet;
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenHuffmanLengthTable_WhenDecoded_ThenRgbDifferencesAreRecovered(bool indexed) {
    var decoder = AgmVideoDecoder.Create(_Stream(4, 1, 1));
    Assert.That(decoder.TryDecode(new(0, _Huffman(indexed), IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [TestCase(0)]
  [TestCase(1)]
  [Category("Unit")]
  public void GivenLegacyHuffman_WhenDecoded_ThenUnsupportedModeIsNamed(int variant) {
    var decoder = AgmVideoDecoder.Create(_Stream(variant, 16, 16));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Huffman(false), IsKeyFrame: true), out _));
  }

  private static byte[] _Plane(int blocksWide, int blocksHigh, bool rowMajor, bool key) {
    var bits = new _Bits();
    for (var y = 0; y < blocksHigh; ++y)
      for (var i = 0; i < blocksWide * 64; ++i) {
        var coefficient = rowMajor ? i / blocksWide : i % 64;
        if (key && coefficient == 0) {
          bits.Put(1, 3);
          bits.Put(1, 1);
        } else {
          bits.Put(0, 3);
          if (!rowMajor)
            bits.Put(0, 4);
        }
      }
    return bits.Bytes;
  }

  private static byte[] _Dct(bool rowMajor, bool key, bool motion) {
    var y = _Plane(2, 2, rowMajor, key);
    var uv = _Plane(1, 1, rowMajor, key);
    var vectors = motion ? new byte[1] : [];
    var packet = new byte[32 + vectors.Length + y.Length + uv.Length * 2];
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4), packet.Length - 8);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8), motion ? -16 : 16);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), rowMajor ? -16 : 16);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16), 50);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(20), y.Length);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(24), uv.Length);
    BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(28), uv.Length);
    y.CopyTo(packet, 32 + vectors.Length);
    uv.CopyTo(packet, 32 + vectors.Length + y.Length);
    uv.CopyTo(packet, 32 + vectors.Length + y.Length + uv.Length);
    return packet;
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenDctReference_WhenZeroMotionAndResidualDecoded_ThenReferenceDoesNotDrift(bool rowMajor) {
    var decoder = AgmVideoDecoder.Create(_Stream(7, 16, 16));
    Assert.That(decoder.TryDecode(new(0, _Dct(rowMajor, true, false), IsKeyFrame: true), out var first), Is.True);
    Assert.That(first.PixelData.Distinct().Count(), Is.GreaterThan(1));
    for (var i = 0; i < 32; ++i) {
      Assert.That(decoder.TryDecode(new(0, _Dct(rowMajor, false, (i & 1) == 0)), out var next), Is.True);
      Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
    }
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [TestCase(6)]
  [TestCase(7)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void GivenConstructedAvi_WhenFfmpegDecodes_ThenEveryFrameMatches(int variant) {
    FFmpegOracle.RequireAvailable();
    var stream = _Stream(variant, 16, 16);
    var rgb = variant == 4;
    var raw = variant is 4 or 5;
    var frameBytes = 16 * 16 * (rgb ? 3 : 1) + (rgb ? 0 : 128);
    var key = raw ? _Raw(Enumerable.Range(0, frameBytes).Select(i => (byte)(i * 13 + 7)).ToArray()) : _Dct(true, true, false);
    var delta = raw ? _Raw((byte)(frameBytes / 4), 0, 0, 0x77, 0, 0, 0, 0) : _Dct(true, false, true);
    var packets = new List<CodedPacket> { new(0, key, IsKeyFrame: true) };
    for (var i = 1; i < 32; ++i)
      packets.Add(new(0, delta));
    var avi = VideoIO.Mux<AviWriter>([stream], packets);
    var expected = VideoFormatRegistry.DecodeFrames(avi).SelectMany(f => f.Image.PixelData).ToArray();
    Assert.That(expected.Length, Is.EqualTo(frameBytes * packets.Count));
    var directory = Directory.CreateTempSubdirectory("agm-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, avi);
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 16, 16, packets.Count, rgb ? "bgr24" : "yuv420p", frameBytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      directory.Delete(true);
    }
  }
}
