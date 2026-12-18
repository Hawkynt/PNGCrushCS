using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// FastCodec 1.0 (FCKK). The pinned hashes and committed packets were produced by the vendor's own
/// <c>fastcodec.dll</c> 1.0 beta, run under Wine through a minimal VfW host, encoding and decoding the
/// synthetic pictures <see cref="_Picture"/> builds; nothing CI can run produces them, so they are
/// committed as captured. The vendor counts four bytes into every packet's length that it never
/// writes, so its packets are compared without their last four bytes.
/// </summary>
[TestFixture]
public sealed class FastCodecVideoCodecTests {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FCKK");

  private static readonly ushort[] _LumaDefault = [100, 180, 150, 120, 90, 50, 36, 34, 32, 30, 28, 24, 18, 16, 12, 10];
  private static readonly ushort[] _ChromaDefault = [130, 180, 120, 100, 90, 70, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5];
  private static readonly ushort[][] _DefaultTables = [_LumaDefault, _LumaDefault, _ChromaDefault, _ChromaDefault];

  /// <summary>Non-default tables (luma minimum, luma range, chroma minimum, chroma range), some entries zero.</summary>
  private static readonly ushort[][] _SkewedTables = [
    [400, 200, 100, 50, 25, 12, 6, 3, 2, 1, 1, 0, 0, 0, 0, 0],
    [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 30, 40, 30, 20],
    [300, 250, 100, 50, 50, 25, 25, 10, 10, 5, 5, 5, 5, 5, 5, 5],
    [250, 50, 20, 10, 5, 5, 3, 3, 2, 2, 1, 1, 1, 1, 1, 1],
  ];

  /// <summary>The vendor's lossy (mode 1 from RGB24) packet of a 16x8 "mixed" picture, seed 53.</summary>
  private const string _VENDOR_LOSSY_MIXED_16X8 =
    "YCiBSa90iHIuNDaWzQBYYoY9w0cknhTPKkN2JxWIWdztX6NHuHBH2Y1xxFpqi3ymhqBSB0u59YXGpmGVQPfNtCZVA8tDrRBJTDMr1p/9yYNsiCtdRiH05R52hjPUTmiIg8XId3ZLXYgxE/9IlndGLv4BbbxTStLLWedPbyi60Snw2hWvGxI0pxzLNwxOWQT9Vm+7Ywn/p7S1SldmxUnxQ/Jg3RuUWmqZuTUkMeBt6pF4eKjfY755eI8PJF2ulg+kAAAeQA==";

  /// <summary>The vendor's lossy (mode 1 from RGB24) packet of a 16x8 "noise" picture, seed 50.</summary>
  private const string _VENDOR_LOSSY_NOISE_16X8 =
    "hBXySda8GKs1CTQ3VsIGqy+JGxAo5kwS3Puku4TBQgOj3RB5WxdI7KejYkl25vqJIA1UZYjotBqd5ROktfHan+q94AaujZtC8Jje3lJVs3JE8uLHlSikB/sy/mhUVaHKgs/35N8qWV1JEtbdhRxuUmY0y5KKbtj4Kr4O1g7B2CARsYRTQJ7osJA/djJFScjfGw3S/c9NDAFvKsJZ80SA5DLhH9GR+XqATIuz0I6Nx9Jokw/samw3WR9kqmTGSIRbviRxY0ogOwH9PLFekTHiVV1vTKoUhRYrakltpmj8wDOaJ+X0pjI1Tms6XV5YRT4hbMyq2uvx38S58O8ObLbNwwCMtJw=";

