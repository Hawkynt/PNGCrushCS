using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>The VSS Wavelet Video Codec: header handling, refusals and the encoder's round trip.</summary>
/// <remarks>
/// The fixed vector is a synthetic 64x48 picture written by <see cref="VsswVideoEncoder"/>. Its expected
/// decode was produced by the vendor's own driver, <c>vsswlt.dll</c> (MD5 8f2451dcffc9b395119c0a759299ba76),
/// decompressing that packet to BGR24 under Wine; the hash is of its bottom-up rows. The driver is not
/// part of the repository.
/// </remarks>
[TestFixture]
public sealed class VsswVideoCodecTests {

  private const string _VECTOR_PACKET_SHA256 = "150B17FE4E6278B8BAF1EDBEF12365846E7A29C2D29BA5BC4CE906355CE59C6C";
  private const string _VECTOR_DRIVER_DECODE_SHA256 = "AD7369852694C7C80A4143E15657ACC0C96F5AE4CF62F21C1AF992DA2FDCBFA1";

  private static MediaStreamInfo _Stream(int width, int height, string codec = "VSSW") => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(codec),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  /// <summary>A smooth gradient with a bright square and a few hard edges, deterministic.</summary>
  internal static RawImage Picture(int width, int height, int seed) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 3;
        var inSquare = x >= width / 4 && x < width / 2 && y >= height / 4 && y < height / 2;
        pixels[i] = (byte)(inSquare ? 230 : (x * 255 / width + seed * 17) & 255);
        pixels[i + 1] = (byte)(inSquare ? 40 : y * 255 / height);
        pixels[i + 2] = (byte)((x + y) % 32 < 16 ? 200 : 60);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }

  private static string _BottomUpHash(RawImage frame) {
    var rows = new byte[frame.PixelData.Length];
    var stride = frame.Width * 3;
    for (var y = 0; y < frame.Height; ++y)
      Array.Copy(frame.PixelData, (frame.Height - 1 - y) * stride, rows, y * stride, stride);
    return Convert.ToHexString(SHA256.HashData(rows));
  }

  private static double _Psnr(byte[] a, byte[] b) {
    double sum = 0;
    for (var i = 0; i < a.Length; ++i)
      sum += (a[i] - b[i]) * (a[i] - b[i]);
    return sum == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 * a.Length / sum);
  }

  [Test]
  [Category("Unit")]
  public void DescribesAPlainBitmapHeaderAndIsRegistered() {
    var encoder = VsswVideoEncoder.Create(_Stream(64, 48));
    var stream = encoder.DescribeStream();
    var format = stream.CodecPrivateData.ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("VSSW")));
      Assert.That(format, Has.Length.EqualTo(40));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(4)), Is.EqualTo(64));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(8)), Is.EqualTo(48));
      Assert.That(BinaryPrimitives.ReadInt16LittleEndian(format.AsSpan(14)), Is.EqualTo(24));
      Assert.That(format[16..20], Is.EqualTo("VSSW"u8.ToArray()));
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<VsswVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(64, 48)), Is.InstanceOf<VsswVideoEncoder>());
    });
  }

  [Test]
  [Category("Unit")]
  public void TheFixedVectorMatchesTheVendorDriversDecode() {
    var encoder = VsswVideoEncoder.Create(_Stream(64, 48));
    Assert.That(encoder.TryEncode(Picture(64, 48, 0), 0, out var packet), Is.True);
    var decoder = VsswVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);

    Assert.Multiple(() => {
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(Convert.ToHexString(SHA256.HashData(packet.Data.Span)), Is.EqualTo(_VECTOR_PACKET_SHA256));
      Assert.That(_BottomUpHash(frame), Is.EqualTo(_VECTOR_DRIVER_DECODE_SHA256));
    });
  }

  /// <summary>
  /// The 4:2:0 conversion alone costs these pictures about 28 dB (their colours change every few
  /// pixels); the wavelet coding must add almost nothing on top of it, and a grey ramp must come back
  /// near-exactly.
  /// </summary>
  [TestCase(48, 48)]
  [TestCase(64, 48)]
  [TestCase(176, 144)]
  [TestCase(320, 240)]
  [Category("Unit")]
  public void RoundTripStaysCloseToTheSource(int width, int height) {
    var encoder = VsswVideoEncoder.Create(_Stream(width, height));
    var decoder = VsswVideoDecoder.Create(encoder.DescribeStream());
    for (var seed = 0; seed < 2; ++seed) {
      var picture = Picture(width, height, seed);
      Assert.That(encoder.TryEncode(picture, seed, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      var subsampled = FastRawImageConverter.Convert(
        FastRawImageConverter.Convert(picture, PixelFormat.Yuv420P8, RawImageColorInfo.Bt601Limited), PixelFormat.Bgr24);
      Assert.That(_Psnr(picture.PixelData, frame.PixelData), Is.GreaterThan(_Psnr(picture.PixelData, subsampled.PixelData) - 1));
      Assert.That(_Psnr(subsampled.PixelData, frame.PixelData), Is.GreaterThan(38));
    }

    var grey = new byte[width * height * 3];
    for (var i = 0; i < grey.Length; ++i)
      grey[i] = (byte)(16 + i / 3 % width * 180 / width + i / 3 / width * 50 / height);
    Assert.That(encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = grey }, 9, out var greyPacket), Is.True);
    Assert.That(decoder.TryDecode(greyPacket, out var greyFrame), Is.True);
    Assert.That(_Psnr(grey, greyFrame.PixelData), Is.GreaterThan(44));
  }

  [TestCase(16, 48)]
  [TestCase(48, 32)]
  [TestCase(50, 48)]
  [TestCase(4096, 48)]
  [Category("Unit")]
  public void TheEncoderRefusesSizesTheDriverCannotReproduce(int width, int height)
    => Assert.That(Assert.Throws<NotSupportedException>(() => VsswVideoEncoder.Create(_Stream(width, height)))!.Message,
      Does.Contain("VSSW"));

  [TestCase(0, 48)]
  [TestCase(40, 48)]
  [TestCase(64, 36)]
  [TestCase(65536, 65536)]
  [TestCase(int.MaxValue - 15, 16)]
  [Category("Unit")]
  public void TheDecoderRefusesSizesBeforeAllocating(int width, int height)
    => Assert.That(Assert.Throws<NotSupportedException>(() => VsswVideoDecoder.Create(_Stream(width, height)))!.Message,
      Does.Contain("VSSW"));

  [Test]
  [Category("Unit")]
  public void ForeignStreamsAreNotAccepted() {
    var foreign = _Stream(64, 48, "VSSV");
    Assert.Multiple(() => {
      Assert.That(VsswVideoDecoder.Accepts(foreign), Is.False);
      Assert.That(VsswVideoDecoder.Accepts(_Stream(64, 48)), Is.True);
      Assert.Throws<NotSupportedException>(() => VsswVideoDecoder.Create(foreign));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheAlternativePlaneCoderIsRefusedByName() {
    var decoder = VsswVideoDecoder.Create(_Stream(64, 48));
    byte[] packet = [0x12, 50, 0x62, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    Assert.That(Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _))!.Message,
      Does.Contain("0x12"));
  }

  [Test]
  [Category("Unit")]
  public void UnknownFiltersAndShortHeadersAreInvalid() {
    var decoder = VsswVideoDecoder.Create(_Stream(64, 48));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x13, 50, 0x40, 0, 0, 0, 0, 0, 0 }), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x13, 50 }), out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Array.Empty<byte>()), out _));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedPacketsEitherDecodeOrRefuseCleanly() {
    var encoder = VsswVideoEncoder.Create(_Stream(64, 48));
    Assert.That(encoder.TryEncode(Picture(64, 48, 3), 0, out var packet), Is.True);
    var original = packet.Data.ToArray();
    var decoder = VsswVideoDecoder.Create(encoder.DescribeStream());
    var random = new Random(1504);

    void Attempt(byte[] data) {
      try {
        if (decoder.TryDecode(new(0, data), out var frame))
          Assert.That(frame.PixelData, Has.Length.EqualTo(64 * 48 * 3));
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }

    for (var length = 0; length < original.Length; length += 5)
      Attempt(original[..length]);
    for (var trial = 0; trial < 300; ++trial) {
      var damaged = (byte[])original.Clone();
      for (var flips = 0; flips < 3; ++flips)
        damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));
      Attempt(damaged);
    }
  }
}
