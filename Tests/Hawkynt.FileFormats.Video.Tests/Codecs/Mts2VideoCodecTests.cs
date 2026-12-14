using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using FileFormat.Asf;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Mts2VideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 17, int height = 9) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MTS2"),
    Width = width, Height = height, BitsPerPixel = 24,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  [Test]
  public void RegistryRecognizesMts2() {
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream()), Is.InstanceOf<Mts2VideoEncoder>());
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<Mts2VideoDecoder>());
  }

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(1920, 1080)]
  public void NativeSamplesRoundTripAndRepeat(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = Mts2VideoEncoder.Create(stream);
    var decoder = Mts2VideoDecoder.Create(stream);
    var data = new byte[width * height * 3];
    new Random(1525).NextBytes(data);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = data };
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(first.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(first, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
    Assert.That(encoder.TryEncode(image, 1, out var repeat), Is.True);
    Assert.That(repeat.IsKeyFrame, Is.False);
    Assert.That(decoder.TryDecode(repeat, out decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void ZeroCoefficientDctReconstructsNeutralSamples() {
    // 10 DCT; four luma blocks each DC 00, EOB 1010; two chroma each DC 00, EOB 00.
    byte[] packet = [0,16,0,16,0,0,50,0,0x8A,0x28,0xA2,0x80,0x00];
    var decoder = Mts2VideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(Enumerable.Repeat((byte)128, 16 * 16 * 3).ToArray()));
  }

  [Test]
  public void AsfXescCarriesMts2AndPreservesReferenceAcrossDelta() {
    const int width = 32, height = 16;
    var stream = _Stream(width, height);
    var encoder = Mts2VideoEncoder.Create(stream);
    var data = new byte[width * height * 3];
    Array.Fill(data, (byte)128);
    var first = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = data };
    Assert.That(encoder.TryEncode(first, 0, out var key), Is.True);
    var changed = (byte[])data.Clone();
    changed[0] = 100;
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = changed,
    }, 1, out var delta), Is.True);
    Assert.That(delta.IsKeyFrame, Is.False);

    var bytes = VideoIO.Mux<AsfWriter>([encoder.DescribeStream()], [key, delta]);
    var container = AsfContainer.FromBytes(bytes);
    Assert.That(AsfContainer.FileExtensions, Does.Contain(".xesc"));
    Assert.That(AsfWriter.FileExtensions, Does.Contain(".xesc"));
    var decoder = VideoFormatRegistry.CreateDecoder(AsfContainer.Streams(container)[0]);
    var packets = AsfContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(decoder.TryDecode(packets[0], out var picture), Is.True);
    Assert.That(picture.PixelData, Is.EqualTo(data));
    Assert.That(decoder.TryDecode(packets[1], out picture), Is.True);
    Assert.That(picture.PixelData, Is.EqualTo(changed));
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Download ScreenCapture.xesc and sample.xesc from fate-suite.ffmpeg.org/mts2/ into MTS2_SAMPLES.")]
  public void RealXescSamplesMatchFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("MTS2_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set MTS2_SAMPLES to the FATE corpus directory.");
    foreach (var name in new[] { "ScreenCapture.xesc", "sample.xesc" }) {
      var path = Path.Combine(directory!, name);
      Assert.That(File.Exists(path), Is.True, name);
      Assert.That(VideoFormatRegistry.ReadStreams(File.ReadAllBytes(path)).Any(Mts2VideoDecoder.Accepts), Is.True, name);
    }
    RealSampleComparison.Run("MTS2_SAMPLES", Mts2VideoDecoder.Accepts, "yuv444p");
  }

  private static byte[] _Packet(int width, int height, int quality, string syntax, int type = 0) {
    var data = new byte[8 + (syntax.Length + 7) / 8];
    data[0] = (byte)(width >> 8);
    data[1] = (byte)width;
    data[2] = (byte)(height >> 8);
    data[3] = (byte)height;
    data[4] = (byte)(type == 0 ? 2 : 3);
    data[6] = (byte)quality;
    data[7] = (byte)type;
    for (var i = 0; i < syntax.Length; ++i)
      if (syntax[i] == '1')
        data[8 + i / 8] |= (byte)(1 << (7 - i % 8));
    return data;
  }

  [Test]
  public void VectorRowsSupportBothSpansAndAboveRowSelectors() {
    // Two luma entries (0 and 1), one zero entry for each chroma.
    var syntax = "11" + "10" + "00" + "111101" + "1000" + "1000";
    syntax += "01" + "0111" + "1"; // two spans, split at 8, change second selector
    syntax += "100";               // copy the above selectors
    syntax += "101" + "0011";      // copy above, toggle at column 3
    syntax += "11" + new string('0', 16); // reset to selector zero
    syntax += string.Concat(Enumerable.Repeat("100", 12));

    var decoder = Mts2VideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, _Packet(16, 16, 100, syntax)), out var frame), Is.True);
    var expected = new byte[16 * 16 * 3];
    for (var y = 0; y < 3; ++y)
      Array.Fill(expected, (byte)1, y * 16 + 8, 8);
    expected[2 * 16 + 3] = 1;
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [TestCase(100, 173, "10101101")]
  [TestCase(99, 172, "101011")]
  public void VectorLiteralCacheUsesQualityDependentSamplePrecision(int quality, byte value, string literal) {
    // Four zero luma entries, then the fifth (escape) selector.
    var syntax = "11" + "0" + "00000000" + "1000" + "1000";
    syntax += "11" + "1" + "11" + "1" + literal;
    syntax += new string('0', 30); // unchanged selector and cached literal
    syntax += string.Concat(Enumerable.Repeat("100" + new string('0', 16), 15));

    var decoder = Mts2VideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, _Packet(16, 16, quality, syntax)), out var frame), Is.True);
    var expected = new byte[16 * 16 * 3];
    Array.Fill(expected, value, 0, 256);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [TestCase(50, 130)]
  [TestCase(75, 129)]
  [TestCase(100, 128)]
  public void DctDcPredictionUsesQualityDependentQuantisation(int quality, byte luma) {
    // DC difference +1 in the first luma block; the following three predict it.
    var syntax = "10" + "0101" + "1010" + string.Concat(Enumerable.Repeat("001010", 3)) + "00000000";
    var decoder = Mts2VideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, _Packet(16, 16, quality, syntax)), out var frame), Is.True);
    var expected = Enumerable.Repeat((byte)128, 16 * 16 * 3).ToArray();
    Array.Fill(expected, luma, 0, 256);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  public void NarrowInterPacketLeavesUncodedColumnsAndBadPacketLeavesReferenceIntact() {
    var decoder = Mts2VideoDecoder.Create(_Stream(32, 16));
    // One zero entry per component, each row using the second span's unchanged selector.
    var zero = "11" + "11100" + "1000" + "1000" + new string('0', 48);
    Assert.That(decoder.TryDecode(new(0, _Packet(32, 16, 100, zero + zero)), out _), Is.True);

    // Luma vector entry +1, chroma zero, only one of the two macroblocks.
    var one = "11" + "111111101" + "1000" + "1000" + new string('0', 48);
    Assert.That(decoder.TryDecode(new(0, _Packet(16, 16, 100, one, 1)), out var frame), Is.True);
    var expected = new byte[32 * 16 * 3];
    for (var y = 0; y < 16; ++y)
      Array.Fill(expected, (byte)1, y * 32, 16);
    Assert.That(frame.PixelData, Is.EqualTo(expected));

    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(32, 16, 100, "11", 1)), out _));
    Assert.That(decoder.TryDecode(new(0, _Packet(32, 16, 100, "", 2)), out frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  public void TruncatedAndMissingReferencePacketsAreRejected() {
    var decoder = Mts2VideoDecoder.Create(_Stream(16, 16));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] {0,16,0,16,0,0,100,2}), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] {0,16,0,16,0,0,100,0,0xC0}), out _));
  }
}
