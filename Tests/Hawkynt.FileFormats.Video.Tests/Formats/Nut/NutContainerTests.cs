using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Nut;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Nut;

[TestFixture]
public sealed class NutContainerTests {

  /// <summary>An MPEG-2 clip with reordered pictures and a mono 16-bit PCM track in its own time base.</summary>
  private static (IReadOnlyList<MediaStreamInfo> Streams, List<CodedPacket> Packets, byte[] Audio) _Clip(int frames) {
    var (video, encoded) = StreamingOracle.Clip("MPG2", frames);
    var audio = new byte[48000 * 2 * frames / 25];
    for (var i = 0; i < audio.Length; ++i)
      audio[i] = (byte)(i * 13 + (i >> 8));

    var streams = new List<MediaStreamInfo> {
      video,
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), CodecId = "pcm_s16le", SampleRate = 48000, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 48000) },
    };
    var packets = new List<CodedPacket>(encoded);
    for (var at = 0; at < audio.Length; at += 3840)
      packets.Add(new(1, audio.AsMemory(at, Math.Min(3840, audio.Length - at)), at / 2, at / 2, Duration: Math.Min(3840, audio.Length - at) / 2, IsKeyFrame: true));

    return (streams, packets, audio);
  }

  [Test]
  [Category("Unit")]
  public void WriterOutputReadsBackToTheSamePacketsAndMetadata() {
    var (streams, packets, audio) = _Clip(40);
    var file = VideoIO.Mux<NutWriter>(streams, packets, new() { Title = "round trip", Artist = "someone" });
    var container = NutContainer.FromBytes(file);
    var described = NutContainer.Streams(container);
    var read = NutContainer.ReadPackets(container).ToArray();
    var pictures = read.Where(static p => p.StreamIndex == 0).OrderBy(static p => p.PresentationTimestamp).ToArray();
    var expected = packets.Where(static p => p.StreamIndex == 0).OrderBy(static p => p.PresentationTimestamp).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Nut));
      Assert.That(container.Version, Is.EqualTo(3));
      Assert.That(described.Count, Is.EqualTo(2));
      Assert.That(described[0].Width, Is.EqualTo(64));
      Assert.That(described[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(described[1].SampleRate, Is.EqualTo(48000));
      Assert.That(described[1].CodecId, Is.EqualTo("pcm_s16le"));
      Assert.That(NutContainer.Metadata(container).Title, Is.EqualTo("round trip"));
      Assert.That(NutContainer.Metadata(container).Artist, Is.EqualTo("someone"));
      Assert.That(pictures.Length, Is.EqualTo(expected.Length));
      for (var i = 0; i < pictures.Length; ++i) {
        Assert.That(pictures[i].Data.ToArray(), Is.EqualTo(expected[i].Data.ToArray()), $"picture {i}");
        Assert.That(pictures[i].PresentationTimestamp, Is.EqualTo(expected[i].PresentationTimestamp), $"picture {i}");
        Assert.That(pictures[i].IsKeyFrame, Is.EqualTo(expected[i].IsKeyFrame), $"picture {i}");
      }

      Assert.That(read.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray(), Is.EqualTo(audio));
      var dts = read.Where(static p => p.StreamIndex == 0).Select(static p => p.DecodeTimestamp!.Value).ToArray();
      Assert.That(dts, Is.Ordered, "the reorder cache gives rising decode times");
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAbsurdAndForeignInputIsRefused() {
    var (streams, packets, _) = _Clip(10);
    var file = VideoIO.Mux<NutWriter>(streams, packets);
    var full = NutContainer.ReadPackets(NutContainer.FromBytes(file)).Count();

    // A main header whose forward pointer claims far more than the file holds.
    var absurd = (byte[])file.Clone();
    var at = 25 + 8;
    absurd[at] = 0xFF;
    absurd[at + 1] = 0xFF;
    absurd[at + 2] = 0xFF;
    absurd[at + 3] = 0x7F;

    // Every frame cut short must either be refused or leave fewer packets — never more, never a hang.
    var cut = file[..(file.Length * 2 / 3)];
    int CountCut() {
      try {
        return NutContainer.ReadPackets(NutContainer.FromBytes(cut)).Count();
      } catch (InvalidDataException) {
        return -1;
      }
    }

    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => NutContainer.FromBytes(file[..40]));
      Assert.That(() => NutContainer.FromBytes(absurd), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => NutContainer.FromBytes("RIFF\0\0\0\0AVI LIST"u8.ToArray()), Throws.InstanceOf<NotSupportedException>().Or.InstanceOf<InvalidDataException>());
      Assert.That(VideoFormatRegistry.Detect("ANIM\0\0\0\0AHDR"u8.ToArray()), Is.Not.EqualTo(VideoFormat.Nut), "a SMUSH .nut is not this NUT");
      Assert.That(CountCut(), Is.LessThan(full));
    });
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesWhatNutCannotCarry() {
    var (streams, packets, _) = _Clip(4);
    var sizeless = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MPG2"), TimeBase = new(1, 25) };
    var writer = NutWriter.Create(streams, VideoMetadata.Empty);
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => NutWriter.Create([sizeless], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[0] with { PresentationTimestamp = -1, DecodeTimestamp = -1 }));
    });
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDemuxesTheWriterOutputToTheSamePackets() {
    StreamingOracle.Require("nut");
    var (streams, packets, _) = _Clip(60);
    var file = VideoIO.Mux<NutWriter>(streams, packets);
    var temp = Directory.CreateTempSubdirectory("nut-oracle-");
    try {
      var path = Path.Combine(temp.FullName, "clip.nut");
      File.WriteAllBytes(path, file);
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Pts, p.Size, p.Key)).ToArray();
      var ours = NutContainer.ReadPackets(NutContainer.FromBytes(file)).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame)).ToArray();
      Assert.That(theirs, Is.EqualTo(ours));
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, 64, 48);
      Assert.That(decoded, Is.True, output);
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>
  /// FFmpeg's own muxer writes the clip twice — as version 3, and as version 4 with timestamped
  /// syncpoints — and both files demux here to the packets ffprobe reports, and survive a packet copy.
  /// </summary>
  [TestCase("")]
  [TestCase("-syncpoints timestamped -f_strict experimental")]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FilesFFmpegWritesDemuxLikeFFmpeg(string options) {
    StreamingOracle.Require("nut", "mpegvideo");
    var (_, encoded) = StreamingOracle.Clip("MPG2", 50);
    var temp = Directory.CreateTempSubdirectory("nut-ffmpeg-");
    try {
      File.WriteAllBytes(Path.Combine(temp.FullName, "clip.m2v"), [.. encoded.OrderBy(static p => p.DecodeTimestamp).SelectMany(static p => p.Data.ToArray())]);
      StreamingOracle.FFmpeg(temp.FullName, $"-y -v error -fflags +genpts -f mpegvideo -r 25 -i clip.m2v -c copy {options} -metadata title=oracle clip.nut");
      var path = Path.Combine(temp.FullName, "clip.nut");
      var container = NutContainer.FromBytes(File.ReadAllBytes(path));
      // Decode times are left out: NUT stores none, and ffprobe's are libavformat's own guess.
      var ours = NutContainer.ReadPackets(container).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame)).ToArray();
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Pts, p.Size, p.Key)).ToArray();
      Assert.Multiple(() => {
        Assert.That(container.Version, Is.EqualTo(options.Length == 0 ? 3 : 4));
        Assert.That(NutContainer.Metadata(container).Title, Is.EqualTo("oracle"));
        Assert.That(ours, Is.EqualTo(theirs));
      });

      var copy = VideoIO.Mux<NutWriter>(NutContainer.Streams(container), NutContainer.ReadPackets(container));
      File.WriteAllBytes(Path.Combine(temp.FullName, "copy.nut"), copy);
      var copied = StreamingOracle.Packets(Path.Combine(temp.FullName, "copy.nut")).Select(static p => (p.Stream, p.Pts, p.Size, p.Key)).ToArray();
      Assert.That(copied, Is.EqualTo(theirs));
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>Real NUT files (e.g. FFmpeg's FATE <c>nut/</c> samples; not committed) demux like ffprobe says.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealFilesDemuxLikeFFmpeg() {
    var root = Environment.GetEnvironmentVariable("NUT_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set NUT_SAMPLES to a folder of real .nut files.");

    StreamingOracle.Require("nut");
    var files = Directory.GetFiles(root!, "*.nut").Where(static f => new FileInfo(f).Length < 100_000_000).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var container = NutContainer.FromBytes(File.ReadAllBytes(path));
      var ours = NutContainer.ReadPackets(container).Select(static p => (p.StreamIndex, p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame)).ToArray();
      var theirs = StreamingOracle.Packets(path).Select(static p => (p.Stream, p.Pts, p.Size, p.Key)).ToArray();
      Assert.That(ours, Is.EqualTo(theirs), path);
    }
  }
}
