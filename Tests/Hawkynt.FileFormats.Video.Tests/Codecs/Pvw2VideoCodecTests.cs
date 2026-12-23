using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs.Pvw2;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>The PVW2 decoder and encoder: extradata, round trips, refusals and a vector checked against the vendor driver.</summary>
[TestFixture]
public sealed class Pvw2VideoCodecTests {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("PVW2");

  /// <summary>A deterministic test picture: smooth gradients with a bright square that moves with <paramref name="frame"/>.</summary>
  internal static byte[] Picture(int width, int height, int frame) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        var inSquare = x >= frame * 3 + 4 && x < frame * 3 + 16 && y >= 6 && y < 18;
        pixels[at] = (byte)(inSquare ? 240 : x * 255 / Math.Max(1, width - 1));
        pixels[at + 1] = (byte)(inSquare ? 220 : y * 255 / Math.Max(1, height - 1));
        pixels[at + 2] = (byte)(inSquare ? 40 : (x + y) * 4 & 0xFF);
      }

    return pixels;
  }

  private static MediaStreamInfo _Requested(int width, int height)
    => new() { Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height, Codec = _Tag, TimeBase = new Rational(1, 25) };

  private static RawImage _Image(int width, int height, int frame)
    => new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = Picture(width, height, frame) };

  private static (MediaStreamInfo Stream, byte[] Packet) _Encoded(
    int width, int height, int quality = 8, Pvw2ChromaSubsampling subsampling = Pvw2ChromaSubsampling.Yuv420) {
    var encoder = Pvw2VideoEncoder.Create(_Requested(width, height), quality, subsampling);
    Assert.That(encoder.TryEncode(_Image(width, height, 0), 0, out var packet), Is.True);
    return (encoder.DescribeStream(), packet.Data.ToArray());
  }

  private static MediaStreamInfo _WithFormat(byte[] format)
    => new() { Index = 0, Kind = MediaStreamKind.Video, Codec = _Tag, CodecPrivateData = format };

  /// <summary>A copy of <paramref name="format"/> changed by <paramref name="change"/> (offsets into the extradata) and re-sealed with a correct CRC.</summary>
  private static byte[] _Edited(byte[] format, Action<byte[]> change) {
    var extradata = format[40..];
    change(extradata);
    var end = (int)BinaryPrimitives.ReadUInt32LittleEndian(extradata) + 4;
    BinaryPrimitives.WriteUInt32BigEndian(extradata.AsSpan(end - 4), Pvw2StreamFormat.Crc(extradata.AsSpan(4, end - 8)));
    return [.. format[..40], .. extradata];
  }

  private static double _Psnr(byte[] a, byte[] b) {
    var error = 0d;
    for (var i = 0; i < a.Length; ++i)
      error += (a[i] - b[i]) * (double)(a[i] - b[i]);
    return error == 0 ? double.PositiveInfinity : 10 * Math.Log10(255d * 255 * a.Length / error);
  }

  // ============================================================================================
  // Extradata
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheCrcIsTheMostSignificantBitFirstVariantWithoutFinalInversion() {
    // CRC-32/MPEG-2 check value: generator 0x04C11DB7, initial value all ones, unreflected, no final XOR.
    Assert.That(Pvw2StreamFormat.Crc("123456789"u8), Is.EqualTo(0x0376E6E7u));
  }

  [Test]
  [Category("Unit")]
  public void TheEncodersExtradataParsesAndItsCrcLeavesNoResidue() {
    var stream = Pvw2VideoEncoder.Create(_Requested(100, 76), 5, Pvw2ChromaSubsampling.Yuv422).DescribeStream();
    var format = stream.CodecPrivateData.ToArray();
    var extradata = format[40..];

    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format), Is.EqualTo(format.Length), "biSize spans the extradata");
      Assert.That(format[16..20], Is.EqualTo("PVW2"u8.ToArray()), "biCompression");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(extradata), Is.EqualTo((uint)extradata.Length - 4), "length field");
      Assert.That(Pvw2StreamFormat.Crc(extradata.AsSpan(4)), Is.Zero, "CRC residue over everything after the length field");
    });

    var header = Pvw2StreamFormat.Parse(extradata);
    Assert.Multiple(() => {
      Assert.That((header.Width, header.Height), Is.EqualTo((100, 76)));
      Assert.That(header.ChromaClass, Is.EqualTo(1));
      Assert.That((header.ChromaWidthFactor, header.ChromaHeightFactor), Is.EqualTo((2, 1)));
      Assert.That(header.DeltaMethod, Is.Zero);
      Assert.That((header.Luma.Width, header.Luma.Height, header.Luma.Levels, header.Luma.Quantiser), Is.EqualTo((100, 76, 3, 240)));
      Assert.That((header.Blue.Width, header.Blue.Height, header.Blue.Levels, header.Blue.Quantiser), Is.EqualTo((50, 76, 2, 270)));
      Assert.That(header.Red, Is.EqualTo(header.Blue), "without delta coding the second chroma plane reuses the first one's header");
      Assert.That(header.Luma.QuantiserPerFrame, Is.True);
      Assert.That(header.Luma.MinimumStep, Is.EqualTo(0.125f));
    });
  }

  [Test]
  [Category("Unit")]
  public void ADamagedExtradataByteFailsTheCrc() {
    var format = _Encoded(32, 24).Stream.CodecPrivateData.ToArray();
    format[40 + 0x44] ^= 1;
    var error = Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(_WithFormat(format)))!;
    Assert.That(error.Message, Does.Contain("CRC"));
  }

  [Test]
  [Category("Unit")]
  public void AHeaderDeltaRebuildsTheHeaderItWasMadeFrom() {
    var baseHeader = Enumerable.Range(0, 150).Select(static i => (byte)i).ToArray();
    var header = (byte[])baseHeader.Clone();
    header[3] = 0xEE;
    header[70] = 0xAB;
    header[71] = 0xCD;
    header[140] = 0x01;
    var delta = Pvw2StreamFormat.MakeDelta(header, baseHeader);

    Assert.That(delta[0], Is.Zero, "a delta opens on zero");
    Assert.That(delta.Length, Is.LessThan(20));
    Assert.That(Pvw2StreamFormat.ApplyDelta(delta, baseHeader), Is.EqualTo(header));
    Assert.That(Pvw2StreamFormat.ApplyDelta([0x50, 0x49], baseHeader), Is.EqualTo(new byte[] { 0x50, 0x49 }),
      "a delta not opening on zero is the header itself");
  }

  [TestCase(7, 7, 1)]
  [TestCase(8, 63, 2)]
  [TestCase(64, 127, 3)]
  [TestCase(128, 240, 4)]
  [Category("Unit")]
  public void LevelsFollowTheShorterSideAsTheVendorEncoderChoosesThem(int shorter, int longer, int expected)
    => Assert.That(Pvw2StreamFormat.EncoderLevels(longer, shorter), Is.EqualTo(expected));

  // ============================================================================================
  // Registration and round trips
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheCodecIsRegisteredBothWays() {
    var stream = _Encoded(16, 16).Stream;
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(_Requested(16, 16)), Is.True);
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<Pvw2VideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(_Requested(16, 16)), Is.InstanceOf<Pvw2VideoEncoder>());
    });
  }

  [TestCase(64, 48, 10, Pvw2ChromaSubsampling.Yuv420, 26)]
  [TestCase(37, 23, 10, Pvw2ChromaSubsampling.Yuv444, 26)]
  [TestCase(38, 24, 8, Pvw2ChromaSubsampling.Yuv422, 23)]
  [TestCase(96, 64, 5, Pvw2ChromaSubsampling.Yuv410, 20)]
  [TestCase(8, 8, 10, Pvw2ChromaSubsampling.Yuv420, 20)]
  [TestCase(176, 144, 1, Pvw2ChromaSubsampling.Yuv420, 15)]
  [Category("Unit")]
  public void ARoundTripComesBackClose(int width, int height, int quality, Pvw2ChromaSubsampling subsampling, double minimumPsnr) {
    var encoder = Pvw2VideoEncoder.Create(_Requested(width, height), quality, subsampling);
    var decoder = Pvw2VideoDecoder.Create(encoder.DescribeStream());
    for (var frame = 0; frame < 2; ++frame) {
      var picture = _Image(width, height, frame);
      Assert.That(encoder.TryEncode(picture, frame, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(decoder.TryDecode(packet, out var back), Is.True);
      Assert.Multiple(() => {
        Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, PixelFormat.Bgr24)));
        Assert.That(_Psnr(picture.PixelData, back.PixelData), Is.GreaterThan(minimumPsnr), $"frame {frame}");
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void HigherQualityCodesMoreBytesAndComesBackCloser() {
    var picture = _Image(64, 48, 0);
    var (coarse, coarsePsnr) = _CodeAt(1);
    var (fine, finePsnr) = _CodeAt(10);
    Assert.That(fine, Is.GreaterThan(coarse));
    Assert.That(finePsnr, Is.GreaterThan(coarsePsnr));

    (int Bytes, double Psnr) _CodeAt(int quality) {
      var encoder = Pvw2VideoEncoder.Create(_Requested(64, 48), quality);
      encoder.TryEncode(picture, 0, out var packet);
      Pvw2VideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var back);
      return (packet.Data.Length, _Psnr(picture.PixelData, back.PixelData));
    }
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TruncatedFramesAreRefused() {
    var (stream, packet) = _Encoded(32, 24);
    foreach (var length in new[] { 0, 3, 5, 8, 12, packet.Length / 2, packet.Length - 3 })
      Assert.Throws<InvalidDataException>(
        () => Pvw2VideoDecoder.Create(stream).TryDecode(new CodedPacket(0, packet[..length]), out _), $"{length} bytes");
  }

  [Test]
  [Category("Unit")]
  public void ForeignInputIsRefused() {
    var (stream, packet) = _Encoded(32, 24);
    var foreign = (byte[])packet.Clone();
    foreign[11] = 0x42; // the luma plane's pass marker
    Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(stream).TryDecode(new CodedPacket(0, foreign), out _));

    var bare = new byte[40];
    Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(_WithFormat(bare)));
    var text = new byte[300];
    "This is not PVW2 extradata at all."u8.CopyTo(text.AsSpan(40));
    Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(_WithFormat(text)));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizesAreRefused() {
    var format = _Encoded(32, 24).Stream.CodecPrivateData.ToArray();
    var huge = _Edited(format, static x => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(0x44), 65535));
    Assert.That(Assert.Throws<NotSupportedException>(() => Pvw2VideoDecoder.Create(_WithFormat(huge)))!.Message, Does.Contain("PVW2"));

    var overlong = _Edited(format, static x => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(0x54), 0x7FFFFFF0));
    Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(_WithFormat(overlong)));

    var (stream, packet) = _Encoded(32, 24);
    var lying = (byte[])packet.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(lying.AsSpan(5), 0xFFFFFFF0);
    Assert.Throws<InvalidDataException>(() => Pvw2VideoDecoder.Create(stream).TryDecode(new CodedPacket(0, lying), out _));

    Assert.Throws<NotSupportedException>(() => Pvw2VideoEncoder.Create(_Requested(100000, 16)));
    Assert.Throws<NotSupportedException>(() => Pvw2VideoEncoder.Create(_Requested(4, 4)));
    Assert.Throws<ArgumentOutOfRangeException>(() => Pvw2VideoEncoder.Create(_Requested(16, 16), 11));
  }

  [TestCase(0x0C, 1u, "RGB mode")]
  [TestCase(0x4C, 8u, "gray")]
  [TestCase(0x10, 10u, "downsampled")]
  [TestCase(0x50, 3u, "version")]
  [Category("Unit")]
  public void UnsupportedSettingsAreRefusedByName(int offset, uint value, string feature) {
    var format = _Edited(_Encoded(32, 24).Stream.CodecPrivateData.ToArray(),
      x => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(offset), value));
    var error = Assert.Throws<NotSupportedException>(() => Pvw2VideoDecoder.Create(_WithFormat(format)))!;
    Assert.That(error.Message, Does.Contain("PVW2").And.Contain(feature));
  }

  [Test]
  [Category("Unit")]
  public void OtherFiltersAreRefusedByName() {
    var format = _Edited(_Encoded(32, 24).Stream.CodecPrivateData.ToArray(), static x => {
      var at = x.AsSpan().LastIndexOf("b09"u8); // the luma codec header's vertical filter
      "d04"u8.CopyTo(x.AsSpan(at));
    });
    var error = Assert.Throws<NotSupportedException>(() => Pvw2VideoDecoder.Create(_WithFormat(format)))!;
    Assert.That(error.Message, Does.Contain("PVW2").And.Contain("d04"));
  }

  [Test]
  [Category("Unit")]
  public void DeltaRectanglesAreRefusedByName() {
    var (stream, packet) = _Encoded(32, 24);
    var format = _Edited(stream.CodecPrivateData.ToArray(), static x => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(0x14), 2));
    var decoder = Pvw2VideoDecoder.Create(_WithFormat(format));
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet), out _), Is.True);

    byte[] rectangles = [1, 0, 0, 0, 0, 2];
    var error = Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new CodedPacket(0, rectangles), out _))!;
    Assert.That(error.Message, Does.Contain("PVW2").And.Contain("rectangles"));
  }

  [Test]
  [Category("Unit")]
  public void AKeptPlaneReusesTheLastDecodedOne() {
    var (stream, packet) = _Encoded(32, 24);
    var format = _Edited(stream.CodecPrivateData.ToArray(), static x => BinaryPrimitives.WriteUInt32LittleEndian(x.AsSpan(0x14), 2));
    var decoder = Pvw2VideoDecoder.Create(_WithFormat(format));
    decoder.TryDecode(new CodedPacket(0, packet), out var first);

    byte[] keepAll = [4, 0, 0, 0, 0, 0, 0, 0];
    Assert.That(decoder.TryDecode(new CodedPacket(0, keepAll), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
    Assert.Throws<InvalidDataException>(
      () => Pvw2VideoDecoder.Create(_WithFormat(format)).TryDecode(new CodedPacket(0, keepAll), out _),
      "nothing to keep before the first frame");
  }

  [Test]
  [Category("Unit")]
  public void DamagedFramesAreRefusedWithoutRunawayWork() {
    var (stream, packet) = _Encoded(48, 40, 10);
    MalformedInputProbe.Run(packet, data => Pvw2VideoDecoder.Create(stream).TryDecode(new CodedPacket(0, data), out _), flips: 300);
  }

  [Test]
  [Category("Unit")]
  public void DamagedFormatsAreRefusedWithoutRunawayWork() {
    var (stream, packet) = _Encoded(48, 40);
    MalformedInputProbe.Run(stream.CodecPrivateData.ToArray(),
      data => Pvw2VideoDecoder.Create(_WithFormat(data)).TryDecode(new CodedPacket(0, packet), out _), flips: 300);
  }

  // ============================================================================================
  // The vendor driver
  // ============================================================================================

  /// <summary>
  /// A 64x48 stream written by <see cref="Pvw2VideoEncoder"/> at quality 8, 4:2:0, from <see cref="Picture"/>
  /// frame 0. Its expected decode was captured from the vendor driver <c>pvwv220.dll</c> (version
  /// 1.0.0.29), run under Wine through a Video for Windows <c>ICDecompress</c> host asking for 24-bit RGB:
  /// SHA-256 over rows 8 to 38 (top-down, 64 x 3 bytes each), the longest band of rows its evaluation
  /// overlay leaves untouched at this size. The driver cannot run in CI, so the digest stands in for it.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void TheCommittedVectorDecodesAsTheVendorDriverDecodesIt() {
    var encoder = Pvw2VideoEncoder.Create(_Requested(64, 48));
    encoder.TryEncode(_Image(64, 48, 0), 0, out var packet);
    Assert.That(Convert.ToHexString(SHA256.HashData(packet.Data.Span)), Is.EqualTo(_VECTOR_PACKET_SHA256),
      "the encoder still writes the committed vector");
    var vector = Convert.FromBase64String(_VECTOR_PACKET);
    Assert.That(vector, Is.EqualTo(packet.Data.ToArray()));

    Pvw2VideoDecoder.Create(encoder.DescribeStream()).TryDecode(new CodedPacket(0, vector), out var picture);
    var rows = picture.PixelData.AsSpan(_VECTOR_FIRST_ROW * 64 * 3, (_VECTOR_END_ROW - _VECTOR_FIRST_ROW) * 64 * 3);
    Assert.That(Convert.ToHexString(SHA256.HashData(rows)), Is.EqualTo(_VECTOR_DRIVER_SHA256));
  }

  private const int _VECTOR_FIRST_ROW = 8;
  private const int _VECTOR_END_ROW = 39;
  private const string _VECTOR_PACKET_SHA256 = "391517243BFF0872587C88AFAAFD93C237B2524B95473B32CE5265BFD0D8B2B8";
  private const string _VECTOR_DRIVER_SHA256 = "27F77688EC377B17BE519D34DF1BF350FD5E0BDE78266AC2CCDFDB1CD88639FF";
  /// <summary>The 480-byte packet itself, so the decoder is pinned even if the encoder changes.</summary>
  private const string _VECTOR_PACKET =
    "3AEAAAEKAQAAeACRAP+K7dKUVsgDdMZ5MZNaue4OR93vo6U7NROCaOlCA45tejmS30wrC+DyNclIY4f3SzEkUumDIYaTb+GhUqsK"
    + "x+1z6msYkLG5Jp57xK3SEAKaZ+Oj6ntLGKkTRi5Vx22ZZhhVWyba7nnbE1LsqbjBeSC+z0cQjK3ZKwxWcrZogNYffEXQ2XF/RiGX"
    + "VR9DuuGrZyA6FwoW7qiXss0xxffbMILZeKMYypkeVOEjqRc+3y6pQ3OSnW0JhMbh0z/44Q8bxpZk6tDQ9L5QglvR+kbi7/+Ga1Vs"
    + "WLSmDWRTWjzcVi3lghIyOwCaaM/7/rDZpQ56aexZnZpAhqnX6wVNp8raE7Mw+n7joQBOAAAAZACRAP+mAg+RlV8GWhCVr2UHkCyl"
    + "RLdpdf2mZQgs60A5uQnzBfkMlpAGE2sJJIeRIhWctR0ZpuGt5oZ8vfPZJ7Yo4ZVQ+gdJ54ChAKEAdwAAAGQAkQD/viXkdoQpWCX8"
    + "YBFZuCimrA6bTeyU3EaBBSgKnMQVQS7AdQ8RxVpyDc2a3TgfDKRPDKb72zkmh1TmuxYSiFUHXtTLPYjXbCLwA07pfW9iPj78jcAY"
    + "/PMKkcZXtJT20/uvQqbeUAdnjKEF56jpOosrAKEA";
}
