using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Avs3Video;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Avs3Video;

[TestFixture]
public sealed class Avs3VideoContainerTests {

  private static byte[] _BuildAvs3Stream(
    int width,
    int height,
    byte profile = 0x20,
    int samplePrecision = 1,
    int encodingPrecision = 1,
    int frameRateCode = 3,
    bool includeHdrExtension = false) {
    var bits = new List<int>();
    void Put(int v, int n) { for (var i = n - 1; i >= 0; --i) bits.Add((v >> i) & 1); }

    Put(profile, 8);
    Put(0x10, 8); // level
    Put(1, 1);    // progressive
    Put(0, 1);    // field_coded
    Put(0, 1);    // library_stream_flag
    Put(0, 1);    // library_picture_enable_flag
    Put(1, 1);    // marker1
    Put(width, 14);
    Put(1, 1);    // marker2
    Put(height, 14);
    Put(1, 2);    // chroma 4:2:0
    Put(samplePrecision, 3);
    if (profile is 0x22 or 0x32)
      Put(encodingPrecision, 3);
    Put(1, 1);    // marker3
    Put(1, 4);    // aspect_ratio
    Put(frameRateCode, 4);
    Put(1, 1);    // marker4
    Put(100, 18); // bit_rate_lower
    Put(1, 1);    // marker5
    Put(0, 12);   // bit_rate_upper
    Put(1, 1);    // low_delay
    while (bits.Count < 18 * 8) bits.Add(0);

    var payload = new byte[bits.Count / 8];
    for (var i = 0; i < payload.Length; ++i) {
      byte b = 0;
      for (var j = 0; j < 8; ++j) b = (byte)((b << 1) | bits[i * 8 + j]);
      payload[i] = b;
    }

    using var ms = new MemoryStream();
    ms.Write([0x00, 0x00, 0x01, 0xB0]);
    ms.Write(payload);
    if (includeHdrExtension)
      ms.Write([0x00, 0x00, 0x01, 0xB5, 0xA0, 0x01, 0x02, 0x03]);
    ms.Write([0x00, 0x00, 0x01, 0xB3, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x01, 0x00, 0xAA, 0xBB]);
    ms.Write([0x00, 0x00, 0x01, 0xB6, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x01, 0x00, 0xCC, 0xDD]);
    ms.Write([0x00, 0x00, 0x01, 0xB1]);
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void Avs3MainAndMain10Hdr_ParseHeaderSplitPicturesAndRemuxBitExact() {
    var main8 = _BuildAvs3Stream(320, 240, profile: 0x20, frameRateCode: 3);
    Assert.That(Avs3VideoContainer.MatchesSignature(main8), Is.True);
    Assert.That(VideoFormatRegistry.Detect(main8), Is.EqualTo(VideoFormat.Avs3Video));

    var container = Avs3VideoContainer.FromBytes(main8);
    var streams = Avs3VideoContainer.Streams(container);
    var packets = Avs3VideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("avs3")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(8));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });
    Assert.That(VideoIO.Mux<Avs3VideoWriter>(streams, packets), Is.EqualTo(main8));

    var main10Hdr = _BuildAvs3Stream(3840, 2160, profile: 0x22, samplePrecision: 2, encodingPrecision: 2, frameRateCode: 8, includeHdrExtension: true);
    Assert.That(VideoFormatRegistry.Detect(main10Hdr), Is.EqualTo(VideoFormat.Avs3Video));
    var c10 = Avs3VideoContainer.FromBytes(main10Hdr);
    Assert.Multiple(() => {
      Assert.That(Avs3VideoContainer.Streams(c10)[0].Width, Is.EqualTo(3840));
      Assert.That(Avs3VideoContainer.Streams(c10)[0].Height, Is.EqualTo(2160));
      Assert.That(Avs3VideoContainer.Streams(c10)[0].BitsPerPixel, Is.EqualTo(10));
      Assert.That(Avs3VideoContainer.Streams(c10)[0].FrameRate, Is.EqualTo(new Rational(60, 1)));
      Assert.That(c10.HasHdrMetadata, Is.True);
      Assert.That(Avs3VideoContainer.Metadata(c10).TextEntries.Any(static e => e.Keyword == "hdr_metadata" && e.Text == "true"), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedStream_AreRejected() {
    var zeroed = new byte[64];
    Assert.That(Avs3VideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Avs3VideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    byte[] truncated = [0x00, 0x00, 0x01, 0xB0, 0x20, 0x10];
    Assert.That(Avs3VideoContainer.MatchesSignature(truncated), Is.Null);
    Assert.That(() => Avs3VideoContainer.FromBytes(truncated), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeAvs3_MatchesPacketBoundariesAndFrameRate() {
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe binary not found alongside ffmpeg.");

    var data = _BuildAvs3Stream(320, 240, profile: 0x20, frameRateCode: 3);
    var container = Avs3VideoContainer.FromBytes(data);
    var remuxed = VideoIO.Mux<Avs3VideoWriter>(Avs3VideoContainer.Streams(container), Avs3VideoContainer.ReadPackets(container));
    var ourPackets = Avs3VideoContainer.ReadPackets(container).ToList();

    var dir = Directory.CreateTempSubdirectory("avs3-oracle");
    try {
      var path = Path.Combine(dir.FullName, "clip.avs3");
      File.WriteAllBytes(path, remuxed);
      var stdout = _Run(ffprobe, "-hide_banner", "-v", "error", "-show_format", "-show_streams", "-show_packets", path);

      Assert.That(stdout, Does.Contain("format_name=avs3"));
      Assert.That(stdout, Does.Contain("codec_name=avs3"));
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
