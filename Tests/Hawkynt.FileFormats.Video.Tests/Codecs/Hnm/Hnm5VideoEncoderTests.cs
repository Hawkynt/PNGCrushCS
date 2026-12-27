using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

[TestFixture]
public sealed class Hnm5VideoEncoderTests {

  private static MediaStreamInfo _Request(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Ubb2Container.VideoCodec, Width = width, Height = height,
  };

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(int width, int height) {
    var encoder = Hnm5VideoEncoder.Create(_Request(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < RetroClip.Frames; ++i)
      packets.AddRange(encoder.EncodePackets(RetroClip.Picture(width, height, i, replicate: true), i));
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  [TestCase(320, 200)]
  [TestCase(64, 41)]
  [TestCase(37, 6)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void EveryPictureComesBackExactlyThroughTheDecoder(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var decoder = Hnm5VideoDecoder.Create(stream);
    var produced = 0;
    foreach (var packet in packets) {
      if (!decoder.TryDecode(packet, out var frame))
        continue;
      var source = RetroClip.Picture(width, height, produced, replicate: true);
      Assert.That(frame.PixelData, Is.EqualTo(source.PixelData), $"indices of picture {produced}");
      Assert.That(frame.ToRgb24(), Is.EqualTo(source.ToRgb24()), $"colours of picture {produced}");
      ++produced;
    }
    Assert.That(produced, Is.EqualTo(RetroClip.Frames));
  }

  [Test]
  [Category("Unit")]
  public void TheMuxedFileIsDetectedAndReplaysEveryPicture() {
    var (stream, packets) = _Encode(320, 200);
    var file = VideoIO.Mux<Ubb2Writer>([stream], packets);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Ubb2"));
    Assert.That(BitConverter.ToUInt32(file, 16), Is.EqualTo((uint)RetroClip.Frames));
    var frames = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(frames, Has.Count.EqualTo(RetroClip.Frames));
    for (var i = 0; i < frames.Count; ++i)
      Assert.That(frames[i].Image.PixelData, Is.EqualTo(RetroClip.Indices(320, 200, i)), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void PicturesUseTheCheapOperationsWhereTheyApply() {
    var (stream, packets) = _Encode(320, 200);
    Assert.Multiple(() => {
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, (byte)'P', (byte)'L', 0, 0 }));
      Assert.That(packets[0].Data.Span[..2].ToArray(), Is.EqualTo(new byte[] { 0, 0 }), "the first palette is all 256 entries");
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0, (byte)'I', (byte)'V', 0, 0 }));
    });
    var pictures = packets.Where(p => p.ContainerPrivateData.Span[1] == 'I').ToList();
    Assert.That(pictures, Has.Count.EqualTo(RetroClip.Frames));
    foreach (var picture in pictures)
      Assert.That(picture.Data.Span[^2..].ToArray(), Is.EqualTo(new byte[] { 0xE0, 1 }));
    // Picture three repeats picture two.
    Assert.That(pictures[3].Data.Length, Is.LessThan(pictures[0].Data.Length / 20));
    Assert.That(pictures[1].Data.Length, Is.LessThan(pictures[0].Data.Length / 4), "motion is coded as copies");
    Assert.That(packets.Count(p => p.ContainerPrivateData.Span[1] == 'P'), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void RequestsOutsideTheFormatAreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => Hnm5VideoEncoder.Create(_Request(641, 200)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Hnm5VideoEncoder.Create(_Request(320, 481)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Hnm5VideoEncoder.Create(_Request(320, 1)), Throws.InstanceOf<NotSupportedException>());
    });
    var encoder = Hnm5VideoEncoder.Create(_Request(32, 8));
    var notVga = RetroClip.Picture(32, 8, 0);
    notVga.Palette![0] = 2;
    Assert.That(() => encoder.TryEncode(notVga, 0, out _), Throws.InstanceOf<NotSupportedException>());
  }

  [TestCase(320, 200)]
  [TestCase(64, 41)]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheSamePictures(int width, int height) => VerifyWithNaGameTool(width, height);

  /// <summary>The check <see cref="NaGameToolOracle.VerifyEncoder"/> holds this encoder to.</summary>
  internal static void VerifyWithNaGameTool() {
    VerifyWithNaGameTool(320, 200);
    VerifyWithNaGameTool(64, 41);
  }

  private static void VerifyWithNaGameTool(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Ubb2Writer>([stream], packets));
      var pictures = RetroClip.DecodeWithGameTool(path, "hnm5", fullDepth: true);
      Assert.That(pictures, Has.Count.EqualTo(RetroClip.Frames));
      for (var i = 0; i < pictures.Count; ++i)
        Assert.That(pictures[i], Is.EqualTo(RetroClip.Picture(width, height, i, replicate: true).ToRgb24()), $"picture {i}");
    } finally {
      File.Delete(path);
    }
  }
}
