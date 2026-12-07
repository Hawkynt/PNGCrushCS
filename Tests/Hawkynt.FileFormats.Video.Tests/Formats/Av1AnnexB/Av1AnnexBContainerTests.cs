using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Av1AnnexB;
using FileFormat.Av1Video;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Av1AnnexB;

[TestFixture]
public sealed class Av1AnnexBContainerTests {

  private static byte[] _MinimalLowOverheadPacket() {
    // Low-overhead OBU temporal unit: TD (0x12 0x00) + minimal reduced_still_picture Sequence Header (64x48) + dummy Frame OBU.
    // Sequence header payload: profile=0(3), still=1(1), reduced=1(1), level=0(5), wbits=5(4), hbits=5(4), w=63(6), h=47(6), pad=2b -> 32 bits = 4 bytes.
    byte[] seqPayload = [0x18, 0x01, 0x57, 0xEB, 0xC0];
    using var ms = new MemoryStream();
    ms.Write([0x12, 0x00]); // OBU_TEMPORAL_DELIMITER, has_size=1, size=0
    ms.Write([0x0A, (byte)seqPayload.Length]); // OBU_SEQUENCE_HEADER, has_size=1
    ms.Write(seqPayload);
    ms.Write([0x32, 0x04, 0xAA, 0xBB, 0xCC, 0xDD]); // OBU_FRAME, has_size=1, size=4
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void DisambiguationFromLowOverheadObu_RoutesEachFormatToItsOwnReader() {
    var lowOverhead = _MinimalLowOverheadPacket();
    Assert.That(Av1VideoContainer.MatchesSignature(lowOverhead), Is.True);
    Assert.That(Av1AnnexBContainer.MatchesSignature(lowOverhead), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(lowOverhead), Is.EqualTo(VideoFormat.Av1Video));

    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("av01") };
    var annexB = VideoIO.Mux<Av1AnnexBWriter>([stream], [new(0, lowOverhead, 0, 0, IsKeyFrame: true)]);

    Assert.That(Av1AnnexBContainer.MatchesSignature(annexB), Is.True);
    Assert.That(Av1VideoContainer.MatchesSignature(annexB), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(annexB), Is.EqualTo(VideoFormat.Av1AnnexB));

    var container = Av1AnnexBContainer.FromBytes(annexB);
    var packets = Av1AnnexBContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(1));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(lowOverhead));
    Assert.That(packets[0].IsKeyFrame, Is.True);

    var remuxed = VideoIO.Mux<Av1AnnexBWriter>(Av1AnnexBContainer.Streams(container), packets);
    Assert.That(remuxed, Is.EqualTo(annexB));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedLeb128_AreRejectedWithoutUnboundedAllocation() {
    var lowOverhead = _MinimalLowOverheadPacket();
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("av01") };
    var annexB = VideoIO.Mux<Av1AnnexBWriter>([stream], [new(0, lowOverhead, 0, 0, IsKeyFrame: true)]);

    var zeroed = (byte[])annexB.Clone();
    Array.Clear(zeroed, 0, Math.Min(16, zeroed.Length));
    Assert.That(Av1AnnexBContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Av1AnnexBContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    // Truncated inside temporal unit payload.
    var truncated = annexB[..^2];
    var c = Av1AnnexBContainer.FromBytes(truncated);
    Assert.That(() => Av1AnnexBContainer.ReadPackets(c).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void RealLibaomAv1Stream_AnnexBConversionMatchesFFprobeAndDecodesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("av1-annexb-oracle");
    try {
      var obuPath = Path.Combine(dir.FullName, "clip.obu");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=25:duration=0.12",
        "-c:v", "libaom-av1", "-cpu-used", "8", "-f", "obu", obuPath);

      var obuBytes = File.ReadAllBytes(obuPath);
      // Low-overhead .obu MUST still go to Av1Video.
      Assert.That(VideoFormatRegistry.Detect(obuBytes), Is.EqualTo(VideoFormat.Av1Video));

      var loContainer = Av1VideoContainer.FromBytes(obuBytes);
      var loPackets = Av1VideoContainer.ReadPackets(loContainer).ToList();

      // Re-frame to Annex B using Av1AnnexBWriter.
      var annexBBytes = VideoIO.Mux<Av1AnnexBWriter>(Av1VideoContainer.Streams(loContainer), loPackets);
      Assert.That(VideoFormatRegistry.Detect(annexBBytes), Is.EqualTo(VideoFormat.Av1AnnexB));

      var annexBPath = Path.Combine(dir.FullName, "clip.av1");
      File.WriteAllBytes(annexBPath, annexBBytes);

      // Verify ffprobe -f av1 sees exact dimensions and identical packet sizes.
      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _Run(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-show_packets", "-f", "av1", annexBPath);
      Assert.That(probeOut, Does.Contain("codec_name=av1"));
      Assert.That(probeOut, Does.Contain("width=64"));
      Assert.That(probeOut, Does.Contain("height=48"));

      var ffSizes = probeOut.Split('\n')
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..].Trim()))
        .ToList();

      var container = Av1AnnexBContainer.FromBytes(annexBBytes);
      var streams = Av1AnnexBContainer.Streams(container);
      var packets = Av1AnnexBContainer.ReadPackets(container).ToList();

      Assert.Multiple(() => {
        Assert.That(streams[0].Width, Is.EqualTo(64));
        Assert.That(streams[0].Height, Is.EqualTo(48));
        Assert.That(packets.Select(static p => p.Data.Length).ToList(), Is.EqualTo(ffSizes));
      });

      // Verify packets match original low-overhead OBUs byte-for-byte.
      Assert.That(packets.Count, Is.EqualTo(loPackets.Count));
      for (var i = 0; i < loPackets.Count; ++i)
        Assert.That(packets[i].Data.ToArray(), Is.EqualTo(loPackets[i].Data.ToArray()), $"TU {i}");

      // Verify ffmpeg -f av1 decodes our Annex B stream cleanly with zero errors.
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "av1", "-i", annexBPath, "-f", "null", "-");

      // Verify remux round-trip yields identical Annex B bytes.
      var remuxed = VideoIO.Mux<Av1AnnexBWriter>(streams, packets);
      Assert.That(remuxed, Is.EqualTo(annexBBytes));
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
