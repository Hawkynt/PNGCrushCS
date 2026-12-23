using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.IgCodec.Tests;

/// <summary>IgCodec against packets and pictures captured from the vendor driver, plus its refusals.</summary>
[TestFixture]
public sealed class IgCodecVideoCodecTests {

  private const int _WIDTH = 16;
  private const int _HEIGHT = 8;

  private static MediaStreamInfo _Stream(string fourCC, int width = _WIDTH, int height = _HEIGHT, MediaStreamKind kind = MediaStreamKind.Video) => new() {
    Index = 0,
    Kind = kind,
    Codec = CodecTag.FromCharacters(fourCC),
    Width = width,
    Height = height,
    BitsPerPixel = 16,
  };

  private static CodedPacket[] _Packets((bool Key, string Hex)[] vectors)
    => vectors.Select(v => new CodedPacket(0, Convert.FromHexString(v.Hex), IsKeyFrame: v.Key)).ToArray();

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

  /// <summary>The records a decoded picture holds, back in coded (bottom-up) order.</summary>
  private static byte[] _Records(RawImage frame) {
    int width = frame.Width, height = frame.Height, chroma = width / 2;
    var planes = frame.PixelData;
    var records = new byte[width * height * 2];
    var at = 0;
    for (var row = height - 1; row >= 0; --row)
      for (var x = 0; x < width; x += 2) {
        records[at++] = planes[width * height + row * chroma + x / 2];
        records[at++] = planes[row * width + x];
        records[at++] = planes[width * height + chroma * height + row * chroma + x / 2];
        records[at++] = planes[row * width + x + 1];
      }
    return records;
  }

  /// <summary>The driver's RGB output for a decoded picture: B,G,R,0 pixels in coded order. A pair no
  /// packet has written yet (record still zero, which no coded record is) is black, as in the driver.</summary>
  private static byte[] _VendorBgr(RawImage frame, int bytesPerPixel) {
    var records = _Records(frame);
    var result = new byte[frame.Width * frame.Height * bytesPerPixel];
    Span<byte> pair = stackalloc byte[8];
    for (int r = 0, o = 0; r < records.Length; r += 4) {
      if (records[r] == 0)
        pair.Clear();
      else
        IgCodecPairs.ToBgr(records.AsSpan(r, 4), pair);
      for (var p = 0; p < 2; ++p)
        for (var c = 0; c < bytesPerPixel; ++c)
          result[o++] = pair[p * 4 + c];
    }
    return result;
  }