  /// <summary>
  /// A mode 0 packet of a 16x8 "mixed" picture (seed 700) coded with <see cref="_SkewedTables"/> by the
  /// Python reference model written from the specification; the vendor decoder was the judge of it.
  /// </summary>
  private const string _SKEWED_TABLES_16X8 =
    "7U5dT7V3KtskgD8aHKopZA29Mk+MaBVtFfMsG/PJUplEHC/8LOjY8mdQm7w7F7jvalg3xjGELUZ9BJONspbpA+1dqiohP4rQyM1yiObR5ZDFVA8nL47PQ9ZmmmqE0hIY1azZMX6cHxeVN2WcuB5SnGOWEfm80lEGjuMVvegi+yiB/ZpRHXL5KNKXWia7TvQem93d+uGUpGbGga2melkiNUm2kMWWJ9M7/Ac8gPwDDAz8A/wDBfjzAxdkqeH//v37D8A/AP/9A/AYgH/+X4ilSv37B+D/f/7/A+D/n1oA/P9FmdLSLqWzLg==";

  // ============================================================================================
  // The vendor's packets
  // ============================================================================================

  [TestCase("RGB24", 4, 4, "flat", 1, 12, "83f8270019fc1508a3916f8eb90c7c515e46e324e163065065f8fb89fb94b168")]
  [TestCase("RGB24", 20, 8, "extreme", 28, 528, "a60f859b171921aab6b9c426eebaaf4e221f0ccb097b193b8e83f8a96c0af5fb")]
  [TestCase("RGB24", 64, 48, "lowamp", 35, 6336, "8450b5cc04ec86a350d764c0efb83a70aca44c55c445ad7c269c64b8f54213c4")]
  [TestCase("RGB24", 64, 48, "mixed", 36, 7644, "4a2269bcf37f6936d4ef238c8428f181bd837bbe55f0b9754bafa1bdbb30609c")]
  [TestCase("RGB24", 320, 240, "ramp", 37, 137320, "d298f23b434515ca2fe6297c90116b8897a4e921292a6ce9d3e50b457784c5fc")]
  [TestCase("RGB24", 320, 240, "noise", 38, 261972, "ca358533e480a1fff7eba1f0a2a66bdb71b82ea2827967c4a80cfac2974c3bfa")]
  [TestCase("RGB32", 64, 48, "mixed", 111, 7312, "813a9d0ff358ae5c3b3baca5608441dc0f9b88ca803932a3abef2abb23c68b1f")]
  [TestCase("YUY2", 8, 4, "noise", 153, 76, "f9ed06b0a41cadd7c466660b4b331a7bb72c326257b5219d7be964ba01092382")]
  [TestCase("YUY2", 64, 48, "mixed", 174, 5492, "23fff8a070b52589350dd96220ecfb587a2a7c61c35281dd0bb17fa577733488")]
  [TestCase("YUY2", 320, 240, "ramp", 175, 120564, "cf428bc6c535a4a57c07e44cc611b8617f168926b3bcc44dbfe1d04c603b8808")]
  [TestCase("YVYU", 16, 4, "mixed", 190, 76, "df2445cf2482964f623c0a40d069d699696e5ebfee00dfa88cbc9d737ac21389")]
  [TestCase("UYVY", 24, 12, "lowamp", 223, 484, "edfb345e0923ba8d560fc01f7fbcf19a298577607430ea86e9cc16350e4be2ea")]
  [Category("Unit")]
  public void EncoderWritesTheVendorsBytes(string source, int width, int height, string kind, int seed, int vendorLength, string vendorSha256) {
    // YVYU and UYVY sources are the same samples in another byte order, which the codec never sees.
    var yuv = source is not ("RGB24" or "RGB32");
    var picture = yuv ? _Planar(_Picture(kind, width, height, seed), width, height)
      : source == "RGB32" ? _Bgra32(_Picture(kind, width, height, seed), width, height, seed)
      : _Rgb24(_Picture(kind, width, height, seed), width, height);
    var encoder = FastCodecVideoEncoder.Create(_Stream(width, height, yuv ? 16 : source == "RGB32" ? 32 : 24));

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    var data = packet.Data.ToArray();
    Assert.Multiple(() => {
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(data, Has.Length.EqualTo(vendorLength));
      Assert.That(_Sha256(data[..^4]), Is.EqualTo(vendorSha256));
      Assert.That(data[^4..], Is.EqualTo(new byte[4]));
    });

    var decoder = FastCodecVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    var expected = yuv ? picture : _Rgb24(_Picture(kind, width, height, seed), width, height);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(yuv ? PixelFormat.Yuv422P8 : PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.EqualTo(expected.PixelData));
    });
  }

  [TestCase(4, 4, 24, "7c059159e23031b09c7afb8c03e9acad755fa5739cfe9897988bbee8f31aba93")]
  [TestCase(64, 48, 32, "2d12aa637ec6eb8e008ca240ef5664a247bd04cda7c525b19614e42f8cb5cf15")]
  [TestCase(8, 4, 16, "56e8874a9e3dcf61d0962b1dfb34052f4e40087c6e5efc19b8302c0912c2c6e5")]
  [Category("Unit")]
  public void StreamFormatIsTheVendors(int width, int height, int bitsPerPixel, string vendorSha256) {
    var stream = FastCodecVideoEncoder.Create(_Stream(width, height, bitsPerPixel)).DescribeStream();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(bitsPerPixel));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(202));
      Assert.That(_Sha256(stream.CodecPrivateData.ToArray()), Is.EqualTo(vendorSha256));
    });
  }

  [TestCase(_VENDOR_LOSSY_MIXED_16X8, "1e80f3593550784acba1b569b5f353c03491463c87c71ee115e7b71193a2c0e0")]
  [TestCase(_VENDOR_LOSSY_NOISE_16X8, "60bf8e99644746e1e5ef65be2829f48aa6f3f9fff9fc50d2e7d3d72bab051fac")]
  [Category("Unit")]
  public void LossyVendorPacketDecodesAsTheVendorDecodesIt(string packet, string vendorRgb24Sha256) {
    // The vendor's RGB24 decode is a bottom-up BGR bitmap; the decoder's output is put in that layout.
    var decoder = FastCodecVideoDecoder.Create(_Stream(16, 8, 24, _Format(1, 0, 24, _DefaultTables)));

    Assert.That(decoder.TryDecode(new(0, Convert.FromBase64String(packet)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(_Sha256(_BottomUpBgr(frame)), Is.EqualTo(vendorRgb24Sha256));
    });
  }

  [Test]
  [Category("Unit")]
  public void NonDefaultTablesDecodeAsTheVendorDecodesThem() {
    var decoder = FastCodecVideoDecoder.Create(_Stream(16, 8, 24, _Format(0, 0, 24, _SkewedTables)));

    Assert.That(decoder.TryDecode(new(0, Convert.FromBase64String(_SKEWED_TABLES_16X8)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(_Sha256(_BottomUpBgr(frame)), Is.EqualTo("88cf9b5d63c549ca6d5fec95eb7120a9de2f16ec7d3ad4c8c83489909abd3202"));
      Assert.That(frame.PixelData, Is.EqualTo(_Rgb24(_Picture("mixed", 16, 8, 700), 16, 8).PixelData));
    });

    // The same packet read with the default tables means something else.
    var wrong = FastCodecVideoDecoder.Create(_Stream(16, 8, 24, _Format(0, 0, 24, _DefaultTables)));
    try {
      wrong.TryDecode(new(0, Convert.FromBase64String(_SKEWED_TABLES_16X8)), out var other);
      Assert.That(other.PixelData, Is.Not.EqualTo(frame.PixelData));
    } catch (InvalidDataException) {
      // Equally a sign that the tables are read from the stream.
    }
  }

  [Test]
  [Category("Unit")]
  public void SmallestPacketHasTheDocumentedLayout() {
    // A flat 4x4 block: luma minimum, then for each channel a range difference of zero. With the
    // default codes luma 0 is 101 and chroma 0 is 010, so a black picture codes as
    // 101 101 | 010 010 | 010 010, eighteen bits left-aligned in one word, then the trailing zeros.
    var encoder = FastCodecVideoEncoder.Create(_Stream(4, 4, 24));
    Assert.That(encoder.TryEncode(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, 0, out var packet), Is.True);
    var data = packet.Data.ToArray();

    Assert.Multiple(() => {
      Assert.That(data, Has.Length.EqualTo(8));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data), Is.EqualTo(0b101101_010010_010010u << 14));
      Assert.That(data[4..], Is.EqualTo(new byte[4]));
    });
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [TestCase(4, 4, 24)]
  [TestCase(12, 8, 32)]
  [TestCase(1920, 1080, 24)]
  [Category("Unit")]
  public void RgbRoundTripsExactly(int width, int height, int bitsPerPixel) {
    var picture = _Rgb24(_Picture("noise", width, height, width + height), width, height);
    var encoder = FastCodecVideoEncoder.Create(_Stream(width, height, bitsPerPixel));
    var decoder = FastCodecVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase("extreme", 8, 4)]
  [TestCase("lowamp", 40, 20)]
  [TestCase("noise", 1920, 1080)]
  [Category("Unit")]
  public void YuvRoundTripsExactly(string kind, int width, int height) {
    var picture = _Planar(_Picture(kind, width, height, width * height), width, height);
    var encoder = FastCodecVideoEncoder.Create(_Stream(width, height, 16));
    var decoder = FastCodecVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void EveryDigitRadixRoundTrips() {
    // One 4x4 block per luma value range: ranges 0 to 255 cover the fixed-width and enumerative
    // radices of both digit counts, and the chroma channels reach ranges up to 510.
    const int width = 4 * 64, height = 4 * 8;
    var pixels = new byte[width * height * 3];
    var random = new Random(3);
    for (var block = 0; block < 512; ++block) {
      var range = block % 256;
      var low = random.Next(256 - range);
      for (var i = 0; i < 16; ++i) {
        var x = (block % 64) * 4 + i % 4;
        var y = (block / 64) * 4 + i / 4;
        var at = (y * width + x) * 3;
        var value = (byte)(low + (i == 3 ? range : i == 9 ? 0 : random.Next(range + 1)));
        pixels[at] = block < 256 ? value : (byte)(255 - value);
        pixels[at + 1] = block < 256 ? value : (byte)(i * 17);
        pixels[at + 2] = value;
      }
    }

    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    var encoder = FastCodecVideoEncoder.Create(_Stream(width, height, 24));
    encoder.TryEncode(picture, 0, out var packet);
    FastCodecVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame);

    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void FramesAreCodedIndependently() {
    var encoder = FastCodecVideoEncoder.Create(_Stream(16, 8, 24));
    var first = _Rgb24(_Picture("noise", 16, 8, 1), 16, 8);
    var second = _Rgb24(_Picture("mixed", 16, 8, 99), 16, 8);

    encoder.TryEncode(first, 0, out var a);
    encoder.TryEncode(second, 1, out var b);
    FastCodecVideoEncoder.Create(_Stream(16, 8, 24)).TryEncode(second, 1, out var c);

    Assert.That(b.Data.ToArray(), Is.EqualTo(c.Data.ToArray()));
    Assert.That(a.Data.ToArray(), Is.Not.EqualTo(b.Data.ToArray()));
  }

  [TestCase(24)]
  [TestCase(16)]
  [Category("Unit")]
  public void AviRoundTripThroughTheRegistry(int bitsPerPixel) {
    var encoder = FastCodecVideoEncoder.Create(_Stream(24, 12, bitsPerPixel));
    var picture = bitsPerPixel == 16
      ? _Planar(_Picture("mixed", 24, 12, 21), 24, 12)
      : _Rgb24(_Picture("mixed", 24, 12, 21), 24, 12);
    encoder.TryEncode(picture, 0, out var packet);

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var read = VideoFormatRegistry.ReadPackets(avi).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(bitsPerPixel));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(202));
      Assert.That(read.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(read, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [TestCase(6, 4, 24)]
  [TestCase(4, 6, 32)]
  [TestCase(2, 2, 24)]
  [TestCase(12, 4, 16)]
  [TestCase(4, 4, 16)]
  [TestCase(8, 6, 16)]
  [Category("Unit")]
  public void SizesWithoutWholeBlocksAreRefused(int width, int height, int bitsPerPixel) {
    var message = Assert.Throws<NotSupportedException>(() => FastCodecVideoEncoder.Create(_Stream(width, height, bitsPerPixel)))!.Message;
    Assert.That(message, Does.Contain("FastCodec"));
    var mode = bitsPerPixel == 16 ? 1 : 0;
    Assert.Throws<NotSupportedException>(
      () => FastCodecVideoDecoder.Create(_Stream(width, height, bitsPerPixel, _Format(mode, 0, bitsPerPixel, _DefaultTables))));
  }

  [Test]
  [Category("Unit")]
  public void NegativeHeightIsTakenByItsMagnitude() {
    var decoder = FastCodecVideoDecoder.Create(_Stream(16, -8, 24, _Format(1, 0, 24, _DefaultTables)));
    Assert.That(decoder.TryDecode(new(0, Convert.FromBase64String(_VENDOR_LOSSY_MIXED_16X8)), out var frame), Is.True);
    Assert.That(frame.Height, Is.EqualTo(8));
  }

  [TestCase(100000, 100000)]
  [TestCase(65536, 2048)]
  [Category("Unit")]
  public void AbsurdGeometryIsRefusedBeforeAllocating(int width, int height) {
    Assert.Throws<NotSupportedException>(() => FastCodecVideoEncoder.Create(_Stream(width, height, 24)));
    Assert.Throws<NotSupportedException>(() => FastCodecVideoDecoder.Create(_Stream(width, height, 24, _Format(0, 0, 24, _DefaultTables))));
  }

  [Test]
  [Category("Unit")]
  public void MalformedStreamFormatsAreRefused() {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, new byte[40])), "no format bytes");
      Assert.Throws<InvalidDataException>(() => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, _Format(0, 0, 24, _DefaultTables)[..201])), "cut short");
      Assert.Throws<InvalidDataException>(() => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, _Format(2, 0, 24, _DefaultTables))), "mode");
      Assert.Throws<InvalidDataException>(() => FastCodecVideoDecoder.Create(_Stream(0, 4, 24, _Format(0, 0, 24, _DefaultTables))), "empty");

      var beta = _Format(0, 0, 24, _DefaultTables);
      beta[40] = 0;
      Assert.Throws<NotSupportedException>(() => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, beta)), "version 0");

      // No probability left for the magnitudes past the table: codes far longer than sixteen bits.
      ushort[] empty = new ushort[16];
      ushort[] saturated = [1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
      Assert.Throws<InvalidDataException>(
        () => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, _Format(0, 0, 24, [empty, _LumaDefault, _ChromaDefault, _ChromaDefault]))),
        "all-zero table");
      Assert.Throws<InvalidDataException>(
        () => FastCodecVideoDecoder.Create(_Stream(8, 4, 24, _Format(0, 0, 24, [_LumaDefault, _LumaDefault, _ChromaDefault, saturated]))),
        "saturated table");
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPacketIsRefused() {
    var decoder = FastCodecVideoDecoder.Create(_Stream(16, 8, 24, _Format(1, 0, 24, _DefaultTables)));
    var good = Convert.FromBase64String(_VENDOR_LOSSY_NOISE_16X8);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, good[..100]), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Array.Empty<byte>()), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsNeverFailOutsideTheContract() {
    var lossy = FastCodecVideoDecoder.Create(_Stream(16, 8, 24, _Format(1, 0, 24, _DefaultTables)));
    var rgbEncoder = FastCodecVideoEncoder.Create(_Stream(16, 8, 24));
    var yuvEncoder = FastCodecVideoEncoder.Create(_Stream(16, 8, 16));
    rgbEncoder.TryEncode(_Rgb24(_Picture("mixed", 16, 8, 4), 16, 8), 0, out var rgbPacket);
    yuvEncoder.TryEncode(_Planar(_Picture("noise", 16, 8, 5), 16, 8), 0, out var yuvPacket);
    var cases = new (IVideoFrameDecoder Decoder, byte[] Packet, int Length)[] {
      (lossy, Convert.FromBase64String(_VENDOR_LOSSY_NOISE_16X8), 16 * 8 * 3),
      (lossy, Convert.FromBase64String(_VENDOR_LOSSY_MIXED_16X8), 16 * 8 * 3),
      (FastCodecVideoDecoder.Create(rgbEncoder.DescribeStream()), rgbPacket.Data.ToArray(), 16 * 8 * 3),
      (FastCodecVideoDecoder.Create(yuvEncoder.DescribeStream()), yuvPacket.Data.ToArray(), 16 * 8 * 2),
    };
    var random = new Random(11);

    foreach (var (decoder, good, length) in cases)
      for (var trial = 0; trial < 300; ++trial) {
        var damaged = (byte[])good.Clone();
        if (trial % 3 == 0)
          damaged = damaged[..random.Next(damaged.Length)];
        else
          for (var flips = trial % 3; flips > 0; --flips)
            damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));

        try {
          decoder.TryDecode(new(0, damaged), out var frame);
          Assert.That(frame.PixelData, Has.Length.EqualTo(length));
        } catch (InvalidDataException) {
          // The documented refusal.
        }
      }
  }

  [Test]
  [Category("Unit")]
  public void YuvStreamRefusesColourConversion() {
    var encoder = FastCodecVideoEncoder.Create(_Stream(8, 4, 16));
    Assert.Throws<NotSupportedException>(
      () => encoder.TryEncode(new RawImage { Width = 8, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[96] }, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void RgbStreamRefusesAWrongGeometry() {
    var encoder = FastCodecVideoEncoder.Create(_Stream(8, 4, 24));
    Assert.Throws<InvalidDataException>(
      () => encoder.TryEncode(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, 0, out _));
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static MediaStreamInfo _Stream(int width, int height, int bitsPerPixel, byte[]? format = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    Handler = _Tag,
    Width = width,
    Height = height,
    BitsPerPixel = bitsPerPixel,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
    CodecPrivateData = format ?? Array.Empty<byte>(),
  };

  /// <summary>
  /// A 202-byte stream format, written out by hand from the specification: BITMAPINFOHEADER, version
  /// 1.0, mode, input compression, input depth, the four tables interleaved, twenty zero bytes.
  /// </summary>
  private static byte[] _Format(int mode, uint inputCompression, int inputBits, ushort[][] tables) {
    var format = new byte[202];
    BinaryPrimitives.WriteInt32LittleEndian(format, 202);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(14), (short)inputBits);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), _Tag.Value);
    format[40] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(42), (uint)mode);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(46), inputCompression);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(50), (uint)inputBits);
    for (var i = 0; i < 16; ++i)
      for (var t = 0; t < 4; ++t)
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(54 + 2 * (4 * i + t)), tables[t][i]);

    return format;
  }

  /// <summary>The 32-bit generator behind every synthetic picture: x = x * 1103515245 + 12345, output bits 16-23.</summary>
  private sealed class Lcg(uint seed) {
    private uint _state = seed;

    public int Next() {
      this._state = this._state * 1103515245u + 12345u;
      return (int)((this._state >> 16) & 0xFF);
    }
  }

  /// <summary>
  /// The pictures the vendor DLL was given, as rows of (R, G, B) top row first. "flat" is one random
  /// colour, "ramp" a diagonal ramp per channel plus the generator's low two bits, "noise" random
  /// bytes, "extreme" random 0/255 per channel, "lowamp" a random base and amplitude 0-47 per 4x4
  /// cell, "mixed" a random choice per 4x4 cell among flat, small noise, full noise and extreme.
  /// </summary>
  private static (int R, int G, int B)[] _Picture(string kind, int width, int height, int seed) {
    var g = new Lcg(unchecked((uint)seed * 7919u + 1u));
    var pixels = new (int, int, int)[width * height];
    var flat = kind == "flat" ? (g.Next(), g.Next(), g.Next()) : default;
    var cells = new Dictionary<(int, int), int[]>();
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        (int, int, int) p;
        switch (kind) {
          case "flat":
            p = flat;
            break;
          case "ramp": {
            var c = new int[3];
            for (var k = 0; k < 3; ++k)
              c[k] = (x * 3 + y * 5 + 40 * k + (g.Next() & 3)) & 255;
            p = (c[0], c[1], c[2]);
            break;
          }
          case "noise":
            p = (g.Next(), g.Next(), g.Next());
            break;
          case "extreme":
            p = (_Extreme(g), _Extreme(g), _Extreme(g));
            break;
          case "lowamp": {
            if (!cells.TryGetValue((x / 4, y / 4), out var cell))
              cells[(x / 4, y / 4)] = cell = [g.Next() % 48, g.Next(), g.Next(), g.Next()];
            p = (_Small(g, cell[1], cell[0]), _Small(g, cell[2], cell[0]), _Small(g, cell[3], cell[0]));
            break;
          }
          case "mixed": {
            if (!cells.TryGetValue((x / 4, y / 4), out var cell))
              cells[(x / 4, y / 4)] = cell = [g.Next() & 3, g.Next(), g.Next(), g.Next(), g.Next() % 20];
            p = cell[0] switch {
              0 => (cell[1], cell[2], cell[3]),
              1 => (_Small(g, cell[1], cell[4]), _Small(g, cell[2], cell[4]), _Small(g, cell[3], cell[4])),
              2 => (g.Next(), g.Next(), g.Next()),
              _ => (_Extreme(g), _Extreme(g), _Extreme(g)),
            };
            break;
          }
          default:
            throw new ArgumentException(kind, nameof(kind));
        }

        pixels[y * width + x] = p;
      }

    return pixels;

    static int _Extreme(Lcg g) => (g.Next() & 1) != 0 ? 255 : 0;
    static int _Small(Lcg g, int start, int amplitude) => Math.Min(255, start + g.Next() % (amplitude + 1));
  }

  private static RawImage _Rgb24((int R, int G, int B)[] pixels, int width, int height) {
    var data = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i) {
      data[3 * i] = (byte)pixels[i].R;
      data[3 * i + 1] = (byte)pixels[i].G;
      data[3 * i + 2] = (byte)pixels[i].B;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data };
  }

  /// <summary>
  /// The vendor's RGB32 input: each pixel's fourth byte drawn from a second generator in bitmap
  /// (bottom-up) order. The codec ignores it.
  /// </summary>
  private static RawImage _Bgra32((int R, int G, int B)[] pixels, int width, int height, int seed) {
    var g = new Lcg(unchecked((uint)seed * 31u + 5u));
    var data = new byte[width * height * 4];
    for (var y = height - 1; y >= 0; --y)
      for (var x = 0; x < width; ++x) {
        var (r, gg, b) = pixels[y * width + x];
        var at = (y * width + x) * 4;
        data[at] = (byte)b;
        data[at + 1] = (byte)gg;
        data[at + 2] = (byte)r;
        data[at + 3] = (byte)g.Next();
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = data };
  }

  /// <summary>
  /// The vendor's YUV 4:2:2 input: each pixel pair gives luma from both pixels' first channel, U from
  /// the first pixel's second channel and V from the second pixel's third.
  /// </summary>
  private static RawImage _Planar((int R, int G, int B)[] pixels, int width, int height) {
    var chroma = width / 2;
    var data = new byte[width * height * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        data[y * width + x] = (byte)pixels[y * width + x].R;
        if ((x & 1) == 0) {
          data[width * height + y * chroma + x / 2] = (byte)pixels[y * width + x].G;
          data[width * height + chroma * height + y * chroma + x / 2] = (byte)pixels[y * width + x + 1].B;
        }
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  private static byte[] _BottomUpBgr(RawImage frame) {
    var bgr = new byte[frame.Width * frame.Height * 3];
    for (var row = 0; row < frame.Height; ++row)
      for (var x = 0; x < frame.Width; ++x) {
        var source = ((frame.Height - 1 - row) * frame.Width + x) * 3;
        var target = (row * frame.Width + x) * 3;
        bgr[target] = frame.PixelData[source + 2];
        bgr[target + 1] = frame.PixelData[source + 1];
        bgr[target + 2] = frame.PixelData[source];
      }

    return bgr;
  }

  private static string _Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
