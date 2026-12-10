using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avs2Video;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Avs2Video;

[TestFixture]
public sealed class Avs2VideoContainerTests {

  private static byte[] _BuildAvs2Stream(int width, int height, byte profile = 0x20, int samplePrecision = 1, int encodingPrecision = 1, int frameRateCode = 3) {
    var bits = new List<int>();
    void Put(int v, int n) { for (var i = n - 1; i >= 0; --i) bits.Add((v >> i) & 1); }

    Put(profile, 8);
    Put(0x48, 8); // level_id
    Put(1, 1);    // progressive_sequence
    Put(0, 1);    // field_coded_sequence
    Put(width, 14);
    Put(height, 14);
    Put(1, 2);    // chroma_format = 4:2:0
    Put(samplePrecision, 3);
    if (profile is 0x22 or 0x32)
      Put(encodingPrecision, 3);
    Put(1, 4);    // aspect_ratio
    Put(frameRateCode, 4);
    Put(100, 18); // bit_rate_lower
    Put(1, 1);    // marker_bit
    Put(0, 12);   // bit_rate_upper
    Put(1, 1);    // low_delay
    Put(1, 1);    // marker_bit
    // Pad sequence header payload to >= 21 bytes (matching real AVS2 LCU/SAO/WQ header length checked by FFmpeg avs2_probe).
    while (bits.Count < 22 * 8) bits.Add(0);

    var payload = new byte[bits.Count / 8];
    for (var i = 0; i < payload.Length; ++i) {
      byte b = 0;
      for (var j = 0; j < 8; ++j) b = (byte)((b << 1) | bits[i * 8 + j]);
      payload[i] = b;
    }

    using var ms = new MemoryStream();
    ms.Write([0x00, 0x00, 0x01, 0xB0]);
    ms.Write(payload);
    ms.Write([0x00, 0x00, 0x01, 0xB3, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x01, 0x00, 0xAA, 0xBB]);
    ms.Write([0x00, 0x00, 0x01, 0xB6, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x01, 0x00, 0xCC, 0xDD]);
    ms.Write([0x00, 0x00, 0x01, 0xB1]);
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void Avs2MainAndMain10_ParseHeaderSplitPicturesAndRemuxBitExact() {
    var main8 = _BuildAvs2Stream(64, 48, profile: 0x20, samplePrecision: 1, frameRateCode: 3);
    Assert.That(Avs2VideoContainer.MatchesSignature(main8), Is.True);
    Assert.That(VideoFormatRegistry.Detect(main8), Is.EqualTo(VideoFormat.Avs2Video));

    var container = Avs2VideoContainer.FromBytes(main8);
    var streams = Avs2VideoContainer.Streams(container);
    var packets = Avs2VideoContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("avs2")));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(8));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });
    Assert.That(VideoIO.Mux<Avs2VideoWriter>(streams, packets), Is.EqualTo(main8));

    // Main10 profile must flag 10-bit precision accurately.
    var main10 = _BuildAvs2Stream(1920, 1080, profile: 0x22, samplePrecision: 2, encodingPrecision: 2, frameRateCode: 6);
    Assert.That(VideoFormatRegistry.Detect(main10), Is.EqualTo(VideoFormat.Avs2Video));
    var c10 = Avs2VideoContainer.FromBytes(main10);
    var s10 = Avs2VideoContainer.Streams(c10);
    var m10 = Avs2VideoContainer.Metadata(c10);
    Assert.Multiple(() => {
      Assert.That(s10[0].Width, Is.EqualTo(1920));
      Assert.That(s10[0].Height, Is.EqualTo(1080));
      Assert.That(s10[0].BitsPerPixel, Is.EqualTo(10));
      Assert.That(s10[0].FrameRate, Is.EqualTo(new Rational(50, 1)));
      Assert.That(m10.TextEntries.First(static e => e.Keyword == "10bit").Text, Is.EqualTo("true"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedStream_AreRejected() {
    var zeroed = new byte[64];
    Assert.That(Avs2VideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Avs2VideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    byte[] truncated = [0x00, 0x00, 0x01, 0xB0, 0x20, 0x48];
    Assert.That(Avs2VideoContainer.MatchesSignature(truncated), Is.Null);
    Assert.That(() => Avs2VideoContainer.FromBytes(truncated), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeAvs2_AutoDetectsAndMatchesStreamAndPackets() {
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe binary not found alongside ffmpeg.");

    var data = _BuildAvs2Stream(64, 48, profile: 0x20, frameRateCode: 3);
    var container = Avs2VideoContainer.FromBytes(data);
    var remuxed = VideoIO.Mux<Avs2VideoWriter>(Avs2VideoContainer.Streams(container), Avs2VideoContainer.ReadPackets(container));
    var ourPackets = Avs2VideoContainer.ReadPackets(container).ToList();

    var dir = Directory.CreateTempSubdirectory("avs2-oracle");
    try {
      var path = Path.Combine(dir.FullName, "clip.avs2");
      File.WriteAllBytes(path, remuxed);
      var stdout = _Run(ffprobe, "-hide_banner", "-v", "error", "-show_format", "-show_streams", "-show_packets", path);

      Assert.That(stdout, Does.Contain("format_name=avs2"));
      Assert.That(stdout, Does.Contain("codec_name=avs2"));
      Assert.That(stdout, Does.Contain("width=64"));
      Assert.That(stdout, Does.Contain("height=48"));
      Assert.That(stdout, Does.Contain("r_frame_rate=25/1"));

      var sizes = stdout.Split('\n')
        .Select(static l => l.Trim())
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..]))
        .Take(ourPackets.Count)
        .ToList();
      Assert.That(sizes, Is.EqualTo(ourPackets.Select(static p => p.Data.Length).ToList()));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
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
