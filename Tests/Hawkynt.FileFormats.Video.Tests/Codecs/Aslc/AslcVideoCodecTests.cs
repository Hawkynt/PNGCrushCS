using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Aslc.Tests;

[TestFixture]
public class AslcVideoCodecTests {

  private static readonly CodecTag _Aslc = CodecTag.FromCharacters("ASLC");

  // Synthetic picture sample shared with the generator of AslcVendorVectors.
  private static byte _Value(int x, int y, int channel) => (byte)(((x * 37 + y * 11 + channel * 53) ^ (x * y + channel)) & 255);

  private static byte[] _Format(string source, byte options, byte entropy, byte coder, byte parameter, uint version = 3, uint signature = 0xDEADDEAD) {
    var data = new byte[1084];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 1084);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), _Aslc.Value);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1064), signature);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1068), version);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(1072), CodecTag.FromCharacters(source).Value);
    data[1076] = options;
    data[1078] = entropy;
    data[1079] = coder;
    data[1080] = parameter;
    return data;
  }

  private static MediaStreamInfo _Stream(int width, int height, byte[] format, int bits = 24) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = _Aslc,
    Width = width,
    Height = height,
    BitsPerPixel = bits,
    TimeBase = new Rational(1, 25),
    CodecPrivateData = format,
  };

  // The vendor's default configuration: prediction + decorrelation, Huffman, parameter 1.
  private static byte[] _VendorFormat(string source) => _Format(source, 5, 1, 3, 1);

  private static RawImage _Decode(MediaStreamInfo stream, byte[] packet) {
    var decoder = AslcVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet, IsKeyFrame: true), out var frame), Is.True);
    return frame;
  }

  [Test]
  [Category("Unit")]
  public void VendorRgb24PacketDecodesToItsSourcePicture() {
    const int width = 24, height = 10;
    var frame = _Decode(_Stream(width, height, _VendorFormat("RGBY")), Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    // The vendor source was a bottom-up DIB: DIB row r is picture row height-1-r. The planes' last
    // coded row (picture row 0) holds the samples the vendor encoder's truncated last word destroys.
    for (var y = 1; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          Assert.That(frame.PixelData[(y * width + x) * 3 + c], Is.EqualTo(_Value(x, height - 1 - y, c)), $"({x},{y}) channel {c}");
  }

  [Test]
  [Category("Unit")]
  public void VendorRgb32PacketDecodesItsColourPlanes() {
    const int width = 32, height = 16;
    var frame = _Decode(_Stream(width, height, _VendorFormat("RGBa"), 32), Convert.FromBase64String(AslcVendorVectors.Rgb32At32x16));
    for (var y = 1; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          Assert.That(frame.PixelData[(y * width + x) * 3 + c], Is.EqualTo(_Value(x, height - 1 - y, c)), $"({x},{y}) channel {c}");
  }

  [Test]
  [Category("Unit")]
  public void VendorYuy2PacketDecodesToPlanarYuv422() {
    const int width = 16, height = 8;
    var frame = _Decode(_Stream(width, height, _VendorFormat("YUY2"), 16), Convert.FromBase64String(AslcVendorVectors.Yuy2At16x8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    var chroma = width / 2;
    // Source bytes: value(i % 32, i / 32, 0) in Y0 U Y1 V order. Skip each plane's last row.
    for (var y = 0; y < height - 1; ++y)
      for (var x = 0; x < width; ++x) {
        var i = y * width * 2 + x * 2;
        Assert.That(frame.PixelData[y * width + x], Is.EqualTo(_Value(i % (2 * width), i / (2 * width), 0)), $"Y({x},{y})");
        if (x < chroma) {
          var u = y * width * 2 + x * 4 + 1;
          var v = u + 2;
          Assert.That(frame.PixelData[width * height + y * chroma + x], Is.EqualTo(_Value(u % (2 * width), u / (2 * width), 0)), $"U({x},{y})");
          Assert.That(frame.PixelData[width * height + chroma * height + y * chroma + x], Is.EqualTo(_Value(v % (2 * width), v / (2 * width), 0)), $"V({x},{y})");
        }
      }
  }

  [Test]
  [Category("Unit")]
  public void VendorYv12PacketDecodesToPlanarYuv420() {
    const int width = 16, height = 8;
    var frame = _Decode(_Stream(width, height, _VendorFormat("YV12"), 12), Convert.FromBase64String(AslcVendorVectors.Yv12At16x8));
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    byte Source(int i) => _Value(i % width, i / width, 1);
    int chroma = width / 2, rows = height / 2, luma = width * height;
    for (var i = 0; i < luma - width; ++i)
      Assert.That(frame.PixelData[i], Is.EqualTo(Source(i)), $"Y {i}");
    // YV12 stores V before U; the decoded picture is Y, U, V.
    for (var i = 0; i < chroma * (rows - 1); ++i) {
      Assert.That(frame.PixelData[luma + i], Is.EqualTo(Source(luma + chroma * rows + i)), $"U {i}");
      Assert.That(frame.PixelData[luma + chroma * rows + i], Is.EqualTo(Source(luma + i)), $"V {i}");
    }
  }

  /// <summary>
  /// Vendor-encoded UYVY, YVYU and I420 packets (32x16, default settings). The pinned hashes are of the decoded
  /// picture written back in the source's memory layout. For UYVY and YVYU that is byte for byte what the vendor
  /// decoder outputs (it draws no logo for these formats), plane tails included; for I420 the vendor's logo covers
  /// the whole luma plane, and its chroma planes match. The UYVY result has U and V swapped against the encoder's
  /// input, as the vendor decoder's has.
  /// </summary>
  [TestCase("UYVY", "568a9570fd75df76263fbff272c383d647a0692c115ffeb68398eb1e89845976")]
  [TestCase("YVYU", "a925c331589be0e8899740f5481ed4143004c812bb9c6f864cfc3247a277eafc")]
  [TestCase("I420", "ad69fb278ccf7e912a3db2ff523e16c361d7c55f4a435f508dc65904c8b375f2")]
  [Category("Unit")]
  public void VendorYuvPacketsDecodeAsTheVendorDecoderDoes(string source, string sha256) {
    const int width = 32, height = 16;
    var packet = source switch {
      "UYVY" => AslcVendorVectors.UyvyAt32x16,
      "YVYU" => AslcVendorVectors.YvyuAt32x16,
      _ => AslcVendorVectors.I420At32x16,
    };
    var frame = _Decode(_Stream(width, height, _VendorFormat(source), source == "I420" ? 12 : 16), Convert.FromBase64String(packet));
    var data = frame.PixelData;
    byte[] native;
    int luma = width * height;
    if (source == "I420") {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      native = data[..(luma * 3 / 2)];
    } else {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      var (y0, u0, v0) = source == "UYVY" ? (1, 0, 2) : (0, 3, 1);
      native = new byte[luma * 2];
      var half = luma / 2;
      for (var i = 0; i < half; ++i) {
        native[4 * i + y0] = data[2 * i];
        native[4 * i + y0 + 2] = data[2 * i + 1];
        native[4 * i + u0] = data[luma + i];
        native[4 * i + v0] = data[luma + half + i];
      }
      // Away from the plane tails (the last row), the source's own samples come back; UYVY with U and V swapped.
      for (var i = 0; i < half - width / 2; ++i) {
        Assert.That(native[4 * i + y0], Is.EqualTo(_Value(i % (width / 2), i / (width / 2), y0)), $"Y {i}");
        // UYVY: the encoder read U from byte 0, the decoder writes it to byte 2. YVYU keeps U in byte 3.
        var (written, read) = source == "UYVY" ? (2, 0) : (3, 3);
        Assert.That(native[4 * i + written], Is.EqualTo(_Value(i % (width / 2), i / (width / 2), read)), $"chroma {i}");
      }
    }
    Assert.That(Convert.ToHexString(SHA256.HashData(native)).ToLowerInvariant(), Is.EqualTo(sha256));
  }

  [Test]
  [Category("Unit")]
  public void EncoderRoundTripsExactlyIncludingEveryPlaneTail() {
    const int width = 64, height = 32;
    var random = new Random(1536);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)((i / 3 % width) * 3 + random.Next(0, 24));
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };

    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height, TimeBase = new Rational(1, 25) });
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    var described = encoder.DescribeStream();
    Assert.Multiple(() => {
      Assert.That(described.Codec, Is.EqualTo(_Aslc));
      Assert.That(described.CodecPrivateData.Length, Is.EqualTo(1084));
      Assert.That(described.CodecPrivateData.Span.Slice(1064, 20).ToArray(), Is.EqualTo(Convert.FromHexString("ADDEADDE03000000524742590500010301000000")));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
    Assert.That(_Decode(described, packet.Data.ToArray()).PixelData, Is.EqualTo(pixels));
  }

  private static RawImage _Picture(AslcSource source, int width, int height, int seed) {
    var random = new Random(seed);
    var (format, length) = source switch {
      AslcSource.Grey => (PixelFormat.Gray8, width * height),
      AslcSource.Yuy2 or AslcSource.Uyvy or AslcSource.Yvyu => (PixelFormat.Yuv422P8, width * height * 2),
      AslcSource.Yv12 or AslcSource.I420 => (PixelFormat.Yuv420P8, width * height * 3 / 2),
      _ => (PixelFormat.Bgr24, width * height * 3),
    };
    var pixels = new byte[length];
    for (var i = 0; i < length; ++i)
      pixels[i] = (byte)(i % width * 5 + i / width * 3 + random.Next(0, 12));
    return new() { Width = width, Height = height, Format = format, PixelData = pixels };
  }

  private static IEnumerable<TestCaseData> _Configurations() {
    foreach (var source in Enum.GetValues<AslcSource>())
      foreach (var coder in Enum.GetValues<AslcEntropyCoder>())
        foreach (var (decorrelation, interlace) in new[] { (true, false), (false, true), (true, true) })
          if (!(interlace && source == AslcSource.Grey))
            yield return new TestCaseData(source, coder, decorrelation, interlace);
  }

  [TestCaseSource(nameof(_Configurations))]
  [Category("Unit")]
  public void EveryConfigurationRoundTripsExactly(AslcSource source, AslcEntropyCoder coder, bool decorrelation, bool interlace) {
    const int width = 48, height = 20;
    var options = new AslcEncoderOptions { Source = source, Coder = coder, Decorrelation = decorrelation, Interlace = interlace };
    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height, TimeBase = new Rational(1, 25) }, options);
    var described = encoder.DescribeStream();
    var decoder = AslcVideoDecoder.Create(described);
    for (var frame = 0; frame < 2; ++frame) {
      var picture = _Picture(source, width, height, frame + (int)source * 7);
      Assert.That(encoder.TryEncode(picture, frame, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"frame {frame}");
    }
  }

  [TestCase(AslcEntropyCoder.Lzw12)]
  [TestCase(AslcEntropyCoder.Lzw16)]
  [Category("Unit")]
  public void LzwEncoderStartsTheDictionaryOverBeforeItFills(AslcEntropyCoder coder) {
    // Residuals of noise are noise: they fill a 12-bit dictionary many times over and a 16-bit one at least once.
    const int width = 512, height = 300;
    var random = new Random(77);
    var pixels = new byte[width * height];
    random.NextBytes(pixels);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pixels };
    var options = new AslcEncoderOptions { Source = AslcSource.Grey, Coder = coder };
    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height }, options);
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(_Decode(encoder.DescribeStream(), packet.Data.ToArray()).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void EncoderRefusesPicturesThatWouldNeedAConversion() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = 16, Height = 8 };
    var bgr = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Bgr24, PixelData = new byte[16 * 8 * 3] };
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(stream, new() { Source = AslcSource.Grey }).TryEncode(bgr, 0, out _));
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(stream, new() { Source = AslcSource.Yuy2 }).TryEncode(bgr, 0, out _));
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(stream, new() { Source = AslcSource.Yv12 }).TryEncode(_Picture(AslcSource.Uyvy, 16, 8, 1), 0, out _));
      // Configurations the vendor decoder cannot reproduce are not written.
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(stream, new() { Prediction = false }));
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(stream, new() { Source = AslcSource.Grey, Interlace = true }));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGB8", 3, 1, 3, 1))));
    });
  }

  // Byte i of frame f of the native (VfW memory layout) picture for source s, as the oracle run generated it.
  private static byte _NativeByte(int i, int frame, AslcSource source, int width)
    => (byte)((i % width) * 3 + i / width * 5 + frame * 31 + (int)source * 17 + (int)((long)i * i * 7 % 13));

  // Builds the picture the oracle run fed to the encoder from its native layout: RGB and RGB8 bottom-up rows
  // (RGB32 with an ignored fourth byte), packed 4:2:2 in its byte order, 4:2:0 planes in memory order.
  private static RawImage _NativePicture(AslcSource source, int width, int height, int frame) {
    var (bytesPerPixel, size) = source switch {
      AslcSource.Rgb24 => (3, width * height * 3),
      AslcSource.Rgb32 => (4, width * height * 4),
      AslcSource.Grey => (1, width * height),
      AslcSource.Yv12 or AslcSource.I420 => (0, width * height * 3 / 2),
      _ => (2, width * height * 2),
    };
    var native = new byte[size];
    for (var i = 0; i < size; ++i)
      native[i] = _NativeByte(i, frame, source, width);
    switch (source) {
      case AslcSource.Rgb24 or AslcSource.Rgb32: {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; ++y)
          for (var x = 0; x < width; ++x)
            for (var c = 0; c < 3; ++c)
              pixels[((height - 1 - y) * width + x) * 3 + c] = native[(y * width + x) * bytesPerPixel + c];
        return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
      }
      case AslcSource.Grey: {
        var pixels = new byte[width * height];
        for (var y = 0; y < height; ++y)
          native.AsSpan(y * width, width).CopyTo(pixels.AsSpan((height - 1 - y) * width));
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pixels };
      }
      case AslcSource.Yv12 or AslcSource.I420: {
        var luma = width * height;
        var quarter = luma / 4;
        var first = native.AsSpan(luma, quarter);
        var second = native.AsSpan(luma + quarter, quarter);
        return source == AslcSource.Yv12
          ? RawImageFactory.FromYuv420P8(width, height, native, width, second, first, width / 2)
          : RawImageFactory.FromYuv420P8(width, height, native, width, first, second, width / 2);
      }
      default: {
        var (y0, u0, v0) = source switch { AslcSource.Uyvy => (1, 0, 2), AslcSource.Yvyu => (0, 3, 1), _ => (0, 1, 3) };
        var luma = new byte[width * height];
        var u = new byte[width * height / 2];
        var v = new byte[width * height / 2];
        for (var i = 0; i < u.Length; ++i) {
          luma[2 * i] = native[4 * i + y0];
          luma[2 * i + 1] = native[4 * i + y0 + 2];
          u[i] = native[4 * i + u0];
          v[i] = native[4 * i + v0];
        }
        return RawImageFactory.FromYuv422P8(width, height, luma, width, u, v, width / 2);
      }
    }
  }

  /// <summary>
  /// The vendor decoder (aslcodec_vfw.dll 1.6 under Wine, black box) decoded these encoder outputs, two frames of
  /// 96x48 each, back to the input exactly, apart from the 32x32 logo the unregistered DLL draws (not drawn for
  /// UYVY and YVYU). The decoder cannot run in CI, so the SHA-256 of the packets it accepted is pinned here; the
  /// encoder must keep producing exactly those packets. For UYVY the vendor decoder's chroma order is the one
  /// written (see SPEC.md).
  /// </summary>
  /// <summary>For EncoderOracleTests: every pinned configuration the vendor decoder reproduced.</summary>
  internal static void VerifyWithVendorCapture() {
    var tests = new AslcVideoCodecTests();
    foreach (var (source, coder, decorrelation, interlace, key) in _VendorCheckedConfigurations)
      tests.EncoderWritesThePacketsTheVendorDecoderReproduced(source, coder, decorrelation, interlace, key);
  }

  private static readonly (AslcSource, AslcEntropyCoder, bool, bool, string)[] _VendorCheckedConfigurations = [
    (AslcSource.Rgb24, AslcEntropyCoder.Huffman, true, false, "RGB24_HUFFMAN"),
    (AslcSource.Rgb24, AslcEntropyCoder.Lzw12, false, true, "RGB24_LZW12"),
    (AslcSource.Rgb24, AslcEntropyCoder.Lzw16, true, false, "RGB24_LZW16"),
    (AslcSource.Rgb24, AslcEntropyCoder.None, true, true, "RGB24_RAW"),
    (AslcSource.Rgb32, AslcEntropyCoder.Huffman, false, false, "RGB32_HUFFMAN"),
    (AslcSource.Rgb32, AslcEntropyCoder.Lzw16, true, true, "RGB32_LZW16"),
    (AslcSource.Grey, AslcEntropyCoder.Huffman, true, false, "GREY_HUFFMAN"),
    (AslcSource.Grey, AslcEntropyCoder.Lzw12, true, false, "GREY_LZW12"),
    (AslcSource.Grey, AslcEntropyCoder.None, true, false, "GREY_RAW"),
    (AslcSource.Yuy2, AslcEntropyCoder.Huffman, true, true, "YUY2_HUFFMAN"),
    (AslcSource.Uyvy, AslcEntropyCoder.Lzw16, true, false, "UYVY_LZW16"),
    (AslcSource.Yvyu, AslcEntropyCoder.None, true, true, "YVYU_RAW"),
    (AslcSource.Yv12, AslcEntropyCoder.Lzw12, true, true, "YV12_LZW12"),
    (AslcSource.I420, AslcEntropyCoder.Huffman, true, false, "I420_HUFFMAN"),
    (AslcSource.I420, AslcEntropyCoder.None, true, true, "I420_RAW"),
  ];

  private static IEnumerable<TestCaseData> _VendorChecked() {
    foreach (var (source, coder, decorrelation, interlace, key) in _VendorCheckedConfigurations)
      yield return new TestCaseData(source, coder, decorrelation, interlace, key);
  }

  [TestCaseSource(nameof(_VendorChecked))]
  [Category("Unit")]
  public void EncoderWritesThePacketsTheVendorDecoderReproduced(AslcSource source, AslcEntropyCoder coder, bool decorrelation, bool interlace, string key) {
    const int width = 96, height = 48;
    var options = new AslcEncoderOptions { Source = source, Coder = coder, Decorrelation = decorrelation, Interlace = interlace };
    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height }, options);
    var decoder = AslcVideoDecoder.Create(encoder.DescribeStream());
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    for (var frame = 0; frame < 2; ++frame) {
      var picture = _NativePicture(source, width, height, frame);
      Assert.That(encoder.TryEncode(picture, frame, out var packet), Is.True);
      hash.AppendData(packet.Data.Span);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"frame {frame}");
    }
    Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(AslcVendorVectors.VendorDecodedPackets[key]));
  }

  [Test]
  [Category("Unit")]
  public void EncoderMatchesTheVendorWeightsAndCodeWords() {
    const int width = 24, height = 10;
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          pixels[(y * width + x) * 3 + c] = _Value(x, height - 1 - y, c);
    var encoder = AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height });
    Assert.That(encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels }, null, out var packet), Is.True);

    var ours = packet.Data.ToArray();
    var vendor = Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10);
    int at = 0, theirs = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var bits = BinaryPrimitives.ReadUInt32LittleEndian(vendor.AsSpan(theirs + 4));
      var whole = (int)(bits / 32) * 4;
      Assert.That(ours.AsSpan(at, 4).ToArray(), Is.EqualTo(vendor.AsSpan(theirs, 4).ToArray()), $"plane {plane} symbol count");
      Assert.That(ours.AsSpan(at + 8, 256 + whole).ToArray(), Is.EqualTo(vendor.AsSpan(theirs + 8, 256 + whole).ToArray()), $"plane {plane} weights and whole code words");
      at += 264 + (int)BinaryPrimitives.ReadUInt32LittleEndian(ours.AsSpan(at + 4)) / 8;
      theirs += 264 + (int)((bits + 7) / 8);
    }
    Assert.That(theirs, Is.EqualTo(vendor.Length));
    Assert.That(at, Is.EqualTo(ours.Length));
  }

  // Packs LZW codes of the given widths, most significant bit first.
  private static byte[] _Codes(IEnumerable<(int Code, int Width)> codes) {
    var bits = new List<bool>();
    foreach (var (code, width) in codes)
      for (var i = width - 1; i >= 0; --i)
        bits.Add(((code >> i) & 1) != 0);
    var bytes = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      if (bits[i])
        bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void LzwRecordsHandleRepeatsClearAndTheUndefinedCode() {
    // A B AB ABA(the code being defined), clear, C C CC CC CCC: sixteen samples per plane.
    var record = _Codes(new[] { 65, 66, 258, 260, 256, 67, 67, 258, 259, 260, 257 }.Select(c => (c, 9)));
    var packet = record.Concat(record).Concat(record).ToArray();
    // No prediction or decorrelation, so the samples are the planes: G, B, R are equal and the picture is grey.
    // Without prediction the vendor decoder outputs coded row r + 1 as row r and a zero last row: the bottom-up
    // first row (top-down row 1) shows the second coded row, CCCCCCCC, and the top row is zero.
    var frame = _Decode(_Stream(8, 2, _Format("RGBY", 0, 1, 0, 2)), packet);
    for (var x = 0; x < 8; ++x) {
      Assert.That(frame.PixelData.AsSpan((8 + x) * 3, 3).ToArray(), Is.EqualTo(new byte[] { 67, 67, 67 }), $"bottom row {x}");
      Assert.That(frame.PixelData.AsSpan(x * 3, 3).ToArray(), Is.EqualTo(new byte[3]), $"top row {x}");
    }
    // The record itself yields every sample, the undefined-code case of the first row included.
    var residuals = new byte[16];
    Assert.That(AslcLzw.Decode(record, residuals, 2), Is.EqualTo(record.Length));
    Assert.That(residuals, Is.EqualTo("ABABABACCCCCCCCC".Select(c => (byte)c).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void LzwCodesWidenWhenTheNextCodeReaches511() {
    // A literal, then 253 codes that each add an entry: 258..510. The next free code is then 511,
    // so the codes widen to 10 bits there. A wrong widening point misreads the end code.
    var codes = new List<(int, int)> { (0, 9) };
    codes.AddRange(Enumerable.Repeat((0, 9), 253));
    codes.Add((0, 10));
    codes.Add((257, 10));
    var record = _Codes(codes);
    var frame = _Decode(_Stream(8, 32, _Format("RGBY", 0, 1, 0, 2)), record.Concat(record).Concat(record).ToArray());
    Assert.That(frame.PixelData, Is.All.EqualTo(0));

    codes[^2] = (0, 9);
    codes[^1] = (257, 9);
    var early = _Codes(codes);
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(8, 32, _Format("RGBY", 0, 1, 0, 2)), early));
  }

  [Test]
  [Category("Unit")]
  public void HeaderAndGeometryRefusals() {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 3, 1, signature: 0x12345678))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 3, 1, version: 4))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("IYUV", 1, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("HDYC", 1, 1, 3, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 1, 1))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 8, _Format("RGBY", 5, 1, 0, 3))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(36, 12, _VendorFormat("RGBY"))));
      Assert.Throws<NotSupportedException>(() => AslcVideoDecoder.Create(_Stream(16, 7, _VendorFormat("RGBY"))));
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(1 << 20, 1 << 20, _VendorFormat("RGBY"))));
      Assert.Throws<InvalidDataException>(() => AslcVideoDecoder.Create(_Stream(16, 8, new byte[40])));
      Assert.Throws<NotSupportedException>(() => AslcVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = 36, Height = 12 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void CorruptRecordsAreRefused() {
    var stream = _Stream(24, 10, _VendorFormat("RGBY"));
    var packet = Convert.FromBase64String(AslcVendorVectors.Rgb24At24x10);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => _Decode(stream, packet[..100]));
      var tooMany = (byte[])packet.Clone();
      BinaryPrimitives.WriteUInt32LittleEndian(tooMany, 241);
      Assert.Throws<InvalidDataException>(() => _Decode(stream, tooMany));
      var tooLong = (byte[])packet.Clone();
      BinaryPrimitives.WriteUInt32LittleEndian(tooLong.AsSpan(4), uint.MaxValue);
      Assert.Throws<InvalidDataException>(() => _Decode(stream, tooLong));
      var noWeights = (byte[])packet.Clone();
      noWeights.AsSpan(8, 256).Clear();
      Assert.Throws<InvalidDataException>(() => _Decode(stream, noWeights));
      var lzw = _Stream(8, 2, _Format("RGBY", 0, 1, 0, 2));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(65, 9), (300, 9), (257, 9)])));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(300, 9)])));
      Assert.Throws<InvalidDataException>(() => _Decode(lzw, _Codes([(65, 9), (66, 9)])));
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryBuildsTheCodecPair() {
    var stream = _Stream(16, 8, _VendorFormat("RGBY"));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.TypeOf<AslcVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.TypeOf<AslcVideoEncoder>());
  }

  /// <summary>
  /// The FFmpeg sample corpus (https://samples.ffmpeg.org/V-codecs/ASLC/) is not redistributable here. Set
  /// ASLC_SAMPLES to a folder with max_compres.avi and real_time.avi to run this. The hashes are of top-down
  /// BGR24 frames, recorded from an independent prototype of the specification and matched by this decoder.
  /// The two files code one clip with LZW and with Huffman and must agree except where the vendor Huffman
  /// encoder lost the last samples of a plane.
  /// </summary>
  [Test]
  [Category("Regression")]
  public void SampleCorpusDecodesAndBothPresetsAgree() {
    var folder = Environment.GetEnvironmentVariable("ASLC_SAMPLES");
    if (folder == null || !File.Exists(Path.Combine(folder, "max_compres.avi")))
      Assert.Inconclusive("Set ASLC_SAMPLES to the folder holding the FFmpeg ASLC samples.");
    var expected = new Dictionary<(string, int), string> {
      [("max_compres", 0)] = "88e202cc469586f316e185a76a27a6eb",
      [("max_compres", 1)] = "3255b0fba4c6db4f5a872b8dd234df28",
      [("max_compres", 94)] = "5ba51fe68f1895f1ba05daa689d9420b",
      [("real_time", 0)] = "74c42b6135b742518d59a9e12aea93a2",
      [("real_time", 1)] = "b20e63d09cd0d469b6563ff953899d7a",
      [("real_time", 94)] = "9654cc27301ac619eb1a9f17fabaf533",
    };
    var frames = new Dictionary<string, List<byte[]>>();
    foreach (var name in new[] { "max_compres", "real_time" }) {
      var container = AviReader.FromFile(new FileInfo(Path.Combine(folder!, name + ".avi")));
      var stream = AviContainer.Streams(container).Single(s => s.Kind == MediaStreamKind.Video);
      var decoder = AslcVideoDecoder.Create(stream);
      var list = frames[name] = [];
      foreach (var packet in AviContainer.ReadPackets(container).Where(p => p.StreamIndex == stream.Index && p.Data.Length > 0)) {
        Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
        list.Add(frame.PixelData);
      }
      Assert.That(list, Has.Count.EqualTo(95));
      foreach (var index in new[] { 0, 1, 94 })
        Assert.That(Convert.ToHexString(MD5.HashData(list[index])).ToLowerInvariant(), Is.EqualTo(expected[(name, index)]), $"{name} frame {index}");
    }
    // Plane tails sit in the top picture row; every other row must be identical across the presets.
    const int row = 560 * 3;
    for (var i = 0; i < 95; ++i)
      Assert.That(frames["real_time"][i].AsSpan(row).SequenceEqual(frames["max_compres"][i].AsSpan(row)), Is.True, $"frame {i}");
  }
}
