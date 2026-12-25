using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Ogg;
using FileFormat.Vividas;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vividas;

[TestFixture]
public sealed class VividasContainerTests {

  private static MediaStreamInfo _Video(string codec = "VP62") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
    Width = 64, Height = 48, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  private static MediaStreamInfo _Audio() => new() {
    Index = 1, Kind = MediaStreamKind.Audio, CodecId = "vorbis",
    SampleRate = 44100, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 44100),
  };

  private static byte[] _Bytes(int length, int seed, bool key = false) {
    var data = new byte[length];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 13 + seed * 29);
    data[0] = key ? (byte)(data[0] & 0x7F) : (byte)(data[0] | 0x80);
    return data;
  }

  /// <summary>Twelve pictures, a key picture every six, two or three sound packets after each picture.</summary>
  private static List<CodedPacket> _Clip() {
    var packets = new List<CodedPacket>();
    long samples = 0;
    for (var i = 0; i < 12; ++i) {
      packets.Add(new(0, _Bytes(80 + i * 3, i, i % 6 == 0), i, i, 1, i % 6 == 0));
      for (var k = 0; k < 2 + i % 2; ++k) {
        var duration = k == 0 ? 1024 : 128;
        packets.Add(new(1, _Bytes(40 + k, i * 10 + k), samples, samples, duration, true));
        samples += duration;
      }
    }

    return packets;
  }

  [Test]
  [Category("Unit")]
  public void Cipher_KeyBlockAndKeystreamRoundTrip() {
    var block = new byte[VividasCipher.KeyBlockSize];
    new Random(3).NextBytes(block);
    foreach (var key in new uint[] { 0, 1, 0x9E3779B9, 0xFFFFFFFF, 0x12345678 }) {
      VividasCipher.EncodeKey(block, key);
      Assert.That(VividasCipher.DecodeKey(block), Is.EqualTo(key));
    }

    var plain = Enumerable.Range(0, 37).Select(static i => (byte)i).ToArray();
    var data = (byte[])plain.Clone();
    var end = VividasCipher.Apply(data, 0x12345678, 0);
    Assert.That(end, Is.EqualTo(37));
    Assert.That(data, Is.Not.EqualTo(plain));
    // The keystream continues across calls exactly as it runs in one.
    var split = (byte[])plain.Clone();
    var middle = VividasCipher.Apply(split.AsSpan(0, 10), 0x12345678, 0);
    VividasCipher.Apply(split.AsSpan(10), 0x12345678, middle);
    Assert.That(split, Is.EqualTo(data));
    VividasCipher.Apply(data, 0x12345678, 0);
    Assert.That(data, Is.EqualTo(plain));
  }

  [TestCase(0L)]
  [TestCase(127L)]
  [TestCase(128L)]
  [TestCase(16383L)]
  [TestCase(1L << 40)]
  [Category("Unit")]
  public void Varlen_RoundTrips(long value) {
    using var stream = new MemoryStream();
    VividasCipher.WriteVarlen(stream, value);
    var bytes = stream.ToArray();
    Assert.That(bytes.Length, Is.EqualTo(VividasCipher.VarlenSize(value)));
    var at = 0;
    Assert.That(VividasCipher.TryReadVarlen(bytes, ref at, out var back), Is.True);
    Assert.That(back, Is.EqualTo(value));
    Assert.That(at, Is.EqualTo(bytes.Length));
  }

  [Test]
  [Category("Unit")]
  public void WrittenClip_ReadsBackPacketForPacket() {
    var packets = _Clip();
    var file = VideoIO.Mux<VividasWriter>([_Video(), _Audio()], packets, new VideoMetadata { Title = "clip" });
    var container = VividasContainer.FromBytes(file);

    Assert.That(container.Name, Is.EqualTo("clip"));
    Assert.That(container.Key, Is.EqualTo(VividasWriter.DefaultKey));
    Assert.That(container.Width, Is.EqualTo(64));
    Assert.That(container.Height, Is.EqualTo(48));
    Assert.That(container.Channels, Is.EqualTo(2));
    Assert.That(container.SampleRate, Is.EqualTo(44100));
    Assert.That(container.Blocks.Count, Is.EqualTo(2), "one sample block per key picture");

    var streams = VividasContainer.Streams(container);
    Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("VP62")));
    Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(12));
    Assert.That(streams[1].CodecId, Is.EqualTo("vorbis"));

    var back = VividasContainer.ReadPackets(container).ToList();
    foreach (var index in new[] { 0, 1 }) {
      var expected = packets.Where(p => p.StreamIndex == index).ToList();
      var actual = back.Where(p => p.StreamIndex == index).ToList();
      Assert.That(actual.Select(static p => p.Data.ToArray()), Is.EqualTo(expected.Select(static p => p.Data.ToArray())), $"stream {index} data");
      Assert.That(actual.Select(static p => p.PresentationTimestamp), Is.EqualTo(expected.Select(static p => p.PresentationTimestamp)), $"stream {index} timestamps");
      Assert.That(actual.Select(static p => p.IsKeyFrame), Is.EqualTo(expected.Select(static p => p.IsKeyFrame)), $"stream {index} key flags");
    }

    Assert.That(back.Where(static p => p.StreamIndex == 1).Select(static p => p.Duration),
      Is.EqualTo(packets.Where(static p => p.StreamIndex == 1).Select(static p => p.Duration)));

    // What the reader hands out, written again, is the same file.
    Assert.That(VideoIO.Mux<VividasWriter>(streams, back, VividasContainer.Metadata(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void SeekingByPicture_StartsAtTheBlockHoldingIt() {
    var container = VividasContainer.FromBytes(VideoIO.Mux<VividasWriter>([_Video(), _Audio()], _Clip(), VideoMetadata.Empty));
    var first = VividasContainer.ReadPacketsFrom(container, 8).First(static p => p.StreamIndex == 0);
    Assert.That(first.PresentationTimestamp, Is.EqualTo(6));
    Assert.That(first.IsKeyFrame, Is.True);
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsVividasOnlyBySignature() {
    var file = VideoIO.Mux<VividasWriter>([_Video()], _Clip().Where(static p => p.StreamIndex == 0), VideoMetadata.Empty);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vividas));
    Assert.That(VividasContainer.MatchesSignature("vividas02xxxxxx"u8), Is.Not.True);
    Assert.That(VividasContainer.MatchesSignature(new byte[16]), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesTopDownVp6AndUntimedPictures() {
    Assert.Throws<NotSupportedException>(() => VividasWriter.Create([_Video("VP6F")], VideoMetadata.Empty));
    var writer = VividasWriter.Create([_Video()], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, _Bytes(10, 0, true), 3, 3, 1, true)));
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndDamagedInput_IsRefusedWithoutRunaway() {
    Assert.Throws<NotSupportedException>(() => VividasContainer.FromBytes(new byte[100]));
    MalformedInputProbe.Run(VideoIO.Mux<VividasWriter>([_Video(), _Audio()], _Clip(), VideoMetadata.Empty), static bytes => {
      var container = VividasContainer.FromBytes(bytes);
      _ = VividasContainer.Streams(container);
      _ = VividasContainer.Metadata(container);
      foreach (var _ in VividasContainer.ReadPackets(container)) { }
    });
  }

  /// <summary>
  /// FFmpeg has no Vividas muxer, so the oracle is its demuxer: a VP62 clip with Vorbis sound written
  /// here must demux there to the packets this demuxer returns, and its pictures must decode.
  /// </summary>
  internal static void VerifyWriterWithFFmpeg() {
    StreamingOracle.Require("vividas", "ogg");
    var directory = Directory.CreateTempSubdirectory("vividas-oracle");
    try {
      // Vorbis from FFmpeg's libvorbis, carried here in Ogg and read by this package's Ogg demuxer.
      StreamingOracle.FFmpeg(directory.FullName, "-f lavfi -i sine=frequency=440:sample_rate=44100:duration=0.48 -ac 2 -c:a libvorbis sound.ogg");
      var ogg = OggContainer.FromFile(new(Path.Combine(directory.FullName, "sound.ogg")));
      var sound = OggContainer.Streams(ogg).Single(static s => s.Kind == MediaStreamKind.Audio);

      var encoder = Vp6VideoEncoder.Create(_Video());
      var pictures = new List<CodedPacket>();
      for (var i = 0; i < 12; ++i)
        if (encoder.TryEncode(StreamingOracle.Pattern(64, 48, i), i, out var picture))
          pictures.Add(picture);
      pictures.AddRange(((IVideoPacketEncoder)encoder).Flush());

      // Each picture followed by the sound that starts before the next one.
      var sounds = OggContainer.ReadPackets(ogg).Where(p => p.StreamIndex == sound.Index).Select(static p => p with { StreamIndex = 1 }).ToList();
      var packets = new List<CodedPacket>();
      var s = 0;
      foreach (var picture in pictures) {
        packets.Add(picture);
        var until = (picture.PresentationTimestamp!.Value + 1) * 44100 / 25;
        while (s < sounds.Count && (sounds[s].PresentationTimestamp ?? 0) * sound.TimeBase.Numerator * 44100 / sound.TimeBase.Denominator < until)
          packets.Add(sounds[s++]);
      }

      packets.AddRange(sounds.Skip(s));
      var path = Path.Combine(directory.FullName, "clip.viv");
      File.WriteAllBytes(path, VideoIO.Mux<VividasWriter>([encoder.DescribeStream(), _Reindexed(sound, 1)], packets, VideoMetadata.Empty));

      var ours = VividasContainer.ReadPackets(VividasContainer.FromFile(new(path))).ToList();
      var theirs = StreamingOracle.Packets(path);
      Assert.That(theirs.Where(static p => p.Stream == 0).Select(static p => (p.Pts, p.Size, p.Key)),
        Is.EqualTo(ours.Where(static p => p.StreamIndex == 0).Select(static p => (p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame))));
      Assert.That(theirs.Where(static p => p.Stream == 1).Select(static p => p.Size),
        Is.EqualTo(ours.Where(static p => p.StreamIndex == 1).Select(static p => p.Data.Length)));
      Assert.That(ours.Count(static p => p.StreamIndex == 1), Is.EqualTo(sounds.Count));

      // FFmpeg's Vividas demuxer ends every file, real ones included, with an error after the last
      // sample block: AVERROR_INVALIDDATA from 9.0 on ("Error during demuxing: Invalid data found"),
      // AVERROR(EIO) before ("Error during demuxing: Input/output error"). Every picture must still
      // have been decoded, and nothing else may be reported.
      var (_, diagnostics) = StreamingOracle.TryFFmpeg(directory.FullName, "-i clip.viv -map 0:v -f framecrc frames.txt");
      var unexpected = diagnostics.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(static line => !line.Contains("Error during demuxing: Invalid data found", StringComparison.Ordinal)
          && !line.Contains("Error during demuxing: Input/output error", StringComparison.Ordinal)).ToList();
      Assert.That(unexpected, Is.Empty, diagnostics);
      var frames = File.ReadAllLines(Path.Combine(directory.FullName, "frames.txt")).Count(static line => line.StartsWith("0,", StringComparison.Ordinal));
      Assert.That(frames, Is.EqualTo(12), diagnostics);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static MediaStreamInfo _Reindexed(MediaStreamInfo s, int index) => new() {
    Index = index, Kind = s.Kind, Codec = s.Codec, Handler = s.Handler, CodecId = s.CodecId, TimeBase = s.TimeBase,
    SampleRate = s.SampleRate > 0 ? s.SampleRate : 44100, Channels = s.Channels > 0 ? s.Channels : 2, BitsPerSample = s.BitsPerSample, CodecPrivateData = s.CodecPrivateData,
  };

  [Test]
  [Category("ExternalTool")]
  public void WrittenVp62Clip_DemuxesInFFmpegToTheSamePackets() => VerifyWriterWithFFmpeg();

  /// <summary>
  /// Real Vividas files are not redistributable. Point <c>VIVIDAS_SAMPLES</c> at a folder of them to
  /// compare every video packet against FFmpeg's demuxer, and every audio packet's size.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void RealSamples_DemuxLikeFFmpeg() {
    var folder = Environment.GetEnvironmentVariable("VIVIDAS_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set VIVIDAS_SAMPLES to a folder of real .viv files.");
    StreamingOracle.Require("vividas");

    var compared = 0;
    foreach (var path in Directory.EnumerateFiles(folder, "*.viv").Order(StringComparer.Ordinal)) {
      var ours = VividasContainer.ReadPackets(VividasContainer.FromFile(new(path))).ToList();
      var (exit, _) = StreamingOracle.TryFFmpeg(Path.GetDirectoryName(path)!, $"-v error -i \"{path}\" -f null -");
      if (exit != 0)
        continue; // FFmpeg itself cannot open this one.

      var theirs = StreamingOracle.Packets(path);
      Assert.That(ours.Where(static p => p.StreamIndex == 0).Select(static p => (p.PresentationTimestamp, p.Data.Length, p.IsKeyFrame)),
        Is.EqualTo(theirs.Where(static p => p.Stream == 0).Select(static p => (p.Pts, p.Size, p.Key))), Path.GetFileName(path));
      Assert.That(ours.Where(static p => p.StreamIndex == 1).Select(static p => p.Data.Length),
        Is.EqualTo(theirs.Where(static p => p.Stream == 1).Select(static p => p.Size)), Path.GetFileName(path));
      ++compared;
    }

    Assert.That(compared, Is.Positive, "no sample FFmpeg can open was found");
  }
}
