using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.DnxHdVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DnxHdVideo;

[TestFixture]
public sealed class DnxHdVideoContainerTests {

  private static RawImage _Bars(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)(((x / 8) * 19 + seed * 41) & 0xFF);
        rgb[o + 1] = (byte)(((y / 8) * 23 + seed * 17) & 0xFF);
        rgb[o + 2] = (byte)(128 + ((seed * 31) & 0x7F));
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static byte[] _EncodeDnxHd960x720(int frames) {
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("AVdn"),
      Width = 960,
      Height = 720,
      FrameRate = new Rational(25, 1),
    };
    var encoder = DnxHdVideoEncoder.Create(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      Assert.That(encoder.TryEncode(_Bars(960, 720, i), i, out var pkt), Is.True);
      packets.Add(pkt);
    }
    packets.AddRange(encoder.Flush());
    return VideoIO.Mux<DnxHdVideoWriter>([encoder.DescribeStream()], packets);
  }

  [Test]
  [Category("Unit")]
  public void EncodedDnxHdStream_RoundTripsAndDecodes() {
    var raw = _EncodeDnxHd960x720(2);

    Assert.That(DnxHdVideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.DnxHdVideo));

    var container = DnxHdVideoContainer.FromBytes(raw);
    var streams = DnxHdVideoContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("AVdn")));
      Assert.That(streams[0].Width, Is.EqualTo(960));
      Assert.That(streams[0].Height, Is.EqualTo(720));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
    });

    var packets = DnxHdVideoContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(2));
    Assert.That(packets[0].Data.Length, Is.EqualTo(212_992));

    var remuxed = VideoIO.Mux<DnxHdVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));

    var decoded = VideoFormatRegistry.DecodeFrames(remuxed).ToList();
    Assert.That(decoded, Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedFrame_AreRejected() {
    var raw = _EncodeDnxHd960x720(1);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);

    Assert.That(DnxHdVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => DnxHdVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    var truncated = raw[..1024];
    var c = DnxHdVideoContainer.FromBytes(truncated);
    Assert.That(() => DnxHdVideoContainer.ReadPackets(c).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDnxHdAndDnxHrStreams_PacketSplittingAndDecodeMatchFFprobe() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("dnxhd-oracle");
    try {
      // 1. Classic fixed-CID DNxHD (1280x720 CID 1251)
      var hdPath = Path.Combine(dir.FullName, "clip.dnxhd");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=1280x720:rate=25:duration=0.08",
        "-c:v", "dnxhd", "-b:v", "90M", "-pix_fmt", "yuv422p", "-f", "dnxhd", hdPath);

      var hdBytes = File.ReadAllBytes(hdPath);
      Assert.That(VideoFormatRegistry.Detect(hdBytes), Is.EqualTo(VideoFormat.DnxHdVideo));
      var hdContainer = DnxHdVideoContainer.FromBytes(hdBytes);
      var hdPackets = DnxHdVideoContainer.ReadPackets(hdContainer).ToList();
      Assert.That(hdPackets.Select(static p => p.Data.Length).ToList(), Is.EqualTo(_FfprobePacketSizes("dnxhd", hdPath)));
      Assert.That(VideoFormatRegistry.DecodeFrames(hdBytes).ToList(), Has.Count.EqualTo(hdPackets.Count));

      // 2. Variable-size DNxHR SQ (320x240 CID 1273, header version 3)
      var hrPath = Path.Combine(dir.FullName, "clip.dnxhr");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=320x240:rate=25:duration=0.12",
        "-c:v", "dnxhd", "-profile:v", "dnxhr_sq", "-pix_fmt", "yuv422p", "-f", "dnxhd", hrPath);

      var hrBytes = File.ReadAllBytes(hrPath);
      Assert.That(VideoFormatRegistry.Detect(hrBytes), Is.EqualTo(VideoFormat.DnxHdVideo));
      var hrContainer = DnxHdVideoContainer.FromBytes(hrBytes);
      var hrStreams = DnxHdVideoContainer.Streams(hrContainer);
      Assert.Multiple(() => {
        Assert.That(hrStreams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("AVdh")));
        Assert.That(hrStreams[0].Width, Is.EqualTo(320));
        Assert.That(hrStreams[0].Height, Is.EqualTo(240));
      });
      var hrPackets = DnxHdVideoContainer.ReadPackets(hrContainer).ToList();
      Assert.That(hrPackets.Select(static p => p.Data.Length).ToList(), Is.EqualTo(_FfprobePacketSizes("dnxhd", hrPath)));
      Assert.That(VideoIO.Mux<DnxHdVideoWriter>(hrStreams, hrPackets), Is.EqualTo(hrBytes));
      Assert.That(VideoFormatRegistry.DecodeFrames(hrBytes).ToList(), Has.Count.EqualTo(hrPackets.Count));

      // 3. Verify our DnxHdVideoEncoder -> DnxHdVideoWriter decodes in FFmpeg.
      var ours = _EncodeDnxHd960x720(2);
      var ourPath = Path.Combine(dir.FullName, "ours.dnxhd");
      File.WriteAllBytes(ourPath, ours);
      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(ourPath, 960, 720, 2);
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
