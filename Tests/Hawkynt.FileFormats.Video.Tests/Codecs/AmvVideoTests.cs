using System;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class AmvVideoTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AMV "),
    Width = width, Height = height, FrameRate = new Rational(16, 1),
  };

  [Test]
  [Category("Unit")]
  public void CapturedFFmpegAmvPacketMatchesReferencePlanes() {
    // FFmpeg 7.1.5: testsrc2=size=16x16:rate=15, one AMVF AVI frame,
    // extracted with -c:v copy -f data and decoded with -pix_fmt yuvj420p.
    // The compressed fixture and its independent reference are test data,
    // not output from the managed JPEG implementation.
    var packet = Convert.FromBase64String(
      "/9jB09UEmoz7vLkTylWXGSgbgkfhVuCOE6MNS87dc/6r7ZtO4p5m3dj129+vvWCwvIr2Sa143LtPQhhjkEHrUml/2rfXxeH55Nnl4+ULswfl29Me1FbJsRCUuXZW1t0XT0f9Jnp4jEx5pyatfm/zv8l/w5//2Q==");
    var expected = Convert.FromBase64String(
      "STw8Uj83V0geGBouYm+vvUZCMj9GSFIxGCorI1Jwq51ETiUPEREbDgIAAQkqHUM+OkQSAxcSFxshDQEDHAUuM0hBCw4qFgYAAAMPEy8eNBpJSh4KAwAaKyIJAAsmCTI/OEMkCQk+g4CUdTYAEjCGlE8/EAItgpIrGpWOCiCLqiA8XRYXlZQ6OAAYlpiXnjYoTVILFJqSMVEfAoeanZIVOVJGDReemT6PiSWcl52pMI9PSR0alphAlZQOjpWZmByiUlAhG42YNEIQBaeTk6wbNk9NEhyGn1EWBBKOpaKRKzJKTgsaWHmITwySjw4OlKImTVoRERQwnpOiih8LDyeQpOH22tD//8aj47SrqZ+8vH3vq3yFkoiImbmcimBFg51TcnktOYw8AGpbYD5RgkcYWVuBS06cYSmJLYVuFzB8eEmsq422ZmLKKbKMcbOOZZ9ip4uDlJKTmX7ecYyxpZ+Mn+mc1KJx2Mxs/5LFwITGx3j9qrSkiMrMdvmcgaOwrqma");
    Assert.That(AmvVideoDecoder.Create(_Stream(16, 16)).TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData, Has.Length.EqualTo(expected.Length));
    Assert.That(frame.PixelData, Is.EqualTo(expected), "FFmpeg's simple_idct reconstruction is matched exactly");
  }

  [Test]
  [Category("Unit")]
  public void GivenHandCodedDcBlocks_WhenDecoded_ThenFixedQuantizerAndOrientationAreCorrect() {
    // Annex K codes: Y DC differences +8, 0, -16, 0, each followed by EOB;
    // Cb and Cr each encode DC 0 and EOB. Q60 luma DC is 13, so +/-8
    // reconstructs +/-13 around 128. The first two blocks are the bottom row.
    byte[] coded = [0xFF, 0xD8, 0xB1, 0x45, 0x67, 0xD1, 0x40, 0x1F, 0xFF, 0xD9];
    var decoder = AmvVideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new(0, coded), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.PixelData[..128], Is.All.EqualTo(115));
      Assert.That(frame.PixelData[128..256], Is.All.EqualTo(141));
      Assert.That(frame.PixelData[256..], Is.All.EqualTo(128));
      Assert.That(frame.ColorInfo?.Range, Is.EqualTo(RawColorRange.Full));
    });
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, coded), out var next), Is.True);
    Assert.That(next.PixelData, Is.EqualTo(frame.PixelData));
  }

  [TestCase(1, 1)]
  [TestCase(16, 16)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenNeutralMcus_WhenDecoded_ThenEveryNativeSampleIsNeutral(int width, int height) {
    // Four Y blocks (00 1010), then Cb and Cr (00 00 each).
    // An MCU is exactly 32 bits for this picture, with no stuffing.
    var mcus = ((width + 15) / 16) * ((height + 15) / 16);
    var coded = new byte[4 + 4 * mcus];
    coded[0] = 0xFF;
    coded[1] = 0xD8;
    for (var i = 0; i < mcus; ++i) {
      coded[2 + 4 * i] = 0x28;
      coded[3 + 4 * i] = 0xA2;
      coded[4 + 4 * i] = 0x8A;
    }
    coded[^2] = 0xFF;
    coded[^1] = 0xD9;
    Assert.That(AmvVideoDecoder.Create(_Stream(width, height)).TryDecode(new(0, coded), out var frame), Is.True);
    Assert.That(frame.PixelData.Length, Is.EqualTo(width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)));
    Assert.That(Array.TrueForAll(frame.PixelData, sample => sample == 128), Is.True);
  }

  [TestCase(16, 16)]
  [TestCase(17, 25)]
  [TestCase(160, 120)]
  [Category("Unit")]
  public void GivenAsymmetricPicture_WhenEncoded_ThenIndependentDecoderRestoresOrientation(int width, int height) {
    var stream = _Stream(width, height);
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      pixels.AsSpan(y * width * 3, width * 3).Fill(y < height / 2 ? (byte)40 : (byte)200);
    var encoder = AmvVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 7, out var packet), Is.True);
    Assert.Multiple(() => {
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
      Assert.That(packet.Data.Span[..2].ToArray(), Is.EqualTo(new byte[] { 255, 216 }));
      Assert.That(packet.Data.Span[^2..].ToArray(), Is.EqualTo(new byte[] { 255, 217 }));
    });
    for (var i = 2; i < packet.Data.Length - 2; ++i)
      if (packet.Data.Span[i] == 255)
        Assert.That(packet.Data.Span[i + 1], Is.Zero, "Only stuffed FF bytes may occur in the scan.");
    var decoder = AmvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    var luma = frame.PixelData;
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(luma[0], Is.InRange(35, 45));
      Assert.That(luma[width * height - 1], Is.InRange(195, 205));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidOrEmptyPacket_WhenDecoded_ThenNoFabricatedPicture() {
    var decoder = AmvVideoDecoder.Create(_Stream(16, 16));
    Assert.That(decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: Array.Empty<byte>()), out _), Is.False);
    foreach (var bytes in new byte[][] { [255], [255, 216, 255, 217], [255, 216, 255, 218, 255, 217], [255, 216, 0] })
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(StreamIndex: 0, Data: bytes), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingDimensions_WhenCreated_ThenRefused() {
    Assert.Throws<NotSupportedException>(() => AmvVideoDecoder.Create(_Stream(0, 16)));
    Assert.Throws<NotSupportedException>(() => AmvVideoEncoder.Create(_Stream(16, 65536)));
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  [Explicit("Point AMV_SAMPLE_DIR at the corpus from https://samples.ffmpeg.org/amv/.")]
  public void EveryPictureOfTheRealAmvCorpusMatchesFFmpeg()
    => RealSampleComparison.Run("AMV_SAMPLE_DIR", AmvVideoDecoder.Accepts, "yuvj420p");
}
