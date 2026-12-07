using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.H261Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.H261Video;

[TestFixture]
public sealed class H261VideoContainerTests {

  private static RawImage _Gradient(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((x * 3 + seed * 17) & 0xFF);
        rgb[o + 1] = (byte)((y * 5 + seed * 29) & 0xFF);
        rgb[o + 2] = (byte)(((x + y) * 2 + seed * 11) & 0xFF);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static byte[] _EncodeH261(int width, int height, int frames) {
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("H261"),
      Width = width,
      Height = height,
      FrameRate = new Rational(30_000, 1_001),
    };
    var encoder = H261VideoEncoder.Create(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      Assert.That(encoder.TryEncode(_Gradient(width, height, i), i, out var pkt), Is.True);
      packets.Add(pkt);
    }
    packets.AddRange(encoder.Flush());
    return VideoIO.Mux<H261VideoWriter>([encoder.DescribeStream()], packets);
  }

  [Test]
  [Category("Unit")]
  [TestCase(176, 144)]
  [TestCase(352, 288)]
  public void EncodedQcifAndCifStreams_RoundTripDemuxMuxAndDecode(int width, int height) {
    var raw = _EncodeH261(width, height, 3);

    Assert.That(H261VideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.H261Video));

    var container = H261VideoContainer.FromBytes(raw);
    var streams = H261VideoContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H261")));
      Assert.That(streams[0].Width, Is.EqualTo(width));
      Assert.That(streams[0].Height, Is.EqualTo(height));
    });

    var packets = H261VideoContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(3));

    var remuxed = VideoIO.Mux<H261VideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));

    var decoded = VideoFormatRegistry.DecodeFrames(remuxed).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
    foreach (var frame in decoded)
      Assert.That((frame.Image.Width, frame.Image.Height), Is.EqualTo((width, height)));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedInput_AreRejected() {
    var raw = _EncodeH261(176, 144, 2);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);

    Assert.That(H261VideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => H261VideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => H261VideoContainer.FromBytes([0x00, 0x01, 0x00]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegEncodedH261Stream_PacketBoundariesAndDecodeMatchFFprobe() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("h261-oracle");
    try {
      var samplePath = Path.Combine(dir.FullName, "clip.h261");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=176x144:rate=30000/1001:duration=0.14",
        "-c:v", "h261", "-f", "h261", samplePath);

      var bytes = File.ReadAllBytes(samplePath);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.H261Video));

      var container = H261VideoContainer.FromBytes(bytes);
      var packets = H261VideoContainer.ReadPackets(container).ToList();
      var ffSizes = _FfprobePacketSizes("h261", samplePath);

      Assert.That(packets.Select(static p => p.Data.Length).ToList(), Is.EqualTo(ffSizes));

      // Remux and verify FFmpeg decodes our muxer output cleanly.
      var remuxed = VideoIO.Mux<H261VideoWriter>(H261VideoContainer.Streams(container), packets);
      Assert.That(remuxed, Is.EqualTo(bytes));

      // Also verify our own encoder -> H261VideoWriter is accepted and decoded by FFmpeg.
      var ours = _EncodeH261(176, 144, 3);
      var ourPath = Path.Combine(dir.FullName, "ours.h261");
      File.WriteAllBytes(ourPath, ours);
      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(ourPath, 176, 144, 3);
      Assert.That(decodedOk, Is.True, detail);
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static List<int> _FfprobePacketSizes(string format, string path) {
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    var output = _Run(ffprobe, "-hide_banner", "-loglevel", "error", "-show_packets", "-f", format, path);
    return output.Split('\n')
      .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
      .Select(static l => int.Parse(l["size=".Length..].Trim()))
      .ToList();
  }

  private static string _Run(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stdout = p.StandardOutput.ReadToEnd();
    var stderr = p.StandardError.ReadToEnd();
    p.WaitForExit(30_000);
    Assert.That(p.ExitCode, Is.EqualTo(0), $"{exe} failed: {stderr}");
    return stdout;
  }
}
