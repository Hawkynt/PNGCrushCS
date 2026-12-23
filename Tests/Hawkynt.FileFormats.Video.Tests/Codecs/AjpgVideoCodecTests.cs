using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class AjpgVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 16, int height = 16, string tag = "AJPG") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, FrameRate = new(22, 1), TimeBase = new(1, 22),
  };

  [TestCase("AJPG", true)]
  [TestCase("ajpg", true)]
  [TestCase("MJPG", false)]
  [TestCase("JPEG", false)]
  [Category("Unit")]
  public void OnlyAjpgVideoIsAccepted(string tag, bool expected) =>
    Assert.That(AjpgVideoDecoder.Accepts(_Stream(tag: tag)), Is.EqualTo(expected));

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [Category("Unit")]
  public void LegacyFourPlanePacketDecodesAtFullSize(int pattern) {
    var decoder = AjpgVideoDecoder.Create(_Stream());
    var data = _NeutralPacket((byte)pattern);
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(16));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, data), out var sought), Is.True);
    Assert.That(sought.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void LegacyNonSquareDimensionsArePreserved() {
    var decoder = AjpgVideoDecoder.Create(_Stream(16, 10));
    Assert.That(decoder.TryDecode(new(0, _NeutralPacket(0, 16, 10)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(10));
    });
  }

  [Test]
  [Category("Unit")]
  public void NormalizedFourPlaneHeaderStoresHalfTheOutputDimensions() {
    var decoder = AjpgVideoDecoder.Create(_Stream(16, 10));
    Assert.That(decoder.TryDecode(new(0, _NeutralNormalizedPacket()), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(16));
      Assert.That(frame.Height, Is.EqualTo(10));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
  }

  [Test]
  [Category("Unit")]
  public void BytesBeforeSoiAreIgnored() {
    var packet = new byte[] { 0x41, 0x4A, 0x50, 0x47 }.Concat(_NeutralPacket(0)).ToArray();
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(16));
    Assert.That(frame.Height, Is.EqualTo(16));
  }

  [Test]
  [Category("Unit")]
  public void MalformedPacketsAreRefused() {
    var decoder = AjpgVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 255, 216, 255, 192, 0, 20 }), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _NeutralPacket(0)[..^7]), out _));
    byte[] twelveBit = [.. _NeutralPacket(0)[..91], 12, .. _NeutralPacket(0)[92..]];
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, twelveBit), out _));
  }

  [TestCase(4)]
  [TestCase(255)]
  [Category("Unit")]
  public void App1PayloadDoesNotSelectThePattern(int value) {
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, _NeutralPacket((byte)value)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
  }

  [Test]
  [Category("Unit")]
  public void CameraPacketWithoutEoiEndsAtTheNextMarker() {
    // Camera packets: 12-byte picture header, no EOI, the scan padded with fill bytes and followed by
    // unrelated buffer bytes behind a marker.
    var withEoi = _NeutralPacket(1);
    byte[] camera = [12, 0, 3, 0, 16, 0, 16, 0, 0, 0, 0, 0, .. withEoi[..^2], 0xFF, 0xFF, 0xE3, 0xD0, 0x91, 0x93, 0xFF, 0x58];
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, camera), out var frame), Is.True);
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(new(0, withEoi[..^2]), out var bare), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    Assert.That(bare.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ColouredFrameRoundTripsThroughTheBggrMosaic() {
    const int width = 32, height = 32;
    var encoder = AjpgVideoEncoder.Create(_Stream(width, height));
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < rgb.Length; i += 3) {
      rgb[i] = 200;
      rgb[i + 1] = 120;
      rgb[i + 2] = 40;
    }
    Assert.That(encoder.TryEncode(new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb }, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[..12].ToArray(), Is.EqualTo(new byte[] { 12, 0, 1, 0, width, 0, height, 0, 0, 0, 0, 0 }));
    Assert.That(AjpgVideoDecoder.Create(_Stream(width, height)).TryDecode(packet, out var decoded), Is.True);
    // The shared bilinear demosaic clamps at the picture edge to samples of another colour, so only
    // the interior is held to the bound.
    for (var y = 1; y < height - 1; ++y)
      for (var i = (y * width + 1) * 3; i < (y * width + width - 1) * 3; ++i)
        Assert.That(Math.Abs(decoded.PixelData[i] - rgb[i % 3]), Is.LessThanOrEqualTo(3), $"sample {i}");
  }

  /// <summary>
  /// A 32x16 frame of <see cref="_Synthetic"/> written by this encoder and decoded by the vendor's own
  /// decoder, Aox <c>aoxdxipl.ax</c> (MD5 c0c417f10a895f3dbed435e9b69d5240, Kensington webcam driver),
  /// as a Video for Windows driver under Wine 11 in an ICDecompress host, output BGR24 bottom-up.
  /// </summary>
  private const string _VENDOR_PACKET =
    "0c0001002000100000000000ffd8ffe1001145504a504742595200010000000000ffdb0043000503040404030504040405050506070c08070707070f0b0b090c110f1212110f111113161c1713141a1511111821181a1d1d1f1f1f13172224221e241c1e1f1effc00014080010002004012200022200032200042200ffda000e040100020003000400003f003fe4df3fea65fedfff00b74f23c8ff00bf9bb779ded8dbdf3c51ff008664ff00a87ffe39577fe1993fea1fff008e578dfc1bff00963f851ff26f9ff532ff006fff00dba791e47fdfcddbbcef6c6def9e0ff8664ffa87ff00e3947fc3327fd43fff001cafb4be0dff00cb1fc2bfffd9";

  private const string _VENDOR_FRAME = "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";

  [Test]
  [Category("Unit")]
  public void EncoderStillWritesTheVendorCheckedPacket() {
    var encoder = AjpgVideoEncoder.Create(_Stream(32, 16));
    Assert.That(encoder.TryEncode(_Synthetic(32, 16), 0, out var packet), Is.True);
    Assert.That(Convert.ToHexStringLower(packet.Data.Span), Is.EqualTo(_VENDOR_PACKET),
      "The encoder changed: decode the new packet with the vendor driver and replace both captures.");
  }

  [Test]
  [Category("Unit")]
  public void VendorDecoderReadsOurPacket() {
    // The vendor walks the mosaic from its second row and column and writes rows backwards into a
    // bottom-up DIB, so its pixel (x, y) shows mosaic position (W - 1 - x + 1, y + 1) unmirrored;
    // each output pixel keeps the sample of its own colour unchanged, except in its last column,
    // which repeats a neighbour. Our IDCT differs from the vendor's MMX one by at most one level.
    const int width = 32, height = 16;
    var vendor = Convert.FromBase64String(_VENDOR_FRAME);
    var input = _Synthetic(width, height).PixelData;
    Assert.That(AjpgVideoDecoder.Create(_Stream(width, height)).TryDecode(new(0, Convert.FromHexString(_VENDOR_PACKET)), out var ours), Is.True);
    int Vendor(int x, int y, int channel) => vendor[((height - 1 - y) * width + (width - 1 - x)) * 3 + 2 - channel];
    for (var y = 1; y < height - 1; ++y)
      for (var x = 1; x < width - 2; ++x) {
        // Native sample of the BGGR mosaic at (x, y).
        var channel = (x & 1, y & 1) switch { (0, 0) => 2, (1, 1) => 0, _ => 1 };
        var native = Vendor(x - 1, y - 1, channel);
        Assert.That(Math.Abs(native - input[(y * width + x) * 3 + channel]), Is.LessThanOrEqualTo(6), $"vendor sample ({x}, {y}) against input");
        Assert.That(Math.Abs(native - ours.PixelData[(y * width + x) * 3 + channel]), Is.LessThanOrEqualTo(1), $"vendor sample ({x}, {y}) against ours");
      }
  }

  /// <summary>
  /// The encoder's vendor claim: it still writes the packet the vendor decoder was run on, and
  /// that decoder's captured output reproduces the input.
  /// </summary>
  internal static void VerifyWithVendorCapture() {
    var tests = new AjpgVideoCodecTests();
    tests.EncoderStillWritesTheVendorCheckedPacket();
    tests.VendorDecoderReadsOurPacket();
  }

  private static RawImage _Synthetic(int width, int height) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 3;
        rgb[i] = (byte)(x * 255 / (width - 1));
        rgb[i + 1] = (byte)(y * 255 / (height - 1));
        rgb[i + 2] = (byte)((x / 8 + y / 8) % 2 == 0 ? 48 : 208);
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void OrdinaryJpegMatchesMotionJpeg() {
    var encoder = MotionJpegVideoEncoder.Create(_Stream());
    Assert.That(encoder.TryEncode(_Neutral(16, 16), 0, out var packet), Is.True);
    Assert.That(MotionJpegDecoder.Create(_Stream()).TryDecode(packet, out var expected), Is.True);
    Assert.That(AjpgVideoDecoder.Create(_Stream()).TryDecode(packet, out var actual), Is.True);
    Assert.That(actual.PixelData, Is.EqualTo(expected.PixelData));
  }

  [TestCase(16, 16)]
  [TestCase(48, 32)]
  [TestCase(1920, 1088)]
  [Category("Unit")]
  public void EncodedNeutralFramesAreIndependentKeyFrames(int width, int height) {
    var encoder = AjpgVideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(_Neutral(width, height), 12, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters("AJPG")));
    Assert.That(AjpgVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      Assert.That(decoded.PixelData.All(v => Math.Abs(v - 128) <= 3), Is.True);
    });
  }

  [TestCase(3, 2)]
  [TestCase(2, 3)]
  [TestCase(18, 16)]
  [TestCase(16, 20)]
  [Category("Unit")]
  public void DimensionsOutsideWholeMacroblocksAreRefused(int width, int height) =>
    Assert.Throws<NotSupportedException>(() => AjpgVideoEncoder.Create(_Stream(width, height)));

  [TestCase(VideoFormat.Avi)]
  [TestCase(VideoFormat.Mp4)]
  [TestCase(VideoFormat.Matroska)]
  [Category("Unit")]
  public void EncodedPacketSurvivesContainerAndRegistry(VideoFormat format) {
    var encoder = VideoFormatRegistry.CreateEncoder(_Stream());
    Assert.That(encoder.TryEncode(_Neutral(16, 16), 0, out var packet), Is.True);
    var file = VideoFormatRegistry.Mux(format, [encoder.DescribeStream()], [packet]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("AJPG")));
    Assert.That(packets, Has.Length.EqualTo(1));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream).TryDecode(packets[0], out var decoded), Is.True);
    Assert.That(decoded.PixelData.All(v => Math.Abs(v - 128) <= 3), Is.True);
  }

  private static RawImage _Neutral(int width, int height) => new() {
    Width = width, Height = height, Format = PixelFormat.Rgb24,
    PixelData = Enumerable.Repeat((byte)128, width * height * 3).ToArray(),
  };

  private static byte[] _NeutralPacket(byte pattern, int width = 16, int height = 16) => [
    0xFF, 0xD8,
    0xFF, 0xE1, 0, 14, .. "EPJPGBYR"u8, 0, pattern, 0, 0,
    0xFF, 0xDB, 0, 67, 0, .. Enumerable.Repeat((byte)1, 64),
    0xFF, 0xC0, 0, 20, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 4,
    1, 0x22, 0, 2, 0x22, 0, 3, 0x22, 0, 4, 0x22, 0,
    0xFF, 0xDA, 0, 14, 4, 1, 0, 2, 0, 3, 0, 4, 0, 0, 63, 0,
    // Four blocks: DC category 0 (00), AC EOB (1010) from Annex K luminance tables.
    0x28, 0xA2, 0x8A, 0xFF, 0xD9,
  ];

  private static byte[] _NeutralNormalizedPacket() => [
    0xFF, 0xD8,
    0xFF, 0xE1, 0, 14, .. "EPJPGBYR"u8, 0, 0, 0, 0,
    0xFF, 0xDB, 0, 67, 0, .. Enumerable.Repeat((byte)1, 64),
    0xFF, 0xC0, 0, 20, 8, 0, 5, 0, 8, 4,
    1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 4, 0x11, 0,
    0xFF, 0xDA, 0, 14, 4, 1, 0, 2, 0, 3, 0, 4, 0, 0, 63, 0,
    // Four blocks: DC category 0 (00), AC EOB (1010) from Annex K luminance tables.
    0x28, 0xA2, 0x8A, 0xFF, 0xD9,
  ];
}
