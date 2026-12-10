using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.CavsVideo;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CavsVideo;

[TestFixture]
public sealed class CavsVideoContainerTests {

  private static byte[] _BuildCavsStream(int width, int height, int frameRateCode = 3, byte profile = 0x20, bool includeEdit = false) {
    var bits = new List<int>();
    void Put(int v, int n) { for (var i = n - 1; i >= 0; --i) bits.Add((v >> i) & 1); }

    Put(profile, 8);
    Put(0x20, 8); // level_id
    Put(1, 1);    // progressive
    Put(width, 14);
    Put(height, 14);
    Put(1, 2);    // chroma 4:2:0
    Put(1, 3);    // sample_precision 8-bit
    Put(1, 4);    // aspect_ratio 1:1
    Put(frameRateCode, 4);
    Put(100, 18); // bit_rate_lower
    Put(1, 1);    // marker
    Put(0, 12);   // bit_rate_upper
    Put(1, 1);    // low_delay
    Put(1, 1);    // marker
    Put(16, 18);  // bbv_buffer_size
    Put(0, 3);    // reserved

    while (bits.Count % 8 != 0) bits.Add(0);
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
    if (includeEdit)
      ms.Write([0x00, 0x00, 0x01, 0xB7]);
    ms.Write([0x00, 0x00, 0x01, 0xB1]);
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void CavsElementaryStream_ParsesHeaderSplitsPicturesAndRemuxesBitExact() {
    var data = _BuildCavsStream(64, 48, frameRateCode: 3);

    Assert.That(CavsVideoContainer.MatchesSignature(data), Is.True);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.CavsVideo));

    var container = CavsVideoContainer.FromBytes(data);
    var streams = CavsVideoContainer.Streams(container);
    var packets = CavsVideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("cavs")));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });

    var remuxed = VideoIO.Mux<CavsVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedMpeg4VosAndTruncatedStreams_AreRejected() {
    var zeroed = new byte[64];
    Assert.That(CavsVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => CavsVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    // MPEG-4 Part 2 VOS (5 bytes: 00 00 01 B0 20 followed immediately by 00 00 01 B5) must never be claimed as CAVS.
    byte[] mpeg4Vos = [0x00, 0x00, 0x01, 0xB0, 0x20, 0x00, 0x00, 0x01, 0xB5, 0x09, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x20];
    Assert.That(CavsVideoContainer.MatchesSignature(mpeg4Vos), Is.Null);
    Assert.That(() => CavsVideoContainer.FromBytes(mpeg4Vos), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeCavs_AgreesOnStreamAndPacketBoundaries() {
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe binary not found alongside ffmpeg.");

    var data = _BuildCavsStream(64, 48, frameRateCode: 3);
    var container = CavsVideoContainer.FromBytes(data);
    var remuxed = VideoIO.Mux<CavsVideoWriter>(CavsVideoContainer.Streams(container), CavsVideoContainer.ReadPackets(container));
    var ourPackets = CavsVideoContainer.ReadPackets(container).ToList();

    var dir = Directory.CreateTempSubdirectory("cavs-oracle");
    try {
      var path = Path.Combine(dir.FullName, "clip.cavs");
      File.WriteAllBytes(path, remuxed);
      var stdout = _Run(ffprobe, "-hide_banner", "-v", "error", "-f", "cavsvideo", "-show_streams", "-show_packets", path);

      Assert.That(stdout, Does.Contain("codec_name=cavs"));
      Assert.That(stdout, Does.Contain("width=64"));
      Assert.That(stdout, Does.Contain("height=48"));
      Assert.That(stdout, Does.Contain("r_frame_rate=25/1"));

      var sizes = stdout.Split('\n')
        .Select(static l => l.Trim())
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..]))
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
