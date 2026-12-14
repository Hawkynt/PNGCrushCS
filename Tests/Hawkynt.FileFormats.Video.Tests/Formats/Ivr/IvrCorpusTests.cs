using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ivr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ivr;

/// <summary>Independent decoded-stream comparison of the public recordings and their packet copies.</summary>
[TestFixture]
[Category("ExternalTool")]
[Category("Slow")]
public sealed class IvrCorpusTests {

  [TestCase("GallatinForest.com2.ivr")]
  [TestCase("Opener_rm_hi.ivr")]
  [TestCase("SherwinWilliamsCommercial.ivr")]
  public void PacketCopyPreservesDecodedVideoAndAudio(string name) {
    var samples = Environment.GetEnvironmentVariable("IVR_SAMPLES");
    if (string.IsNullOrWhiteSpace(samples))
      Assert.Inconclusive("Set IVR_SAMPLES to the corpus from https://samples.mplayerhq.hu/real/ivr/.");
    FFmpegOracle.RequireAvailable();

    var path = Path.Combine(samples!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var file = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ivr));
    var container = IvrContainer.FromBytes(file);
    var streams = IvrContainer.Streams(container);
    var writer = IvrWriter.Create(container);
    foreach (var packet in IvrContainer.ReadPackets(container))
      writer.WritePacket(packet);

    var copy = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".ivr");
    try {
      var written = writer.Finish();
      File.WriteAllBytes(copy, written);
      var reread = IvrContainer.FromBytes(written);
      foreach (var stream in streams) {
        var before = IvrContainer.ReadPackets(container, stream.Index).Select(static p => Convert.ToHexString(p.Data.Span)).ToArray();
        var after = IvrContainer.ReadPackets(reread, stream.Index).Select(static p => Convert.ToHexString(p.Data.Span)).ToArray();
        Assert.That(after, Is.EqualTo(before), $"stream {stream.Index} packets after remux");
      }
      foreach (var stream in streams.Where(s => s.Kind is MediaStreamKind.Video or MediaStreamKind.Audio)) {
        var originalHashes = _FrameHashes(path, stream);
        var copiedHashes = _FrameHashes(copy, stream);
        Assert.That(originalHashes, Is.Not.Empty, $"stream {stream.Index}");
        // FFmpeg's IVR demuxer drops the second and later pictures of a multi-picture element
        // (Opener_rm_hi.ivr has 4705 of them). Its RealMedia demuxer does not: fed the same records
        // it returns exactly the pictures this reader does. The copy writes each picture as its own
        // record, so there FFmpeg's IVR demuxer must hand back every picture this reader produced,
        // byte for byte, in its own framing (slice count, slice table, picture).
        if (copiedHashes.Length == originalHashes.Length)
          Assert.That(copiedHashes, Is.EqualTo(originalHashes), $"stream {stream.Index} ({stream.Codec})");
        else {
          Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
          var expected = IvrContainer.ReadPackets(container, stream.Index).Select(static p => _RealVideoPacketHash(p)).ToArray();
          Assert.That(_FrameHashes(copy, stream, copy: true).Select(_Hash).ToArray(), Is.EqualTo(expected), $"stream {stream.Index} packets");
        }
      }
    } finally {
      File.Delete(copy);
    }
  }

  private static string _Hash(string line) => line[(line.LastIndexOf(',') + 1)..].Trim();

  private static string _RealVideoPacketHash(CodedPacket packet) {
    var offsets = packet.FragmentOffsets ?? [0];
    var framed = new byte[1 + 8 * offsets.Count + packet.Data.Length];
    framed[0] = (byte)(offsets.Count - 1);
    for (var i = 0; i < offsets.Count; ++i) {
      framed[1 + 8 * i] = 1;
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(framed.AsSpan(5 + 8 * i), offsets[i]);
    }
    packet.Data.Span.CopyTo(framed.AsSpan(1 + 8 * offsets.Count));
    return Convert.ToHexString(System.Security.Cryptography.MD5.HashData(framed)).ToLowerInvariant();
  }

  private static string[] _FrameHashes(string path, MediaStreamInfo stream, bool copy = false) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-f", "ivr", "-i", path, "-map", $"0:{stream.Index}" })
      start.ArgumentList.Add(argument);
    if (copy) {
      start.ArgumentList.Add("-c");
      start.ArgumentList.Add("copy");
    } else if (stream.Kind == MediaStreamKind.Video) {
      start.ArgumentList.Add("-pix_fmt");
      start.ArgumentList.Add("rgb24");
    } else {
      start.ArgumentList.Add("-c:a");
      start.ArgumentList.Add("pcm_s16le");
    }
    foreach (var argument in new[] { "-f", "framemd5", "-" })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"FFmpeg timed out reading {path}.");
    }

    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return stdout.GetAwaiter().GetResult().Split('\n')
      .Select(static line => line.Trim())
      .Where(static line => line.Length != 0 && !line.StartsWith('#'))
      .ToArray();
  }
}
