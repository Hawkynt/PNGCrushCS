using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MobiclipVideoDecoderTests {

  private static MediaStreamInfo _Stream(int width = 16, int height = 16) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MOBI"), CodecId = "mobiclip",
    Width = width, Height = height,
  };

  // Key frame, MODS variant, table 0, quantiser 12; one macroblock: pattern 0 (Exp-Golomb 1),
  // no prediction flag, luma mode 3 (DC), chroma mode 3. 17 bits, MSB-first in 16-bit LE words.
  private static readonly byte[] _GreyKeyFrame = [0x2D, 0x86, 0x00, 0x80];

  [Test]
  [Category("Unit")]
  public void DcKeyFrameWithoutResidualIsMidGrey() {
    var decoder = MobiclipVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _GreyKeyFrame, 0, 0, 1, true), out var picture), Is.True);
    Assert.Multiple(() => {
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(picture.PixelData, Has.Length.EqualTo(384));
      Assert.That(picture.PixelData.All(static b => b == 128), Is.True);
      Assert.That(picture.ColorInfo?.Matrix, Is.EqualTo(RawMatrixCoefficients.YCgCo), "The MODS variant codes YCgCo.");
      Assert.That(decoder.ConsumedBytes, Is.EqualTo(4), "17 bits round up to two 16-bit words.");
    });
  }

  [Test]
  [Category("Unit")]
  public void RegistryBuildsTheDecoderForMobiclipStreams() {
    Assert.That(MobiclipVideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(global::Hawkynt.FileFormats.Video.VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<MobiclipVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void GeometryThatIsNotWholeMacroblocksOrIsAbsurdIsRefusedBeforeAllocating() {
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => MobiclipVideoDecoder.Create(_Stream(24, 16)));
      Assert.Throws<NotSupportedException>(() => MobiclipVideoDecoder.Create(_Stream(65536, 65536)));
      Assert.Throws<NotSupportedException>(() => MobiclipVideoDecoder.Create(_Stream(0, 16)));
    });
  }

  [Test]
  [Category("Unit")]
  public void PredictedPictureBeforeAnyKeyFrameIsRefused() {
    var decoder = MobiclipVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0x00, 0x40 }, 0, 0, 1, false), out _));
  }

  [Test]
  [Category("Unit")]
  public void PacketTooShortForTheMacroblocksIsRefused() {
    var decoder = MobiclipVideoDecoder.Create(_Stream(256, 192));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _GreyKeyFrame, 0, 0, 1, true), out _));
  }

  [Test]
  [Category("Unit")]
  public void RandomBytesEitherDecodeOrRaiseInvalidData() {
    var random = new Random(1462);
    for (var i = 0; i < 200; ++i) {
      var decoder = MobiclipVideoDecoder.Create(_Stream(32, 32));
      var packet = new byte[random.Next(1, 64)];
      random.NextBytes(packet);
      packet[1] |= 0x80;
      try {
        decoder.TryDecode(new(0, packet, 0, 0, 1, true), out _);
        random.NextBytes(packet);
        packet[1] &= 0x7F;
        decoder.TryDecode(new(0, packet, 1, 1, 1, false), out _);
      } catch (InvalidDataException) {
      }
    }
  }

  /// <summary>Every picture of the MODS and MOFLEX cuts in <c>MODS_SAMPLE_DIR</c> against FFmpeg's yuv420p.</summary>
  [Test]
  [Category("ExternalTool")]
  public void RealSamplesMatchFFmpegSampleForSample()
    => RealSampleComparison.Run("MODS_SAMPLE_DIR", MobiclipVideoDecoder.Accepts, "yuv420p");
}
