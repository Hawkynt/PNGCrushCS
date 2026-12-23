using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Winx;

/// <summary>
/// WINX (Winnov Video 2): the decoder and encoder in <c>Codecs/Winx</c>, checked against output
/// captured from the vendor's own decoder.
/// </summary>
/// <remarks>
/// The vendor's <c>wnvwinx.dll</c> ("Winnov WAVI1-WINX 1.3", 93,184 bytes, from
/// samples.ffmpeg.org/drivers32/newcodecpack) cannot run here, so what it produced is committed
/// instead: it was loaded under Wine by a small Video for Windows host (ICM_DECOMPRESS to YUY2) and
/// fed the packets below. The hand-built packets are laid out from <c>SPEC.md</c> with the test's
/// own bit writer, not by the encoder; the encoder's packets were muxed into AVI by this package,
/// demuxed by an independent script and decoded by the DLL. Every captured value is a YUY2 picture
/// (Y0 U Y1 V per macropixel, rows top to bottom), or its SHA-256.
/// </remarks>
[TestFixture]
public sealed class WinxVideoCodecTests {

  // ---------------------------------------------------------------------------------------------
  // Decoder

  [Test]
  [Category("Unit")]
  public void WinxHasADecoderAndAnEncoder() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(16, 8)), Is.InstanceOf<WinxVideoDecoder>());
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(static e => e.CodecName == "Winnov WINX (WINX)");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("WINX")));
  }

  [Test]
  [Category("Unit")]
  public void AcceptsNamesTheCodecAndNothingElse() {
    Assert.Multiple(() => {
      Assert.That(WinxVideoDecoder.Accepts(_Stream(8, 8)), Is.True);
      Assert.That(WinxVideoDecoder.Accepts(_Stream(8, 8, "winx")), Is.True, "the tag is matched without regard to case");
      Assert.That(WinxVideoDecoder.Accepts(_Stream(8, 8, "WNV1")), Is.False, "the sibling codec is a different bitstream");
      Assert.That(WinxVideoDecoder.Accepts(_Stream(8, 8, "WINY")), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(12, 8)]
  [TestCase(16, 12)]
  [TestCase(1, 1)]
  public void SidesThatAreNotMultiplesOfEightAreRefusedByName(int width, int height) {
    Assert.Throws<NotSupportedException>(() => WinxVideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => WinxVideoEncoder.Create(_Stream(width, height)));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizesAreRefusedBeforeAnythingIsAllocated() {
    Assert.Throws<InvalidDataException>(() => WinxVideoDecoder.Create(_Stream(0, 0)));
    Assert.Throws<NotSupportedException>(() => WinxVideoDecoder.Create(_Stream(65_528, 65_528)));
  }

  [Test]
  [Category("Unit")]
  public void ATileOfModeThreeDecodesAsTheVendorDecodesIt() {
    // One 8x8 tile in mode 3 carrying escapes (the first at the top of the six-bit range) and every
    // delta of the book many times over, so the predictors wrap below nought and above 255. The
    // expected picture is the vendor DLL's YUY2 output for this very packet.
    var decoder = WinxVideoDecoder.Create(_Stream(8, 8));
    Assert.That(decoder.TryDecode(_Packet(_VectorA), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    Assert.That(Convert.ToHexStringLower(ToYuy2(frame)), Is.EqualTo(_VectorAVendorOutput));
  }

  [Test]
  [Category("Unit")]
  public void ModeOneSkippedTilesAndTheEndModeDecodeAsTheVendorDecodesThem() {
    // A 16x8 stream of three pictures: a mode-1 tile and a mode-3 tile; a skipped tile and a mode-1
    // tile ended by the end mode; and the empty picture (the end mode alone), which repeats the
    // one before it. The hashes are of the vendor DLL's YUY2 output for these packets.
    var decoder = WinxVideoDecoder.Create(_Stream(16, 8));
    string[] expected = [
      "e8b247bfd4873502ea50ef2db2c09e6f11f51b86e380acdbdfdfee3b7d933f3b",
      "7fc3172b45f394274ae6d3fd9cc7e47e532d29a72077ed44ce0d711471aee6c1",
      "7fc3172b45f394274ae6d3fd9cc7e47e532d29a72077ed44ce0d711471aee6c1",
    ];
    string[] packets = [_VectorB0, _VectorB1, _VectorB2];
    for (var i = 0; i < packets.Length; ++i) {
      Assert.That(decoder.TryDecode(_Packet(packets[i]), out var frame), Is.True);
      Assert.That(_Sha256(ToYuy2(frame)), Is.EqualTo(expected[i]), $"picture {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void SkippedTilesBeforeTheFirstPictureAreZero() {
    // The vendor decoder starts from a picture of zero samples: a lone delta picture shows them in
    // every tile it skips.
    var decoder = WinxVideoDecoder.Create(_Stream(16, 8));
    Assert.That(decoder.TryDecode(_Packet(_VectorB1), out var frame), Is.True);
    var yuy2 = ToYuy2(frame);
    for (var row = 0; row < 8; ++row)
      Assert.That(yuy2.AsSpan(row * 32, 16).ToArray(), Is.All.EqualTo(0), $"row {row} of the skipped tile");
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketRepeatsThePictureBefore() {
    var decoder = WinxVideoDecoder.Create(_Stream(16, 8));
    Assert.That(decoder.TryDecode(_Packet(_VectorB0), out var first), Is.True);
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
  }

  [Test]
  [Category("Unit")]
  [TestCase(0x5)]
  [TestCase(0x9)]
  [TestCase(0xB)]
  [TestCase(0xD)]
  [TestCase(0x7)]
  public void AnUnknownTileModeIsRefusedByName(int mode) {
    var decoder = WinxVideoDecoder.Create(_Stream(8, 8));
    var packet = new byte[16];
    packet[0] = (byte)mode;
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, packet), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains($"mode {mode}"));
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedPacketIsRefusedAndLeavesThePictureUntouched() {
    var decoder = WinxVideoDecoder.Create(_Stream(16, 8));
    Assert.That(decoder.TryDecode(_Packet(_VectorB0), out var before), Is.True);

    var cut = _Packet(_VectorB0).Data.ToArray()[..40];
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, cut), out _), Throws.TypeOf<InvalidDataException>());

    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out var after), Is.True);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData), "a refused packet must not leave half a picture behind");
  }

  [Test]
  [Category("Unit")]
  public void RandomBytesNeverReadOutOfRange() {
    var random = new Random(1506);
    var decoder = WinxVideoDecoder.Create(_Stream(32, 16));
    for (var i = 0; i < 500; ++i) {
      var data = new byte[random.Next(0, 300)];
      random.NextBytes(data);
      try {
        decoder.TryDecode(new CodedPacket(0, data), out var frame);
        Assert.That(frame.PixelData, Has.Length.EqualTo(32 * 16 * 2));
      } catch (InvalidDataException) {
        // refused by name
      }
    }
  }

  [Test]
  [Category("Conformance")]
  public void ThePublicSampleDecodesAsTheVendorDecodesIt() {
    // samples.ffmpeg.org/V-codecs/WINX/winx-codec.avi (MD5 6cbab3e7e435800927b1a2dd85385b28): 202
    // pictures of 160x120. The hash is of the vendor DLL's YUY2 decode of all of them in order.
    var directory = Environment.GetEnvironmentVariable("WINX_SAMPLES");
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "winx-codec.avi");
    if (path is null || !File.Exists(path))
      Assert.Inconclusive("Set WINX_SAMPLES to a directory holding winx-codec.avi.");

    var container = AviContainer.FromFile(new FileInfo(path!));
    var stream = AviContainer.Streams(container).First(static s => s.Kind == MediaStreamKind.Video);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder, Is.InstanceOf<WinxVideoDecoder>());

    using var all = new MemoryStream();
    var count = 0;
    foreach (var packet in AviContainer.ReadPackets(container, stream.Index)) {
      Assert.That(decoder!.TryDecode(packet, out var frame), Is.True);
      all.Write(ToYuy2(frame));
      ++count;
    }

    Assert.That(count, Is.EqualTo(202));
    Assert.That(_Sha256(all.ToArray()), Is.EqualTo("b13aee9d3f8a9983abf6f5472f27d663dfc9259f5872ed5805303396b850ab5a"));
  }

  // ---------------------------------------------------------------------------------------------
  // Encoder

  [Test]
  [Category("Unit")]
  public void PicturesOnTheGridRoundTripExactly() {
    var encoder = WinxVideoEncoder.Create(_Stream(24, 16));
    var decoder = WinxVideoDecoder.Create(encoder.DescribeStream());
    foreach (var seed in new[] { 1, 2, 3 }) {
      var picture = Quantised(Picture(24, 16, seed));
      Assert.That(encoder.TryEncode(picture, seed, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"picture {seed}");
    }
  }

  [Test]
  [Category("Unit")]
  public void PicturesOffTheGridComeBackWithinTwoLevels() {
    var encoder = WinxVideoEncoder.Create(_Stream(16, 16));
    var decoder = WinxVideoDecoder.Create(encoder.DescribeStream());
    var data = new byte[16 * 16 * 2];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 7);
    var picture = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Yuv422P8, PixelData = data };

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.PixelData!.All(static b => b % 4 == 0), Is.True, "every sample lands on the multiples of four");
      Assert.That(decoded.PixelData!.Zip(data, static (d, s) => Math.Abs(d - s)).Max(), Is.LessThanOrEqualTo(3),
        "255 goes to 252; everything else moves at most two levels");
      Assert.That(decoded.PixelData!.Zip(data, static (d, s) => s >= 252 ? 0 : Math.Abs(d - s)).Max(), Is.LessThanOrEqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnUnchangedPictureIsTheVendorsEmptyPacket() {
    // Every tile skipped leaves the end mode alone: the 16-byte packet the vendor encoder writes for
    // a picture that did not change.
    var encoder = WinxVideoEncoder.Create(_Stream(32, 16));
    var picture = Picture(32, 16, 9);
    Assert.That(encoder.TryEncode(picture, 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(picture, 1, out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.IsKeyFrame, Is.True);
      Assert.That(second.IsKeyFrame, Is.False);
      Assert.That(Convert.ToHexStringLower(second.Data.Span), Is.EqualTo("0f" + new string('0', 30)));
      Assert.That(first.Data.Length % 4, Is.EqualTo(0), "padded to four bytes and twelve more, as the vendor pads");
    });
  }

  [Test]
  [Category("Unit")]
  public void KeyFramesComeEveryThirtyPictures() {
    var encoder = WinxVideoEncoder.Create(_Stream(16, 8));
    var keys = new List<int>();
    for (var i = 0; i < 65; ++i) {
      Assert.That(encoder.TryEncode(Picture(16, 8, i), i, out var packet), Is.True);
      if (packet.IsKeyFrame)
        keys.Add(i);
    }

    Assert.That(keys, Is.EqualTo(new[] { 0, 30, 60 }));
  }

  [Test]
  [Category("Unit")]
  public void ATileOnTheCoarseGridIsWrittenInModeOne() {
    // A flat tile of a multiple of eight is shorter in mode 1 (its escape carries five bits, not six).
    var encoder = WinxVideoEncoder.Create(_Stream(8, 8));
    var data = Enumerable.Repeat((byte)200, 8 * 8 * 2).ToArray();
    Assert.That(encoder.TryEncode(new RawImage { Width = 8, Height = 8, Format = PixelFormat.Yuv422P8, PixelData = data }, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[0] & 0xF, Is.EqualTo(1), "the tile's four mode bits");

    var decoder = WinxVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.All.EqualTo(200));
  }

  [Test]
  [Category("Unit")]
  public void PicturesTheVendorDecoderRefusesAreNotWritten() {
    Assert.Throws<NotSupportedException>(() => WinxVideoEncoder.Create(_Stream(1288, 1024)));
    Assert.Throws<NotSupportedException>(() => WinxVideoEncoder.Create(_Stream(1280, 1032)));
    Assert.DoesNotThrow(() => WinxVideoEncoder.Create(_Stream(1280, 1024)));
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfAnotherGeometryIsRefused() {
    var encoder = WinxVideoEncoder.Create(_Stream(16, 8));
    Assert.That(() => encoder.TryEncode(Picture(8, 16, 0), 0, out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("16x8"));
  }

  [Test]
  [Category("Unit")]
  public void TheStreamSurvivesAnAviRoundTrip() {
    var encoder = WinxVideoEncoder.Create(_Stream(32, 16));
    var packets = Enumerable.Range(0, 3).Select(i => {
      Assert.That(encoder.TryEncode(Picture(32, 16, i), i, out var packet), Is.True);
      return packet;
    }).ToList();

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var container = AviContainer.FromBytes(avi);
    var stream = AviContainer.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("WINX")));
    var read = AviContainer.ReadPackets(container, stream.Index).ToList();
    Assert.That(read.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
    Assert.That(read.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)));
  }

  /// <summary>
  /// The encoder's packets for these sequences were muxed into AVI by this package and decoded by
  /// the vendor DLL; the hash is of the DLL's YUY2 output for all pictures in order. This package's
  /// decoder must land on the same samples.
  /// </summary>
  internal static readonly object[][] VendorVectors = [
    [8, 8, 2, "d49db2a30b550a93cfbaa9a6de445ce1c0581abba11d1aed74b4d1ad69102964", false],
    [24, 40, 3, "a815362d200e305c3f2675689a58f2ef0a08e7ed4cccc0bea91e1c507b47a539", false],
    [160, 120, 35, "d18d89734c5266be4dfa6e2bb7b65480101b8fe33e493e0f223a4e806cf3a7d1", false],
    [1280, 1024, 2, "fad6085c8580d549a13f5b7295ddc18d09e5157465605e0d8d9668d761290da2", false],
    [64, 32, 4, "421a8f6102e622269a2798f4d7b4cc8b51d69943cda670f86a98b909d029b997", true],
  ];

  /// <summary>Runs every captured vector; the encoder oracle fixture calls this for the vendor-codec claim.</summary>
  internal static void VerifyWithVendorCapture() {
    foreach (var vector in VendorVectors)
      new WinxVideoCodecTests().TheVendorDecoderReadsTheEncodersPacketsAsThisDecoderDoes(
        (int)vector[0], (int)vector[1], (int)vector[2], (string)vector[3], (bool)vector[4]);
  }

  [TestCaseSource(nameof(VendorVectors))]
  [Category("Conformance")]
  public void TheVendorDecoderReadsTheEncodersPacketsAsThisDecoderDoes(int width, int height, int count, string expected, bool coarse = false) {
    var encoder = WinxVideoEncoder.Create(_Stream(width, height));
    var decoder = WinxVideoDecoder.Create(encoder.DescribeStream());
    using var all = new MemoryStream();
    // The coarse sequence sits on the multiples of eight, so the encoder writes its tiles in mode 1.
    foreach (var picture in Sequence(width, height, count).Select(p => coarse ? Coarse(p) : p)) {
      Assert.That(encoder.TryEncode(picture, null, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      all.Write(ToYuy2(decoded));
    }

    Assert.That(_Sha256(all.ToArray()), Is.EqualTo(expected));
  }

  // ---------------------------------------------------------------------------------------------
  // Fixtures

  /// <summary>
  /// A synthetic picture: gradients in all three planes, off the coding grid, with a pseudo-random
  /// ripple from a fixed generator.
  /// </summary>
  internal static RawImage Picture(int width, int height, int seed) {
    var chromaWidth = width / 2;
    var data = new byte[width * height * 2];
    var state = (uint)seed * 2654435761u + 12345u;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        state = state * 1103515245u + 12345u;
        data[y * width + x] = (byte)(x * 3 + y * 5 + seed * 11 + ((state >> 16) & 7));
      }

    var luma = width * height;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        data[luma + y * chromaWidth + x] = (byte)(128 + x * 9 - y * 3 + seed);
        data[luma + chromaWidth * height + y * chromaWidth + x] = (byte)(96 + y * 7 + x + seed * 3);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  /// <summary>
  /// A sequence that moves a 16x16 block across a fixed background, so delta pictures skip most
  /// tiles, with every seventh picture replaced wholesale.
  /// </summary>
  internal static IEnumerable<RawImage> Sequence(int width, int height, int count) {
    var background = Picture(width, height, 5);
    for (var i = 0; i < count; ++i) {
      if (i % 7 == 6) {
        yield return Picture(width, height, i);
        continue;
      }

      var data = (byte[])background.PixelData!.Clone();
      var left = i * 8 % Math.Max(8, width - 8);
      var top = i * 8 % Math.Max(8, height - 8);
      for (var y = top; y < Math.Min(height, top + 16); ++y)
        for (var x = left; x < Math.Min(width, left + 16); ++x)
          data[y * width + x] = (byte)(240 - i);
      yield return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
    }
  }

  internal static RawImage Quantised(RawImage picture) => new() {
    Width = picture.Width,
    Height = picture.Height,
    Format = picture.Format,
    PixelData = picture.PixelData!.Select(static b => (byte)Math.Min(252, (b + 2) & ~3)).ToArray(),
  };

  internal static RawImage Coarse(RawImage picture) => new() {
    Width = picture.Width,
    Height = picture.Height,
    Format = picture.Format,
    PixelData = picture.PixelData!.Select(static b => (byte)(b & ~7)).ToArray(),
  };

  /// <summary>The planar picture as YUY2, the layout the vendor decoder writes.</summary>
  internal static byte[] ToYuy2(RawImage frame) {
    var width = frame.Width;
    var height = frame.Height;
    var chromaWidth = width / 2;
    var data = frame.PixelData!;
    var luma = width * height;
    var result = new byte[width * height * 2];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        var o = (y * chromaWidth + x) * 4;
        result[o] = data[y * width + x * 2];
        result[o + 1] = data[luma + y * chromaWidth + x];
        result[o + 2] = data[y * width + x * 2 + 1];
        result[o + 3] = data[luma + chromaWidth * height + y * chromaWidth + x];
      }

    return result;
  }

  private static string _Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  private static CodedPacket _Packet(string hex) => new(0, Convert.FromHexString(hex));

  private static MediaStreamInfo _Stream(int width, int height, string tag = "WINX") => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(tag),
    Handler = CodecTag.FromCharacters(tag),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 15),
    FrameRate = new Rational(15, 1),
  };

  // Hand-built packets, laid out from SPEC.md with an independent bit writer: escapes, every delta,
  // both coded modes, skips and the end mode, zero-padded the way the vendor pads.

  /// <summary>8x8, one mode-3 tile, then the end mode.</summary>
  private const string _VectorA =
    "f3fff7f9ed3ff9dbe7b7cf6f9fdf3ebf7d7efbfcf6f9edf3dbe7b7cf6f9fdf3eff679fdf3ebf7d7efbfcf6f9edf3dbe7"
    + "b7cf6f9fdf3ebf7d7efbfcfeabcf6f9fdf3ebf7d7efbfcf6f9edf3dbe7b7cf6f9fdf3ebf7d7efbdffef6f9edf3dbe7b7"
    + "0f000000000000000000000000000000";

  /// <summary>The vendor DLL's YUY2 decode of <see cref="_VectorA"/>.</summary>
  private const string _VectorAVendorOutput =
    "fcfc0ce80890f0e40078fcf4e474f4dcf084d8d8e86ce4e8cc68dcd0d878c0ccd060ccdcb45cc4c4c06c9cc0ac54a8d0"
    + "9050a0b89c6084b4944890c4784488ac84546ca87c3c78b8603870a06c4854a8643060b8482c58a0543c3c9c4c2448ac"
    + "302040943c302490341830a01814288824240c84b40cb0949808a87ca4188c78";

  /// <summary>16x8: a mode-1 tile and a mode-3 tile, no end mode (every tile is coded).</summary>
  private const string _VectorB0 =
    "f1ff7dbefecbd7e7ebf3f5f9fa7c7dbe3e5f9fafcfd7e7ebf3f5f9fafc239fafcfd7e7ebf3f5f9fa7c7dbe3e5f9fafcf"
    + "d7e7ebf3fd5f9fafcfd7e7ebf3f5f9fa7c7dbe3e5f9fafcfd7e7ebf3f5efbe3e5f9fafcfd7fcfff979f36fbef979f3f3"
    + "e6e7cdcf9b9f373f6f7edefcbcf979f3f3e6e7cdcf7f9a9f373f6f7edefcbcf979f3f3e6e7cdcf9b9f373f6f7edefcbc"
    + "ffeccf9b9f373f6f7edefcbcf979f3f3e6e7cdcf9b9f373f6f7edefcbf6f7edefcbcf979030000000000000000000000"
    + "00000000";

  /// <summary>16x8: a skipped tile, a mode-1 tile, the end mode.</summary>
  private const string _VectorB1 =
    "e2ffcf9f3bffe7ce9f3b7feefcb9f3e7ce9f3b7feefcb9f3e7ce9f3b7feefcb9f3e75fcd9f3b7feefcb9f3e7ce9f3b7f"
    + "eefcb9f3e7ce9f3b7feefcb9f3e7feb73f77fedcf973e7cf9d3f77fedcf973e7cf9d3f77fedcf973e7cf9d7f78e7cf9d"
    + "3f77fedc79000000000000000000000000000000";

  /// <summary>16x8: the end mode alone.</summary>
  private const string _VectorB2 =
    "0f000000000000000000000000000000";
}