  private static byte[] _DecodeAll(string fourCC, CodedPacket[] packets, Func<RawImage, byte[]> output, int width = _WIDTH, int height = _HEIGHT) {
    var decoder = IgCodecVideoDecoder.Create(_Stream(fourCC, width, height));
    using var all = new MemoryStream();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      all.Write(output(frame));
    }
    return all.ToArray();
  }

  private static byte[] _Swap16(byte[] data) {
    var result = (byte[])data.Clone();
    for (var i = 0; i + 1 < result.Length; i += 2)
      (result[i], result[i + 1]) = (result[i + 1], result[i]);
    return result;
  }

  [TestCase("IGC1", true)]
  [TestCase("IGC2", true)]
  [TestCase("IGC3", true)]
  [TestCase("IGC4", true)]
  [TestCase("igc2", true)]
  [TestCase("IGC5", false)]
  [TestCase("XIGC", false)]
  [Category("Unit")]
  public void AcceptsTheFourHandlersOnly(string fourCC, bool accepted) {
    Assert.Multiple(() => {
      Assert.That(IgCodecVideoDecoder.Accepts(_Stream(fourCC)), Is.EqualTo(accepted));
      Assert.That(IgCodecVideoEncoder.Accepts(_Stream(fourCC)), Is.EqualTo(accepted));
      Assert.That(IgCodecVideoDecoder.Accepts(_Stream(fourCC, kind: MediaStreamKind.Audio)), Is.False);
      Assert.That(VideoFormatRegistry.CanDecode(_Stream(fourCC)), Is.EqualTo(accepted));
    });
  }

  [Test]
  [Category("Unit")]
  public void CreateRefusesOddEmptyAndAbsurdGeometryBeforeAllocating() {
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => IgCodecVideoDecoder.Create(_Stream("IGC1", 15, 8)));
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC1", 0, 8)));
      Assert.Throws<NotSupportedException>(() => IgCodecVideoDecoder.Create(_Stream("IGC1", 65536, 65536)));
      Assert.Throws<NotSupportedException>(() => IgCodecVideoEncoder.Create(_Stream("IGC1", 65536, 65536)));
      Assert.Throws<NotSupportedException>(() => IgCodecVideoDecoder.Create(_Stream("IGC5")));
    });
  }

  [TestCase("IGC1", nameof(IgCodecVendorVectors.Igc1Rgb32), IgCodecVendorVectors.Igc1Rgb32Decoded32)]
  [TestCase("IGC2", nameof(IgCodecVendorVectors.Igc2Rgb32), IgCodecVendorVectors.Igc2Rgb32Decoded32)]
  [TestCase("IGC3", nameof(IgCodecVendorVectors.Igc3Rgb32), IgCodecVendorVectors.Igc3Rgb32Decoded32)]
  [TestCase("IGC4", nameof(IgCodecVendorVectors.Igc4Rgb32), IgCodecVendorVectors.Igc4Rgb32Decoded32)]
  [TestCase("IGC2", nameof(IgCodecVendorVectors.Igc2Uyvy), IgCodecVendorVectors.Igc2UyvyDecoded32)]
  [Category("Unit")]
  public void Decode_MatchesVendorRgb32Output(string fourCC, string vectors, string expected) {
    var packets = _Packets((((bool, string)[])typeof(IgCodecVendorVectors).GetField(vectors)!.GetValue(null)!));
    Assert.That(_Sha(_DecodeAll(fourCC, packets, f => _VendorBgr(f, 4))), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void Decode_MatchesVendorRgb24UyvyAndYuy2Output() {
    Assert.Multiple(() => {
      Assert.That(_Sha(_DecodeAll("IGC2", _Packets(IgCodecVendorVectors.Igc2Rgb24), f => _VendorBgr(f, 3))),
        Is.EqualTo(IgCodecVendorVectors.Igc2Rgb24Decoded24));
      Assert.That(_Sha(_DecodeAll("IGC2", _Packets(IgCodecVendorVectors.Igc2Uyvy), _Records)),
        Is.EqualTo(IgCodecVendorVectors.Igc2UyvyDecodedUyvy));
      // Every IGC4 packet here is a zlib stream the driver cut short; the tail comes from the
      // previous packet's buffer, as in the driver.
      Assert.That(_Sha(_DecodeAll("IGC4", _Packets(IgCodecVendorVectors.Igc4Yuy2), f => _Swap16(_Records(f)))),
        Is.EqualTo(IgCodecVendorVectors.Igc4Yuy2DecodedYuy2));
    });
  }

  private static RawImage _Bottom(byte[] raw, int frame, int bytesPerPixel, PixelFormat format, int width = _WIDTH, int height = _HEIGHT) {
    var stride = width * bytesPerPixel;
    var size = stride * height;
    var pixels = new byte[size];
    for (var row = 0; row < height; ++row)
      raw.AsSpan(frame * size + (height - 1 - row) * stride, stride).CopyTo(pixels.AsSpan(row * stride));
    if (format == PixelFormat.Rgb24)
      for (var i = 0; i < pixels.Length; i += 3)
        (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
    return new() { Width = width, Height = height, Format = format, PixelData = pixels };
  }

  private static byte[] _Unpack(byte[] packet, bool zlib) {
    var scratch = new byte[_WIDTH * _HEIGHT * 5];
    if (zlib) {
      using var input = new ZLibStream(new MemoryStream(packet), CompressionMode.Decompress);
      using var output = new MemoryStream();
      try {
        input.CopyTo(output);
      } catch (InvalidDataException) {
        // The driver's own packets may be cut short.
      }
      return output.ToArray();
    }
    return scratch[..FastLz.Decompress(packet, scratch)];
  }

  [TestCase("IGC1", 32)]
  [TestCase("IGC2", 32)]
  [TestCase("IGC2", 24)]
  [TestCase("IGC3", 32)]
  [TestCase("IGC4", 32)]
  [Category("Unit")]
  public void Encode_RgbMatchesVendorRecordsAndFastLzBytes(string fourCC, int bits) {
    var name = $"Igc{fourCC[3]}Rgb{bits}";
    var vendor = (((bool Key, string Hex)[])typeof(IgCodecVendorVectors).GetField(name)!.GetValue(null)!);
    var raw = Convert.FromHexString(bits == 32 ? IgCodecVendorVectors.Input32 : IgCodecVendorVectors.Input24);
    var encoder = IgCodecVideoEncoder.Create(_Stream(fourCC));
    var zlib = fourCC is "IGC3" or "IGC4";
    for (var i = 0; i < vendor.Length; ++i) {
      Assert.That(encoder.TryEncode(_Bottom(raw, i, bits / 8, bits == 32 ? PixelFormat.Bgra32 : PixelFormat.Rgb24), i, out var packet), Is.True);
      var expected = Convert.FromHexString(vendor[i].Hex);
      var records = _Unpack(packet.Data.ToArray(), zlib);
      var vendorRecords = _Unpack(expected, zlib);
      // Vendor zlib packets of incompressible pictures are cut short; compare what they carry.
      Assert.That(records[..vendorRecords.Length], Is.EqualTo(vendorRecords), $"picture {i}");
      if (!zlib)
        Assert.That(packet.Data.ToArray(), Is.EqualTo(expected), $"picture {i} FastLZ bytes");
    }
  }

  [Test]
  [Category("Unit")]
  public void Encode_PackedYuvMatchesVendorUyvyPath() {
    var raw = Convert.FromHexString(IgCodecVendorVectors.Input16);
    var encoder = IgCodecVideoEncoder.Create(_Stream("IGC2"));
    var decoder = IgCodecVideoDecoder.Create(_Stream("IGC2"));
    for (var i = 0; i < IgCodecVendorVectors.Igc2Uyvy.Length; ++i) {
      // The driver's input is UYVY in its own row order; hand the encoder the same picture as planes.
      var picture = decoder.TryDecode(new CodedPacket(0, _Uncompressed(raw.AsSpan(i * 256, 256))), out var frame) ? frame : null;
      Assert.That(encoder.TryEncode(picture!, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(Convert.FromHexString(IgCodecVendorVectors.Igc2Uyvy[i].Hex)), $"picture {i}");
    }
  }

  /// <summary>A FastLZ block that is one literal copy of the given bytes (zero bytes become markers, so replace them).</summary>
  private static byte[] _Uncompressed(ReadOnlySpan<byte> records) {
    var safe = records.ToArray();
    for (var i = 0; i < safe.Length; ++i)
      if (safe[i] == 0)
        safe[i] = 1;
    var output = new byte[FastLz.MaxCompressedLength(safe.Length)];
    return output[..FastLz.Compress(safe, output, 1)];
  }

  [Test]
  [Category("Unit")]
  public void FastLz_Level1MatchesUpstreamAndDecodes() {
    var records = _Unpack(Convert.FromHexString(IgCodecVendorVectors.Igc2Rgb32[1].Hex), zlib: false);
    var upstream = Convert.FromHexString(IgCodecVendorVectors.FastLzLevel1);
    var output = new byte[FastLz.MaxCompressedLength(records.Length)];
    Assert.Multiple(() => {
      Assert.That(FastLz.LevelOf(upstream), Is.EqualTo(1));
      Assert.That(output[..FastLz.Compress(records, output, 1)], Is.EqualTo(upstream));
      Assert.That(_Unpack(upstream, zlib: false), Is.EqualTo(records));
    });
  }

  private static byte[] _Gradient() {
    const int width = 320, height = 240;
    var raw = new byte[width * height * 4 * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 4;
        raw[at] = (byte)(x * 3);
        raw[at + 1] = (byte)(y * 2);
        raw[at + 2] = (byte)(x + y);
      }
    raw.AsSpan(0, width * height * 4).CopyTo(raw.AsSpan(width * height * 4));
    var s = 1u;
    for (var i = 40000; i < 90000; ++i) {
      s = s * 1103515245 + 12345;
      raw[width * height * 4 + i] = (byte)(s >> 16);
    }
    return raw;
  }

  [Test]
  [Category("Unit")]
  public void Encode_LargePictureUsesFarMatchesExactlyAsTheVendor() {
    var raw = _Gradient();
    var encoder = IgCodecVideoEncoder.Create(_Stream("IGC2", 320, 240));
    var packets = new CodedPacket[2];
    for (var i = 0; i < 2; ++i) {
      Assert.That(encoder.TryEncode(_Bottom(raw, i, 4, PixelFormat.Bgra32, 320, 240), i, out packets[i]), Is.True);
      Assert.That(_Sha(packets[i].Data.ToArray()), Is.EqualTo(IgCodecVendorVectors.Gradient320PacketHashes[i]), $"picture {i}");
    }
    Assert.That(_Sha(_DecodeAll("IGC2", packets, f => _VendorBgr(f, 4), 320, 240)), Is.EqualTo(IgCodecVendorVectors.Gradient320Decoded32));
  }

  [TestCase("IGC1")]
  [TestCase("IGC2")]
  [TestCase("IGC3")]
  [TestCase("IGC4")]
  [Category("Unit")]
  public void RoundTrip_PlanarYuvKeepsNonzeroSamples(string fourCC) {
    var random = new Random(1542);
    var encoder = IgCodecVideoEncoder.Create(_Stream(fourCC));
    var decoder = IgCodecVideoDecoder.Create(_Stream(fourCC));
    for (var i = 0; i < 3; ++i) {
      var planes = new byte[_WIDTH * _HEIGHT * 2];
      for (var j = 0; j < planes.Length; ++j)
        planes[j] = (byte)random.Next(1, 256);
      var picture = new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Yuv422P8, PixelData = planes };
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(planes));
      Assert.That(frame.ColorInfo!.Range, Is.EqualTo(RawColorRange.Full));
    }
    Assert.That(encoder.DescribeStream().Codec.ToString(), Is.EqualTo(fourCC));
    Assert.That(encoder.DescribeStream().BitsPerPixel, Is.EqualTo(16));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_RgbMarksUnchangedPairsAndRepeatsThem() {
    var encoder = IgCodecVideoEncoder.Create(_Stream("IGC2"));
    var decoder = IgCodecVideoDecoder.Create(_Stream("IGC2"));
    var pixels = Enumerable.Range(0, _WIDTH * _HEIGHT * 3).Select(i => (byte)((i * 7 + 3) | 1)).ToArray();
    var first = new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Bgr24, PixelData = pixels };
    var changed = (byte[])pixels.Clone();
    changed[0] ^= 0x40;
    var second = new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Bgr24, PixelData = changed };

    Assert.That(encoder.TryEncode(first, 0, out var key), Is.True);
    Assert.That(encoder.TryEncode(second, 1, out var delta), Is.True);
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(delta.IsKeyFrame, Is.False);
    var records = _Unpack(delta.Data.ToArray(), zlib: false);
    // One changed pair on the top row, which is the last row in coded order.
    Assert.That(records.Length, Is.EqualTo(_WIDTH * _HEIGHT / 2 - 1 + 4));

    decoder.TryDecode(key, out var firstFrame);
    decoder.TryDecode(delta, out var secondFrame);
    Assert.That(secondFrame.PixelData[_WIDTH..(_WIDTH * _HEIGHT)], Is.EqualTo(firstFrame.PixelData[_WIDTH..(_WIDTH * _HEIGHT)]));
    Assert.That(secondFrame.PixelData[..2], Is.Not.EqualTo(firstFrame.PixelData[..2]));
  }

  [Test]
  [Category("Unit")]
  public void Decode_RefusesCorruptTruncatedAndOversizedPackets() {
    var valid = Convert.FromHexString(IgCodecVendorVectors.Igc2Rgb32[0].Hex);
    var level3 = (byte[])valid.Clone();
    level3[0] = (byte)(level3[0] & 31 | 2 << 5);
    var oversized = new byte[FastLz.MaxCompressedLength(2000)];
    oversized = oversized[..FastLz.Compress(Enumerable.Repeat((byte)1, 2000).ToArray(), oversized, 2)];

    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC2")).TryDecode(new(0, valid[..^5]), out _));
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC2")).TryDecode(new(0, level3), out _));
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC2")).TryDecode(new(0, oversized), out _));
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC4")).TryDecode(new(0, new byte[] { 0x12, 0x34, 0x56 }), out _));
      Assert.Throws<InvalidDataException>(() => IgCodecVideoDecoder.Create(_Stream("IGC4")).TryDecode(new(0, valid), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void Decode_EmptyPacketRepeatsThePreviousPicture() {
    var decoder = IgCodecVideoDecoder.Create(_Stream("IGC2"));
    decoder.TryDecode(new(0, Convert.FromHexString(IgCodecVendorVectors.Igc2Rgb32[0].Hex)), out var first);
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
  }
}
