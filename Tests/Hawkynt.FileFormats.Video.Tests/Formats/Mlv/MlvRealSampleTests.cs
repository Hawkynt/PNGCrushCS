using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Mlv;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mlv;

/// <summary>Opt-in camera corpus, including primary files of split recordings.</summary>
[TestFixture]
public sealed class MlvRealSampleTests {
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void FateRecordingMatchesIndependentPacketReference() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to the FATE MLV fixture directory.");
    var path = Path.Combine(directory!, "M19-0333-cut.MLV");
    if (!File.Exists(path))
      Assert.Inconclusive("The FATE M19-0333-cut.MLV recording is not present.");
    FFmpegOracle.RequireAvailable();

    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is required alongside ffmpeg.");
    var start = new ProcessStartInfo(probe) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path })
      start.ArgumentList.Add(arg);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffprobe.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    using var document = JsonDocument.Parse(stdout.GetAwaiter().GetResult());
    var clip = MlvContainer.FromFile(new(path));
    var streams = MlvContainer.Streams(clip);
    var oracleStreams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
    Assert.That(streams.Count, Is.EqualTo(oracleStreams.Length));
    foreach (var oracle in oracleStreams) {
      var stream = streams[oracle.GetProperty("index").GetInt32()];
      if (stream.Kind == MediaStreamKind.Video) {
        Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("MLVR")));
        Assert.That(stream.Width, Is.EqualTo(oracle.GetProperty("width").GetInt32()));
        Assert.That(stream.Height, Is.EqualTo(oracle.GetProperty("height").GetInt32()));
        var terms = oracle.GetProperty("time_base").GetString()!.Split('/');
        var numerator = long.Parse(terms[0], CultureInfo.InvariantCulture);
        var denominator = long.Parse(terms[1], CultureInfo.InvariantCulture);
        Assert.That((Int128)stream.TimeBase.Numerator * denominator, Is.EqualTo((Int128)numerator * stream.TimeBase.Denominator));
      } else {
        Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio));
        Assert.That(stream.SampleRate, Is.EqualTo(int.Parse(oracle.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture)));
        Assert.That(stream.Channels, Is.EqualTo(oracle.GetProperty("channels").GetInt32()));
      }
    }

    var packets = MlvContainer.ReadPackets(clip).ToDictionary(p => (p.StreamIndex,
      Number: (long)BinaryPrimitives.ReadUInt32LittleEndian(p.ContainerPrivateData.Span[16..])));
    uint low = 1, high = 0;
    foreach (var oracle in document.RootElement.GetProperty("packets").EnumerateArray()) {
      var streamIndex = oracle.GetProperty("stream_index").GetInt32();
      var pts = oracle.GetProperty("pts").GetInt64();
      Assert.That(packets.Remove((streamIndex, pts), out var packet), Is.True, $"Missing stream {streamIndex} block {pts}.");
      Assert.That(packet.Data.Length, Is.EqualTo(int.Parse(oracle.GetProperty("size").GetString()!, CultureInfo.InvariantCulture)));
      var hash = "SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span));
      Assert.That(hash, Is.EqualTo(oracle.GetProperty("data_hash").GetString()).IgnoreCase);
      if (streams[streamIndex].Kind == MediaStreamKind.Video) {
        Assert.That(packet.PresentationTimestamp, Is.EqualTo(pts));
        Assert.That(packet.DecodeTimestamp, Is.EqualTo(oracle.GetProperty("dts").GetInt64()));
      }
      Assert.That(packet.IsKeyFrame, Is.EqualTo(oracle.GetProperty("flags").GetString()!.Contains('K')));
      foreach (var value in packet.Data.Span) {
        low = (low + value) % 65521;
        high = (high + low) % 65521;
      }
    }
    Assert.That(packets, Is.Empty, "Extra packets not reported by ffprobe.");
    Assert.That((high << 16) | low, Is.EqualTo(0x937f8af3u), "Published FFmpeg FATE stream-copy CRC.");

    // Real camera remux: compare the full original packet framing and calibration, not just pixels.
    var original = MlvContainer.ReadPackets(clip).ToArray();
    var metadata = MlvContainer.Metadata(clip);
    var remux = MlvContainer.FromBytes(VideoIO.Mux<MlvWriter>(streams, original, metadata));
    var copied = MlvContainer.ReadPackets(remux).ToArray();
    Assert.Multiple(() => {
      Assert.That(copied.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Duration, p.IsKeyFrame)),
        Is.EqualTo(original.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.DecodeTimestamp, p.Duration, p.IsKeyFrame))));
      Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(original.Select(p => p.Data.ToArray())));
      Assert.That(copied.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(original.Select(p => p.ContainerPrivateData.ToArray())));
      Assert.That(remux.MetadataBlocks.Select(b => b.Data.ToArray()),
        Is.EqualTo(clip.MetadataBlocks.Where(b => b.Type is not ("NULL" or "XREF")).Select(b => b.Data.ToArray())));
    });
  }

  [TestCase(10)]
  [TestCase(12)]
  [TestCase(14)]
  [Category("ExternalTool")]
  public void ReferenceLibLJ92FramesDecodeExactly(int depth) {
    var oracle = Environment.GetEnvironmentVariable("MLV_LJ92_ORACLE");
    if (string.IsNullOrWhiteSpace(oracle) || !File.Exists(oracle))
      Assert.Inconclusive("Set MLV_LJ92_ORACLE to the compiled liblj92 reference harness.");

    var folder = Directory.CreateTempSubdirectory("mlv-lj92-");
    try {
      var path = Path.Combine(folder.FullName, "frame.lj92");
      var start = new ProcessStartInfo(oracle!) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      };
      start.ArgumentList.Add(path);
      start.ArgumentList.Add(depth.ToString(CultureInfo.InvariantCulture));
      using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start liblj92.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("liblj92 timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());

      const int width = 32, height = 16;
      var stream = new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LJ92"),
        Width = width, Height = height, BitsPerPixel = depth, TimeBase = new(1, 25), FrameRate = new(25, 1),
      };
      var jpeg = File.ReadAllBytes(path);
      var mlv = VideoIO.Mux<MlvWriter>([stream], [new(0, jpeg, 0, 0, 1, true)]);
      Assert.That(VideoFormatRegistry.ReadPackets(mlv).Single().Data.ToArray(), Is.EqualTo(jpeg));
      var frame = VideoFormatRegistry.DecodeFrames(mlv).Single().Image;
      var mask = (1u << depth) - 1;
      Assert.Multiple(() => {
        Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
        Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, depth)));
        Assert.That((frame.Width, frame.Height), Is.EqualTo((width, height)));
        Assert.That(Enumerable.Range(0, width * height).Select(i =>
          BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2))),
          Is.EqualTo(Enumerable.Range(0, width * height).Select(i => (ushort)((i % 7) switch {
            0 => 0u,
            1 => mask,
            _ => ((uint)i * 1103515245u + 12345u) >> 12 & mask,
          }))));
      });
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void CameraPackedFramesMatchIndependentBayerDecode() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to a directory of real MLV recordings (including their numbered siblings).");
    FFmpegOracle.RequireAvailable();

    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".mlv", StringComparison.OrdinalIgnoreCase))) {
      var file = new FileInfo(path);
      var streams = VideoFormatRegistry.ReadStreams(file);
      var stream = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Video && s.Codec == CodecTag.FromCharacters("MLVR"));
      if (stream == null)
        continue;

      var frames = VideoFormatRegistry.DecodeFrames(file, stream.Index).Take(16).Select(f => f.Image).ToArray();
      Assert.That(frames, Is.Not.Empty, path);
      var format = frames[0].CfaInfo!.Value.Pattern switch {
        RawCfaPattern.Rggb => "bayer_rggb16le",
        RawCfaPattern.Bggr => "bayer_bggr16le",
        RawCfaPattern.Grbg => "bayer_grbg16le",
        RawCfaPattern.Gbrg => "bayer_gbrg16le",
        _ => throw new InvalidDataException("Unknown CFA pattern."),
      };
      var (decoded, detail, bytes) = FFmpegOracle.TryDecodeUnscaled(path, format, frames.Length);
      Assert.That(decoded, Is.True, $"{path}: {detail}");
      var offset = 0;
      foreach (var frame in frames) {
        Assert.That(offset + frame.PixelData.Length, Is.LessThanOrEqualTo(bytes.Length), path);
        var depth = frame.CfaInfo!.Value.BitDepth;
        for (var i = 0; i < frame.PixelData.Length; i += 2) {
          var ours = BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i));
          var expected = depth == 16 ? ours : (ushort)((ours << (16 - depth)) | (ours >> (2 * depth - 16)));
          var theirs = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + i));
          if (theirs != expected)
            Assert.Fail($"{path}: frame sample {i / 2}: expected {expected}, FFmpeg {theirs}.");
        }
        offset += frame.PixelData.Length;
        ++compared;
      }
      Assert.That(offset, Is.EqualTo(bytes.Length), path);
    }
    Assert.That(compared, Is.GreaterThan(0), "No packed MLV camera frames in the supplied directory.");
  }

  // Lossless-JPEG (LJ92) camera recordings, such as ElgersburgBHF.MLV (Canon 5D Mark III, FFmpeg trac #10674).
  // FFmpeg is no oracle here: it hands LJ92 to its DNG path, which processes the samples, and it reports two
  // of the clip's five frames. The reference is Magic Lantern's own MIT liblj92, run through the small
  // harness in Tools/parity/mlv-lj92-decode (MLV_LJ92_DECODER). Its digests for the known clip are kept here
  // so the comparison also holds where the harness is not built.
  private static readonly Dictionary<string, string[]> _Lj92Digests = new(StringComparer.OrdinalIgnoreCase) {
    ["ElgersburgBHF.MLV"] = [
      "446cadbffce3ca3852383c0d0eff8cb460ba58206d6297f3026a11dd1233a17f",
      "79d2d892ba2a2421f326afe2a0c6fcb83e42240849fef5d54e74d0dfb6e32448",
      "387e530ce6e201618378343bec0b34095a33b9b2e74d780e004e9c6e9883093f",
      "edc0c3f0076884442eadf947e97b7cc1f2391acba769ef97da5a58b02a816635",
      "64cd9f20503d37265eae562e5a598d934be8840f6fce491b5b97c2303a58924f",
    ],
  };

  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void CameraLj92FramesMatchLibLj92() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to a directory of real MLV recordings (including their numbered siblings).");
    var harness = Environment.GetEnvironmentVariable("MLV_LJ92_DECODER");

    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".mlv", StringComparison.OrdinalIgnoreCase))) {
      var file = new FileInfo(path);
      var stream = VideoFormatRegistry.ReadStreams(file)
        .SingleOrDefault(s => s.Kind == MediaStreamKind.Video && s.Codec == CodecTag.FromCharacters("LJ92"));
      if (stream == null)
        continue;
      var frames = VideoFormatRegistry.DecodeFrames(file, stream.Index).Select(f => f.Image).ToArray();
      Assert.That(frames, Is.Not.Empty, path);

      if (!string.IsNullOrWhiteSpace(harness) && File.Exists(harness)) {
        var output = Directory.CreateTempSubdirectory("mlv-lj92-decode-");
        try {
          var start = new ProcessStartInfo(harness!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
          start.ArgumentList.Add(path);
          start.ArgumentList.Add(output.FullName);
          using var process = Process.Start(start)!;
          var stdout = process.StandardOutput.ReadToEndAsync();
          var stderr = process.StandardError.ReadToEndAsync();
          Assert.That(process.WaitForExit(120_000), Is.True, "liblj92 timed out.");
          Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
          for (var i = 0; i < frames.Length; ++i)
            Assert.That(frames[i].PixelData.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(output.FullName, $"frame-{i}.raw"))), Is.True,
              $"{path}: frame {i} differs from liblj92.");
          Assert.That(File.Exists(Path.Combine(output.FullName, $"frame-{frames.Length}.raw")), Is.False, $"{path}: liblj92 decoded more frames.");
        } finally {
          output.Delete(true);
        }
      } else if (_Lj92Digests.TryGetValue(Path.GetFileName(path), out var digests)) {
        Assert.That(frames.Select(f => Convert.ToHexStringLower(SHA256.HashData(f.PixelData))), Is.EqualTo(digests), path);
      } else
        continue;
      compared += frames.Length;
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {frames.Length} LJ92 frames {stream.Width}x{stream.Height} match liblj92.");
    }
    if (compared == 0)
      Assert.Inconclusive("No LJ92 MLV recording with a liblj92 harness or captured digests in the supplied directory.");
  }

  // Every tag FFmpeg's demuxer reports for a camera recording is exposed here under the same name
  // and value. FFmpeg keeps the last of repeated blocks (EXPO, LENS, VERS); the metadata here keeps
  // each one, so the comparison is containment.
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void CameraMetadataMatchesFFmpegTags() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to a directory of real MLV recordings.");
    FFmpegOracle.RequireAvailable();
    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".mlv", StringComparison.OrdinalIgnoreCase))) {
      using var document = _Probe(path, "-show_format");
      if (!document.RootElement.GetProperty("format").TryGetProperty("tags", out var tags))
        continue;
      var entries = MlvContainer.Metadata(MlvContainer.FromFile(new(path))).TextEntries.Select(e => (e.Keyword, e.Text)).ToHashSet();
      foreach (var tag in tags.EnumerateObject())
        Assert.That(entries, Does.Contain((tag.Name, tag.Value.GetString()!)), $"{Path.GetFileName(path)}: {tag.Name}");
      ++compared;
    }
    Assert.That(compared, Is.GreaterThan(0), "No MLV recording with tags in the supplied directory.");
  }

  // No split camera recording is public. Each real recording is split here the way Magic Lantern
  // splits at the FAT32 limit (an MLVI header per file, format blocks in the first, numbered .M00…
  // siblings), at a part size that forces several files; FFmpeg, which opens the siblings itself,
  // must then report exactly the packets it reports for the unsplit original.
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void CameraRecordingSplitIntoPartsMatchesFFmpegOnTheOriginal() {
    var directory = Environment.GetEnvironmentVariable("MLV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MLV_SAMPLES to a directory of real MLV recordings.");
    FFmpegOracle.RequireAvailable();
    var compared = 0;
    foreach (var path in Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".mlv", StringComparison.OrdinalIgnoreCase))) {
      var clip = MlvContainer.FromFile(new(path));
      var packets = MlvContainer.ReadPackets(clip).ToArray();
      if (packets.Count(p => p.StreamIndex == 0) < 3)
        continue;
      var writer = MlvWriter.Create(MlvContainer.Streams(clip), MlvContainer.Metadata(clip));
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var limit = Math.Max(new FileInfo(path).Length / 3, packets.Max(p => p.Data.Length + p.ContainerPrivateData.Length) + 65_536);
      var parts = writer.FinishSpanned(limit);
      Assert.That(parts.Count, Is.GreaterThanOrEqualTo(2), path);
      var folder = Directory.CreateTempSubdirectory("mlv-real-span-");
      try {
        var primary = Path.Combine(folder.FullName, Path.GetFileName(path));
        for (var i = 0; i < parts.Count; ++i)
          File.WriteAllBytes(MlvWriter.PartPath(primary, i), parts[i]);
        var reread = MlvContainer.ReadPackets(MlvContainer.FromFile(new(MlvWriter.PartPath(primary, parts.Count - 1)))).ToArray();
        Assert.That(reread.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Data.Length)),
          Is.EqualTo(packets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Data.Length))));
        Assert.That(Enumerable.Range(0, packets.Length).All(i => reread[i].Data.Span.SequenceEqual(packets[i].Data.Span)), Is.True);

        // FFmpeg walks frame numbers from zero and finds each through its index, so it reads a recording
        // cut out of a longer one (ElgersburgBHF starts at frame 99) only in part; such a clip is checked
        // by the reader above alone. Its audio packets also run eight bytes past each AUDF block, bytes
        // that differ once the blocks move, so the comparison is of video packets.
        using var original = _Probe(path, "-show_packets", "-show_data_hash", "sha256");
        var expected = _PacketSummary(original).Where(p => p.Stream == 0).ToArray();
        if (expected.Length != packets.Count(p => p.StreamIndex == 0)) {
          TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {parts.Count} parts read back; FFmpeg reads {expected.Length} of its frames, not compared.");
          continue;
        }
        using var split = _Probe(primary, "-show_packets", "-show_data_hash", "sha256");
        Assert.That(_PacketSummary(split).Where(p => p.Stream == 0), Is.EqualTo(expected), Path.GetFileName(path));
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {parts.Count} parts, {expected.Length} video packets equal in FFmpeg.");
        ++compared;
      } finally {
        folder.Delete(true);
      }
    }
    Assert.That(compared, Is.GreaterThan(0), "No MLV recording with three or more frames in the supplied directory.");
  }

  private static (int Stream, long Pts, string Size, string Hash)[] _PacketSummary(JsonDocument document)
    => document.RootElement.GetProperty("packets").EnumerateArray()
      .Select(p => (p.GetProperty("stream_index").GetInt32(), p.GetProperty("pts").GetInt64(),
        p.GetProperty("size").GetString()!, p.GetProperty("data_hash").GetString()!)).ToArray();

  private static JsonDocument _Probe(string path, params string[] arguments) {
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is required alongside ffmpeg.");
    var start = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var arg in new[] { "-v", "error" }.Concat(arguments).Concat(["-of", "json", path]))
      start.ArgumentList.Add(arg);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffprobe.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(300_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return JsonDocument.Parse(stdout.GetAwaiter().GetResult());
  }
}
