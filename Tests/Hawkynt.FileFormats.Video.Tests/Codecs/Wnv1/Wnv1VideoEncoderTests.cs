using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Wnv1;

/// <summary>
/// WNV1 (Winnov Videum), <c>WNV1</c>: the encoder beside <see cref="Wnv1VideoDecoderTests"/>, checked
/// by round trip through the decoder, by the packet layout it writes, by the grid it snaps pictures
/// onto, and by ffmpeg reading back what it writes.
/// </summary>
[TestFixture]
public sealed class Wnv1VideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void Wnv1HasAnEncoderOfItsOwn() {
    var entry = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == "Winnov WNV1 (WNV1)");
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Codec, Is.EqualTo(CodecTag.FromCharacters("WNV1")));
    Assert.That(entry.VerifiedBy, Does.Contain(ConformanceOracle.FFmpeg));
  }

  [Test]
  [Category("Unit")]
  public void OddWidthIsRefusedByName() {
    // Two pixels to a macropixel leaves no half of one, and the decoder refuses the same widths for
    // the same reasons — a stream the encoder accepts must be one the decoder can read back.
    Assert.Throws<NotSupportedException>(() => Wnv1VideoEncoder.Create(_Stream(33, 17)));
    Assert.Throws<NotSupportedException>(() => Wnv1VideoEncoder.Create(_Stream(1, 1)));
  }

  [Test]
  [Category("Unit")]
  public void AStreamWithNoPixelsIsRefusedByName() {
    Assert.Throws<InvalidDataException>(() => Wnv1VideoEncoder.Create(_Stream(0, 0)));
  }

  [Test]
  [Category("Unit")]
  public void ThePacketCarriesTheHeaderAndTheBitstream() {
    // Eight header bytes — the shift of one asked for in the third byte's high nibble, seven, and
    // the picture's own size restated at bytes four through seven the way the films carry it — and
    // then the picture. Every picture is a key frame: the codec is intra-only, with no picture
    // depending on another.
    var encoder = Wnv1VideoEncoder.Create(_Stream(4, 2));
    Assert.That(encoder.TryEncode(_OnGridPattern(4, 2, 1), 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);

    var data = packet.Data.ToArray();
    Assert.Multiple(() => {
      Assert.That(data[2], Is.EqualTo(0x70), "the high nibble asks for a shift of one, the finest the reference honours");
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2)), Is.EqualTo((ushort)4));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6, 2)), Is.EqualTo((ushort)2));
      Assert.That(data.Length, Is.GreaterThanOrEqualTo(8), "the header and at least the picture's first bits");
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(16, 8)]
  [TestCase(34, 18)]
  [TestCase(8, 5)]   // an odd height, which nothing about 4:2:2 forbids
  [TestCase(2, 2)]
  [TestCase(16, 17)] // an odd height and a height the macropixel rows divide unevenly into
  public void PicturesOnTheGridRoundTripByteExact(int width, int height) {
    // A picture whose samples already sit on the grid of even values — the grid a shift of one codes
    // onto — goes in and comes back identical, the deltas staying within the table's signed reach or
    // riding the escape, and the prediction chains the decoder runs being the ones the encoder wrote.
    var encoder = Wnv1VideoEncoder.Create(_Stream(width, height));
    var decoder = Wnv1VideoDecoder.Create(encoder.DescribeStream());

    foreach (var seed in new[] { 0, 3, 17 }) {
      var picture = _OnGridPattern(width, height, seed);
      Assert.That(encoder.TryEncode(picture, seed, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"seed {seed} at {width}x{height}");
    }
  }

  [Test]
  [Category("Unit")]
  [TestCase(0, 0)]
  [TestCase(1, 2)]
  [TestCase(2, 2)]
  [TestCase(3, 4)]
  [TestCase(253, 254)]
  [TestCase(254, 254)]
  [TestCase(255, 254)]
  public void ASampleSnapsToTheNearerEvenValueTiesUpwardAndTheTopSnapsDown(int value, int expected) {
    // The grid a shift of one codes onto is the even values: a sample off it moves to the nearer
    // even value, ties upward — and two hundred and fifty-five, which has no even neighbour above
    // it, snaps to two hundred and fifty-four, the grid's top. A picture of one value comes back
    // entirely on that value's snapped form.
    var encoder = Wnv1VideoEncoder.Create(_Stream(4, 2));
    var decoder = Wnv1VideoDecoder.Create(encoder.DescribeStream());
    var picture = _ConstantYuv422P8(4, 2, (byte)value);

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.All.EqualTo(expected), $"a picture of {value} comes back as {expected}");
  }

  [Test]
  [Category("Unit")]
  public void PicturesOffTheGridComeBackWithinOneLevel() {
    // A picture whose samples sit all over the byte range — odd values and the top of it included —
    // comes back with every sample on the grid of even values and no sample moved further than one
    // level from where it went in, the bound the grid of even values implies.
    var encoder = Wnv1VideoEncoder.Create(_Stream(16, 17));
    var decoder = Wnv1VideoDecoder.Create(encoder.DescribeStream());
    var data = new byte[16 * 17 * 2];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i & 0xFF);
    var picture = new RawImage { Width = 16, Height = 17, Format = PixelFormat.Yuv422P8, PixelData = data };

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.Multiple(() => {
      Assert.That(decoded.PixelData!.Count(static b => b % 2 != 0), Is.EqualTo(0),
        "every sample comes back on the grid of even values");
      Assert.That(decoded.PixelData!.Zip(picture.PixelData!, static (d, s) => Math.Abs((int)d - s)).Max(),
        Is.LessThanOrEqualTo(1), "no sample moves further than one level");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfAnotherGeometryThanTheStreamIsRefused() {
    var encoder = Wnv1VideoEncoder.Create(_Stream(16, 8));
    Assert.That(() => encoder.TryEncode(_OnGridPattern(8, 16, 0), 0, out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("16x8"));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(320, 240, 3)]
  [TestCase(64, 48, 3)]
  [TestCase(16, 17, 3)]  // an odd height
  [TestCase(1920, 1080, 1)]
  public void EncodedStreamDecodesBitExactInFFmpeg(int width, int height, int frameCount) {
    // The encoder is the package's own — FFmpeg has no WNV1 encoder to compare with — so the check
    // runs the other way round: packets written here are muxed into an AVI and read back through
    // FFmpeg's decoder as yuv422p planes, and the on-grid pictures that go in must come back byte
    // for byte. A packet the reference's decoder cannot read is not a WNV1 packet whatever it looks
    // like, and this is where that would show.
    FFmpegOracle.RequireAvailable();

    var frames = frameCount == 1
      ? new[] { _OnGridPattern(width, height, 3) }
      : new[] {
          _ConstantYuv422P8(width, height, 0),
          _OnGridPattern(width, height, 3),
          _OnGridPattern(width, height, 17),
        };

    var encoder = Wnv1VideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    foreach (var frame in frames) {
      Assert.That(encoder.TryEncode(frame, packets.Count, out var packet), Is.True);
      packets.Add(packet);
    }

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), $"wnv1-{width}x{height}-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, avi);
      var frameBytes = width * height * 2;
      var (decoded, output, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames.Length, "yuv422p", frameBytes);
      Assert.That(decoded, Is.True, output);

      var expected = frames.SelectMany(static f => f.PixelData).ToArray();
      Assert.That(raw, Is.EqualTo(expected));
    } finally {
      try { File.Delete(path); } catch { /* best effort */ }
    }
  }

  // ============================================================================================

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("WNV1"),
    Handler = CodecTag.FromCharacters("WNV1"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _ConstantYuv422P8(int width, int height, byte value) {
    var data = new byte[width * height * 2];
    Array.Fill(data, value);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }

  /// <summary>A picture whose samples already sit on the grid of even values, so a round trip
  /// through the codec has nothing to snap and must come back identical.</summary>
  private static RawImage _OnGridPattern(int width, int height, int seed) {
    var cw = width / 2;
    var yLen = width * height;
    var cLen = cw * height;
    var data = new byte[yLen + 2 * cLen];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = (byte)((x * 7 + y * 11 + seed * 29) & 0xFE);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < cw; ++x) {
      data[yLen + y * cw + x] = (byte)((x * 13 + y * 5 + seed * 17) & 0xFE);
      data[yLen + cLen + y * cw + x] = (byte)((x * 19 + y * 3 + seed * 23) & 0xFE);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = data };
  }
}