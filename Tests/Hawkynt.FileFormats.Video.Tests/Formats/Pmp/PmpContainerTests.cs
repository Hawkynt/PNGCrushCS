using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Pmp;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Pmp;

[TestFixture]
public sealed class PmpContainerTests {

  private static byte[] _Fixture(uint videoCodec = 1, uint audioCodec = 0) {
    // Two indexed groups, two audio tracks, one audio frame per track.
    var file = new byte[56 + 8 + 24 + 24];
    "pmpm"u8.CopyTo(file);
    uint[] words = [1, videoCodec, 2, 64, 48, 1, 25, audioCodec, 2, 1, 1152, 44100, 1, 49, 48];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4 + 4 * i), words[i]);
    for (var i = 0; i < 2; ++i) {
      var at = 64 + 24 * i;
      file[at] = 1;
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 1), 123);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 9), 2);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 13), 1);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 17), 0);
      file[at + 21] = (byte)(10 + i);
      file[at + 22] = 20;
      file[at + 23] = 30;
    }
    return file;
  }

  [TestCase(0u, 0u, "mp4v", ".mp3")]
  [TestCase(1u, 1u, "H264", "mp4a")]
  [Category("Unit")]
  public void IndexedGroupsPreservePacketsAndMetadata(uint video, uint audio, string videoTag, string audioTag) {
    var file = _Fixture(video, audio);
    var container = PmpContainer.FromBytes(file);
    var streams = PmpContainer.Streams(container);
    var packets = PmpContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Pmp));
      Assert.That(streams.Count, Is.EqualTo(3));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(videoTag)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters(audioTag)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(44100));
      Assert.That(streams[2].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 1, 1152, 1152 }));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[3].IsKeyFrame, Is.False);
      Assert.That(PmpContainer.ReadVideoFrame(container, 1).Data.ToArray(), Is.EqualTo(new byte[] { 11, 20 }));
      Assert.That(VideoIO.Mux<PmpWriter>(streams, packets, PmpContainer.Metadata(container)), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedGroupYieldsEarlierPacketsThenFails() {
    var file = _Fixture();
    using var packets = PmpContainer.ReadPackets(PmpContainer.FromBytes(file[..^1])).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void NewMuxGroupsArbitraryTrackInterleaveByExactSampleClock() {
    MediaStreamInfo[] streams = [
      new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
        Width = 64, Height = 48, TimeBase = new(1, 25), FrameRate = new(25, 1) },
      new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(".mp3"),
        SampleRate = 44100, Channels = 2, TimeBase = new(1, 44100) },
      new() { Index = 2, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(".mp3"),
        SampleRate = 44100, Channels = 2, TimeBase = new(1, 44100) },
    ];
    CodedPacket[] input = [
      new(2, new byte[] { 20 }, 0, 0, 1152),
      new(0, new byte[] { 10 }, 0, 0, 1, true),
      new(1, new byte[] { 30 }, 0, 0, 1152),
      new(0, new byte[] { 11 }, 1, 1, 1),
      new(2, new byte[] { 21 }, 1152, 1152, 1152),
      new(2, new byte[] { 22 }, 2304, 2304, 1152),
      new(1, new byte[] { 31 }, 1152, 1152, 1152),
      new(1, new byte[] { 32 }, 2304, 2304, 1152),
      new(2, new byte[] { 23 }, 3456, 3456, 1152),
      new(1, new byte[] { 33 }, 3456, 3456, 1152),
    ];
    var file = VideoIO.Mux<PmpWriter>(streams, input);
    var container = PmpContainer.FromBytes(file);
    var packets = PmpContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 1, 2, 2, 0, 1, 1, 2, 2 }));
      Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 10, 30, 31, 20, 21, 11, 32, 33, 22, 23 }));
      Assert.That(packets.Where(p => p.StreamIndex == 1).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 1152, 2304, 3456 }));
      Assert.That(VideoIO.Mux<PmpWriter>(PmpContainer.Streams(container), packets), Is.EqualTo(file));
    });
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<PmpWriter>(streams, input[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresBothMagicAndVersion() {
    var file = _Fixture();
    Assert.That(PmpContainer.MatchesSignature(file), Is.True);
    file[0] ^= 1;
    Assert.That(PmpContainer.MatchesSignature(file), Is.False);
    file[0] ^= 1;
    file[4] = 2;
    Assert.That(PmpContainer.MatchesSignature(file), Is.False);
    var sony = new byte[127];
    sony[11] = 124;
    new byte[] { 255, 216, 255 }.CopyTo(sony, 124);
    Assert.That(PmpContainer.MatchesSignature(sony), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    var file = _Fixture();
    var random = new Random(1481);
    for (var trial = 0; trial < 600; ++trial) {
      var corrupt = (byte[])file.Clone();
      switch (trial % 4) {
        case 0:
          corrupt = corrupt[..random.Next(corrupt.Length)];
          break;
        case 1:
          for (var flips = random.Next(1, 6); flips > 0; --flips)
            corrupt[random.Next(8, corrupt.Length)] ^= (byte)(1 << random.Next(8));
          break;
        case 2:
          // Huge declared frame count, audio track count, or group length.
          var field = new[] { 12, 36, 56, 60 }[random.Next(4)];
          BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(field), (uint)random.Next() | 0x4000_0000u);
          break;
        default:
          // Huge per-packet lengths inside a group.
          BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(64 + 24 * random.Next(2) + 9 + 4 * random.Next(3)), (uint)random.Next() | 0x8000_0000u);
          break;
      }
      try {
        var container = PmpContainer.FromBytes(corrupt);
        foreach (var packet in PmpContainer.ReadPackets(container))
          Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(corrupt.Length));
      } catch (InvalidDataException) {
        // A clean refusal.
      } catch (NotSupportedException) {
        // An unknown codec number or version is refused by name.
      }
    }
  }

  /// <summary>
  /// The public PMP files (samples.ffmpeg.org <c>playstation/psp/</c>): every packet of every stream must be
  /// byte-identical to FFmpeg's demuxer's, and the writer's remux must demux identically again.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void PublicSamplesDemuxLikeFFmpegAndRemuxUnchanged() {
    var directory = Environment.GetEnvironmentVariable("PMP_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set PMP_SAMPLES to a directory holding real .pmp files.");
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe is not installed alongside ffmpeg.");

    var files = Directory.GetFiles(directory!, "*.pmp").OrderBy(static f => f, StringComparer.Ordinal).ToArray();
    Assert.That(files, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("pmp-");
    try {
      foreach (var path in files) {
        var bytes = File.ReadAllBytes(path);
        var container = PmpContainer.FromBytes(bytes);
        var streams = PmpContainer.Streams(container);
        var packets = PmpContainer.ReadPackets(container).ToArray();
        var remuxed = Path.Combine(scratch.FullName, Path.GetFileName(path));
        File.WriteAllBytes(remuxed, VideoIO.Mux<PmpWriter>(streams, packets, PmpContainer.Metadata(container)));
        var again = PmpContainer.ReadPackets(PmpContainer.FromBytes(File.ReadAllBytes(remuxed))).ToArray();
        Assert.That(again.Select(static p => (p.StreamIndex, Convert.ToHexString(p.Data.Span))),
          Is.EqualTo(packets.Select(static p => (p.StreamIndex, Convert.ToHexString(p.Data.Span)))), Path.GetFileName(path));

        foreach (var file in new[] { path, remuxed })
          for (var stream = 0; stream < streams.Count; ++stream) {
            var expected = _FFprobePacketHashes(ffprobe, file, stream);
            var actual = packets.Where(p => p.StreamIndex == stream)
              .Select(static p => $"{p.Data.Length},{Convert.ToHexString(MD5.HashData(p.Data.Span)).ToLowerInvariant()}")
              .ToArray();
            Assert.That(actual, Is.EqualTo(expected), $"{file} stream {stream}");
          }
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static string[] _FFprobePacketHashes(string ffprobe, string path, int stream) {
    var start = new ProcessStartInfo(ffprobe) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-v", "error", "-select_streams", stream.ToString(System.Globalization.CultureInfo.InvariantCulture),
      "-show_entries", "packet=size,data_hash", "-show_data_hash", "md5", "-of", "csv=p=0", path })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("ffprobe could not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    _ = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    return output.GetAwaiter().GetResult()
      .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(static line => line.Replace("MD5:", "", StringComparison.Ordinal))
      .ToArray();
  }
}
