using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class MxpegVideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MXPG"), CodecId = "mxpeg",
    Width = width, Height = height, TimeBase = new Rational(1, 25),
  };

  private static RawImage _Picture(int width, int height, bool changed = false) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        pixels.AsSpan((y * width + x) * 3, 3).Fill(changed && x < 16 ? (byte)192 : (byte)64);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  [TestCase(1, 1)]
  [TestCase(33, 17)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenAnIntraPicture_WhenDecoded_ThenDimensionsAndGreyArePreserved(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    Assert.That(encoder.TryEncode(_Picture(width, height), 0, out var key), Is.True);
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(key, out var picture), Is.True);
    Assert.That(picture.Width, Is.EqualTo(width));
    Assert.That(picture.Height, Is.EqualTo(height));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(picture.ColorInfo?.Range, Is.EqualTo(RawColorRange.Full));
    Assert.That(picture.PixelData.Length, Is.EqualTo(width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2)));
    Assert.That(picture.ToRgb24().All(value => value is >= 61 and <= 67), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenAReference_WhenOnlyOneTileColumnChanges_ThenTheOtherTilesAndRepeatArePreserved() {
    var stream = _Stream(33, 17);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    encoder.TryEncode(_Picture(33, 17), 0, out var key);
    encoder.TryEncode(_Picture(33, 17, true), 1, out var delta);
    encoder.TryEncode(_Picture(33, 17, true), 2, out var repeat);
    Assert.That(delta.IsKeyFrame, Is.False);
    Assert.That(repeat.IsKeyFrame, Is.False);
    Assert.That(delta.Data.Length, Is.LessThan(key.Data.Length));
    Assert.That(MxpegVideoDecoder.Create(stream).TryDecode(delta, out _), Is.False);
    Assert.That(decoder.TryDecode(key, out var before), Is.True);
    Assert.That(decoder.TryDecode(delta, out var after), Is.True);
    var a = after.ToRgb24();
    Assert.That(a[0], Is.InRange(189, 195));
    Assert.That(a[32 * 3], Is.EqualTo(before.ToRgb24()[32 * 3]));
    Assert.That(decoder.TryDecode(repeat, out var repeated), Is.True);
    Assert.That(repeated.ToRgb24(), Is.EqualTo(a));
  }

  [Test]
  [Category("Unit")]
  public void GivenAReference_WhenTruncatedPacketArrives_ThenReferenceSurvives() {
    var stream = _Stream(32, 16);
    var encoder = MxpegVideoEncoder.Create(stream);
    var decoder = MxpegVideoDecoder.Create(stream);
    encoder.TryEncode(_Picture(32, 16), 0, out var key);
    Assert.That(decoder.TryDecode(key, out var before), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[] { 255, 216, 255, 254, 0, 20, 77 }), out _));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.ToRgb24(), Is.EqualTo(before.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void GivenACompletePictureOfAnotherSize_WhenDecoded_ThenGeometryChanges() {
    var stream = _Stream(16, 16);
    var decoder = MxpegVideoDecoder.Create(stream);
    MxpegVideoEncoder.Create(stream).TryEncode(_Picture(16, 16), 0, out var first);
    MxpegVideoEncoder.Create(_Stream(17, 19)).TryEncode(_Picture(17, 19), 1, out var second);
    Assert.That(decoder.TryDecode(first, out _), Is.True);
    Assert.That(decoder.TryDecode(second, out var resized), Is.True);
    Assert.That(resized.Width, Is.EqualTo(17));
    Assert.That(resized.Height, Is.EqualTo(19));
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  [Explicit("Point MXG_SAMPLES at a directory holding FATE's mxpeg/m1.mxg.")]
  public void EveryPictureOfTheRealMxgClipMatchesFFmpeg()
    => RealSampleComparison.Run("MXG_SAMPLES", MxpegVideoDecoder.Accepts, "yuvj420p");

  [TestCase("yuvj420p", 33, 17)]
  [TestCase("yuvj422p", 33, 17)]
  [TestCase("yuvj422p", 64, 48)]
  [Category("ExternalTool")]
  public void JpegPicturesInAnMxgClip_DecodeToFFmpegsSamplesExactly(string pixelFormat, int width, int height) {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("mxpeg-jpeg");
    try {
      // Complete JPEG pictures are MxPEG pictures. FFmpeg's MJPEG encoder writes the 4:2:0 layout
      // (Y22U11V11); its 4:2:2 has two chroma blocks a column, not the SDK's Y21U11V11 (luma 2x1,
      // chroma 1x1), so those pictures come from the image package's baseline encoder instead.
      var jpegs = new byte[3][];
      if (pixelFormat == "yuvj420p") {
        var pattern = Path.Combine(directory.FullName, "picture%d.jpg");
        var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[] {
          "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size={width}x{height}:rate=5",
          "-frames:v", "3", "-c:v", "mjpeg", "-pix_fmt", pixelFormat, "-f", "image2", pattern,
        })
          start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!) {
          var errors = process.StandardError.ReadToEnd();
          process.WaitForExit();
          Assert.That(process.ExitCode, Is.Zero, errors);
        }
        for (var i = 0; i < 3; ++i)
          jpegs[i] = File.ReadAllBytes(Path.Combine(directory.FullName, $"picture{i + 1}.jpg"));
      } else
        for (var i = 0; i < 3; ++i) {
          var rgb = new byte[width * height * 3];
          for (var j = 0; j < rgb.Length; ++j)
            rgb[j] = (byte)((j * 7 + j / (width * 3) * 13 + i * 40) & 255);
          jpegs[i] = FileFormat.Jpeg.JpegManagedEncoder.Encode(rgb, width, height, 85,
            FileFormat.Jpeg.JpegMode.Baseline, FileFormat.Jpeg.JpegSubsampling.Chroma422, optimizeHuffman: false, isGrayscale: false);
        }

      // Each picture gets the MXF timestamp comment after its SOI that both MXG demuxers key on.
      // FFmpeg's mxg demuxer stops scanning at end of input, so pad after the last EOI.
      using var stream = new MemoryStream();
      for (var i = 0; i < 3; ++i) {
        var jpeg = jpegs[i];
        var mxf = new byte[20] { 255, 254, 0, 18, 77, 88, 70, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(mxf.AsSpan(12), i * 200000L);
        stream.Write(jpeg.AsSpan(0, 2));
        stream.Write(mxf);
        stream.Write(jpeg.AsSpan(2));
      }
      stream.Write(new byte[4096]);
      var clip = Path.Combine(directory.FullName, "clip.mxg");
      File.WriteAllBytes(clip, stream.ToArray());
      var (decoded, detail, expected) = FFmpegOracle.TryDecodeUnscaled(clip, pixelFormat, withoutSimd: true);
      Assert.That(decoded, Is.True, detail);

      var container = FileFormat.Mxg.MxgContainer.FromBytes(File.ReadAllBytes(clip));
      var video = FileFormat.Mxg.MxgContainer.Streams(container).First(static s => s.Kind == MediaStreamKind.Video);
      var decoder = MxpegVideoDecoder.Create(video);
      using var actual = new MemoryStream();
      var pictures = 0;
      foreach (var packet in FileFormat.Mxg.MxgContainer.ReadPackets(container).Where(p => p.StreamIndex == video.Index))
        if (decoder.TryDecode(packet, out var picture)) {
          Assert.That(picture.Format, Is.EqualTo(pixelFormat == "yuvj422p" ? PixelFormat.Yuv422P8 : PixelFormat.Yuv420P8));
          actual.Write(picture.PixelData);
          ++pictures;
        }

      Assert.That(pictures, Is.EqualTo(3));
      Assert.That(actual.ToArray(), Is.EqualTo(expected), "native planes, sample for sample");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenA422Reference_WhenATileMaskArrives_ThenItIsRefusedByName() {
    // SOF0 16x8, Y 2x1, Cb/Cr 1x1; a complete grey picture: one MCU, DC 0, EOB everywhere.
    byte[] header = [
      0xFF, 0xD8,
      0xFF, 0xDB, 0x00, 0x43, 0x00, .. Enumerable.Repeat((byte)1, 64),
      0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x08, 0x00, 0x10, 0x03, 0x01, 0x21, 0x00, 0x02, 0x11, 0x00, 0x03, 0x11, 0x00,
    ];
    byte[] scan = [0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00];
    // Y, Y, Cb, Cr: luma DC "00" + EOB "1010", chroma DC "00" + EOB "00"; padded with ones.
    byte[] entropy = [0x28, 0xA0, 0x0F, 0xFF, 0xD9];
    var decoder = MxpegVideoDecoder.Create(_Stream(16, 8));
    Assert.That(decoder.TryDecode(new CodedPacket(0, (byte[])[.. header, .. scan, .. entropy]), out var picture), Is.True);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    Assert.That(picture.PixelData, Has.Length.EqualTo(16 * 8 * 2));
    Assert.That(picture.PixelData, Is.All.EqualTo(128));

    byte[] mxm = [0xFF, 0xFE, 0x00, 0x0F, (byte)'M', (byte)'X', (byte)'M', 0, 1, 0, 1, 0, 0, 0, 0, 0, 0x80];
    var error = Assert.Throws<InvalidDataException>(() => decoder.TryDecode(
      new CodedPacket(0, (byte[])[0xFF, 0xD8, .. mxm, .. scan, .. entropy]), out _));
    Assert.That(error!.Message, Does.Contain("4:2:0"));
  }
}
