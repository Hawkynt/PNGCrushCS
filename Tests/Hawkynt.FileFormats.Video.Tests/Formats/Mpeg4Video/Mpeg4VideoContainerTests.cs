using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mpeg4Video;
using FileFormat.Mp4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpeg4Video;

[TestFixture]
public sealed class Mpeg4VideoContainerTests {

  private static RawImage _Pattern(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((x * 4 + seed * 31) & 0xFF);
        rgb[o + 1] = (byte)((y * 4 + seed * 17) & 0xFF);
        rgb[o + 2] = (byte)((x ^ y ^ (seed * 23)) & 0xFF);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static byte[] _EncodeMpeg4(int width, int height, int frames) {
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = width,
      Height = height,
      FrameRate = new Rational(25, 1),
    };
    var encoder = Mpeg4VideoEncoder.Create(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i)
      if (encoder.TryEncode(_Pattern(width, height, i), i, out var pkt))
        packets.Add(pkt);
    packets.AddRange(encoder.Flush());
    return VideoIO.Mux<Mpeg4VideoWriter>([encoder.DescribeStream()], packets);
  }

  [Test]
  [Category("Unit")]
  public void EncodedMpeg4Stream_RoundTripsAndDecodes() {
    var raw = _EncodeMpeg4(64, 48, 4);

    Assert.That(Mpeg4VideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.Mpeg4Video));

    var container = Mpeg4VideoContainer.FromBytes(raw);
    var streams = Mpeg4VideoContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
    });

    var packets = Mpeg4VideoContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(4));
    Assert.That(packets[0].IsKeyFrame, Is.True);

    var remuxed = VideoIO.Mux<Mpeg4VideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));

    var decoded = VideoFormatRegistry.DecodeFrames(remuxed).ToList();
    Assert.That(decoded, Has.Count.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void AppleMp4M4vAndMpeg12AndZeroedHeader_AreNotClaimed() {
    // Minimal MP4 'ftyp' box (Apple .m4v is an ISO BMFF container, NOT raw MPEG-4 ES).
    byte[] appleM4v = [
      0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
      (byte)'M', (byte)'4', (byte)'V', (byte)' ', 0x00, 0x00, 0x00, 0x01,
      (byte)'M', (byte)'4', (byte)'V', (byte)' ', (byte)'i', (byte)'s', (byte)'o', (byte)'m',
    ];
    Assert.That(Mpeg4VideoContainer.MatchesSignature(appleM4v), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(appleM4v), Is.EqualTo(VideoFormat.Mp4));

    // MPEG-1/2 sequence header (00 00 01 B3) belongs to MpegVideo, not Mpeg4Video.
    byte[] mpeg12 = [0x00, 0x00, 0x01, 0xB3, 0x04, 0x00, 0x30, 0x13, 0xFF, 0xFF, 0xE0, 0x18];
    Assert.That(Mpeg4VideoContainer.MatchesSignature(mpeg12), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(mpeg12), Is.EqualTo(VideoFormat.MpegVideo));

    var raw = _EncodeMpeg4(64, 48, 2);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);
    Assert.That(Mpeg4VideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Mpeg4VideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void PackedBitstreamUserDataAndBackToBackVops_AreDetectedAndSplit() {
    // VOS + VO + VOL (from encoder) + DivX packed user data + I-VOP + packed [P-VOP][B-VOP] + N-VOP
    var raw = _EncodeMpeg4(64, 48, 3);
    var firstContainer = Mpeg4VideoContainer.FromBytes(raw);
    var origPackets = Mpeg4VideoContainer.ReadPackets(firstContainer).ToList();

    using var ms = new MemoryStream();
    // Prepend VOS + DivX packed user data before first packet
    ms.Write([0x00, 0x00, 0x01, 0xB0, 0x01]);
    ms.Write([0x00, 0x00, 0x01, 0xB2]);
    ms.Write("DivX503b1393p\0"u8);
    foreach (var pkt in origPackets)
      ms.Write(pkt.Data.Span);
    // Append a minimal 1-byte N-VOP (vop_coding_type=01 P, modulo=0, marker=1, time_inc=0, marker=1, vop_coded=0)
    ms.Write([0x00, 0x00, 0x01, 0xB6, 0x50, 0x00, 0x00]);

    var packed = ms.ToArray();
    var container = Mpeg4VideoContainer.FromBytes(packed);
    var split = Mpeg4VideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(container.IsPackedBitstream, Is.True);
      Assert.That(Mpeg4VideoContainer.Metadata(container).EncodedBy, Does.StartWith("DivX503b1393p"));
      Assert.That(split, Has.Count.EqualTo(4));
    });
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegEncodedM4vWithBFrames_MatchesFFprobeAndDecodesWithRegistry() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("m4v-oracle");
    try {
      var samplePath = Path.Combine(dir.FullName, "clip.m4v");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=25:duration=0.24",
        "-c:v", "mpeg4", "-bf", "2", "-f", "m4v", samplePath);

      var bytes = File.ReadAllBytes(samplePath);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Mpeg4Video));

      var container = Mpeg4VideoContainer.FromBytes(bytes);
      var packets = Mpeg4VideoContainer.ReadPackets(container).ToList();
      var ffSizes = _FfprobePacketSizes("m4v", samplePath);

      Assert.That(packets.Select(static p => p.Data.Length).ToList(), Is.EqualTo(ffSizes));

      var remuxed = VideoIO.Mux<Mpeg4VideoWriter>(Mpeg4VideoContainer.Streams(container), packets);
      Assert.That(remuxed, Is.EqualTo(bytes));

      var decoded = VideoFormatRegistry.DecodeFrames(bytes).ToList();
      Assert.That(decoded, Has.Count.EqualTo(ffSizes.Count));

      // Verify our encoder -> Mpeg4VideoWriter is accepted and decoded by FFmpeg.
      var ours = _EncodeMpeg4(64, 48, 3);
      var ourPath = Path.Combine(dir.FullName, "ours.m4v");
      File.WriteAllBytes(ourPath, ours);
      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(ourPath, 64, 48, 3);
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
