extern alias Images;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mj2;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video.Tests.Formats;
using Images::FileFormat.Jpeg2000;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mj2;

[TestFixture]
public sealed class Mj2ContainerTests {

  private const int _WIDTH = 32;
  private const int _HEIGHT = 24;

  /// <summary>Lossless JPEG 2000 codestreams of a moving RGB pattern, one per frame at 25 frames a second.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Clip(int frames) {
    var packets = new List<CodedPacket>();
    for (var f = 0; f < frames; ++f) {
      var pixels = new byte[_WIDTH * _HEIGHT * 3];
      for (var i = 0; i < pixels.Length; ++i)
        pixels[i] = (byte)(i * 5 + f * 17 + (i / (_WIDTH * 3)) * 3);

      var image = new Jpeg2000File { Width = _WIDTH, Height = _HEIGHT, ComponentCount = 3, BitsPerComponent = 8, PixelData = pixels };
      packets.Add(new(0, Jpeg2000Writer.ToCodestreamBytes(image), f, f, Duration: 1, IsKeyFrame: true));
    }

    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mjp2"), CodecId = "jpeg2000",
      Width = _WIDTH, Height = _HEIGHT, TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    return (stream, packets);
  }

  [Test]
  [Category("Unit")]
  public void WriterOutputIsDetectedAndReadsBackEveryCodestream() {
    var (stream, packets) = _Clip(6);
    var file = VideoIO.Mux<Mj2Writer>([stream], packets);
    var container = Mj2Container.FromBytes(file);
    var streams = Mj2Container.Streams(container);
    var read = Mj2Container.ReadPackets(container).ToArray();
    var header = Mj2Container.ReadJp2Header(streams[0].CodecPrivateData.Span);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mj2));
      Assert.That(container.MajorBrand, Is.EqualTo("mjp2"));
      Assert.That(container.IsSimpleProfile, Is.True);
      Assert.That(streams.Count, Is.EqualTo(1));
      Assert.That(streams[0].CodecId, Is.EqualTo("jpeg2000"));
      Assert.That(streams[0].Width, Is.EqualTo(_WIDTH));
      Assert.That(streams[0].Height, Is.EqualTo(_HEIGHT));
      Assert.That(header, Is.EqualTo(new Mj2Container.Jp2Header(_WIDTH, _HEIGHT, 3, 7, 16, 1)));
      Assert.That(read.Length, Is.EqualTo(packets.Count));
      for (var i = 0; i < read.Length; ++i) {
        var stored = read[i].Data.ToArray();
        Assert.That(stored[4..8], Is.EqualTo("jp2c"u8.ToArray()), $"sample {i} is a contiguous codestream box");
        Assert.That(stored[8..], Is.EqualTo(packets[i].Data.ToArray()), $"sample {i}");
        Assert.That(read[i].IsKeyFrame, Is.True);
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void DetectionTellsMotionFromStillsAndFromPlainIsoMedia() {
    var (stream, packets) = _Clip(2);
    var mj2 = VideoIO.Mux<Mj2Writer>([stream], packets);

    // The same signature box before a JP2 still's file type is not a film.
    var still = (byte[])mj2.Clone();
    "jp2 "u8.CopyTo(still.AsSpan(20));
    "jp2 "u8.CopyTo(still.AsSpan(28));
    "jp2 "u8.CopyTo(still.AsSpan(32));

    var mpeg2 = StreamingOracle.Clip("MPG2", 4);
    var mp4 = VideoIO.Mux<Mp4Writer>([mpeg2.Stream], mpeg2.Packets);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(still), Is.Not.EqualTo(VideoFormat.Mj2));
      Assert.That(VideoFormatRegistry.Detect(mp4), Is.EqualTo(VideoFormat.Mp4));
      Assert.Throws<NotSupportedException>(() => Mj2Container.FromBytes(still));
      Assert.Throws<NotSupportedException>(() => Mj2Container.FromBytes(mp4));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedInputAndForeignCodecsAreRefused() {
    var (stream, packets) = _Clip(2);
    var file = VideoIO.Mux<Mj2Writer>([stream], packets);
    var mpeg2 = StreamingOracle.Clip("MPG2", 2);
    Assert.Multiple(() => {
      Assert.That(() => Mj2Container.FromBytes(file[..60]), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>());
      Assert.That(() => Mj2Container.FromBytes(file[..12]), Throws.InstanceOf<NotSupportedException>());
      Assert.Throws<NotSupportedException>(() => Mj2Writer.Create([mpeg2.Stream], VideoMetadata.Empty));
      Assert.Throws<InvalidDataException>(() => Mj2Writer.Create([stream], VideoMetadata.Empty).WritePacket(mpeg2.Packets[0]));
    });
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDemuxesTheWriterOutputToTheSamePackets() {
    StreamingOracle.Require("mov,mp4,m4a,3gp,3g2,mj2");
    FFmpegOracle.RequireComponent("decoder", "jpeg2000");
    var (stream, packets) = _Clip(12);
    var file = VideoIO.Mux<Mj2Writer>([stream], packets);
    var temp = Directory.CreateTempSubdirectory("mj2-oracle-");
    try {
      var path = Path.Combine(temp.FullName, "clip.mj2");
      File.WriteAllBytes(path, file);
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Pts, p.Dts, p.Size, p.Key)).ToArray();
      var ours = Mj2Container.ReadPackets(Mj2Container.FromBytes(file)).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length, p.IsKeyFrame)).ToArray();
      Assert.That(theirs, Is.EqualTo(ours));
      Assert.That(StreamingOracle.Streams(path)[0].Codec, Is.EqualTo("jpeg2000"));
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, _WIDTH, _HEIGHT);
      Assert.That(decoded, Is.True, output);
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>Real Motion JPEG 2000 films (not committed) demux like ffprobe says, and survive a packet copy.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealFilesDemuxLikeFFmpegAndSurviveAPacketCopy() {
    var root = Environment.GetEnvironmentVariable("MJ2_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set MJ2_SAMPLES to a folder of real .mj2 files.");

    StreamingOracle.Require("mov,mp4,m4a,3gp,3g2,mj2");
    var files = Directory.GetFiles(root!, "*.mj2").Where(static f => new FileInfo(f).Length < 200_000_000).ToArray();
    Assert.That(files, Is.Not.Empty);
    var temp = Directory.CreateTempSubdirectory("mj2-copy-");
    try {
      foreach (var path in files) {
        var container = Mj2Container.FromBytes(File.ReadAllBytes(path));
        var ours = Mj2Container.ReadPackets(container).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Data.Length)).ToArray();
        var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Pts, p.Dts, p.Size)).ToArray();
        Assert.That(ours, Is.EqualTo(theirs), path);

        var copy = Path.Combine(temp.FullName, Path.GetFileName(path));
        File.WriteAllBytes(copy, VideoIO.Mux<Mj2Writer>(Mj2Container.Streams(container), Mj2Container.ReadPackets(container)));
        var copied = StreamingOracle.Packets(copy).Select(static p => (p.Stream, p.Pts, p.Size)).ToArray();
        Assert.That(copied, Is.EqualTo(theirs.Select(static p => (p.Stream, p.Pts, p.Size)).ToArray()), copy);
      }
    } finally {
      temp.Delete(true);
    }
  }
}
