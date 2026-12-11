using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Vc1Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vc1Video;

[TestFixture]
public sealed class Vc1VideoContainerTests {

  /// <summary>Builds a conforming SMPTE 421M Advanced Profile sequence header (00 00 01 0F).</summary>
  private static byte[] _BuildSequenceHeader(int width, int height, int level = 1, bool interlaced = false) {
    // PROFILE(2)=3, LEVEL(3), COLORDIFF_FORMAT(2)=1, FRMRTQ_POSTPROC(3)=7, BITRTQ_POSTPROC(5)=31, POSTPROCFLAG(1)=0
    // MAX_CODED_WIDTH(12) = width/2 - 1, MAX_CODED_HEIGHT(12) = height/2 - 1
    // PULLDOWN(1)=0, INTERLACE(1), TFCNTRFLAG(1)=0, FINTERPFLAG(1)=0, RESERVED(1)=1, PSF(1)=0, DISPLAY_EXT(1)=0, trailing 1
    var wField = (width / 2) - 1;
    var hField = (height / 2) - 1;

    var bits = new List<int>();
    void WriteBits(int val, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((val >> i) & 1);
    }

    WriteBits(3, 2); // PROFILE = Advanced
    WriteBits(level, 3); // LEVEL
    WriteBits(1, 2); // COLORDIFF_FORMAT = 4:2:0
    WriteBits(7, 3); // FRMRTQ_POSTPROC
    WriteBits(31, 5); // BITRTQ_POSTPROC
    WriteBits(0, 1); // POSTPROCFLAG
    WriteBits(wField, 12);
    WriteBits(hField, 12);
    WriteBits(0, 1); // PULLDOWN
    WriteBits(interlaced ? 1 : 0, 1); // INTERLACE
    WriteBits(0, 1); // TFCNTRFLAG
    WriteBits(0, 1); // FINTERPFLAG
    WriteBits(1, 1); // RESERVED
    WriteBits(0, 1); // PSF
    WriteBits(0, 1); // DISPLAY_EXT
    WriteBits(1, 1); // RBDU stop bit
    while (bits.Count % 8 != 0)
      bits.Add(0);

    var rbdu = new byte[bits.Count / 8];
    for (var i = 0; i < bits.Count; ++i)
      rbdu[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));

    var ebdu = Vc1VideoReader.InsertEmulationPrevention(rbdu);
    var unit = new byte[4 + ebdu.Length];
    unit[0] = 0x00;
    unit[1] = 0x00;
    unit[2] = 0x01;
    unit[3] = Vc1VideoReader.CodeSequenceHeader;
    ebdu.CopyTo(unit.AsSpan(4));
    return unit;
  }

  private static byte[] _BuildSampleStream(int width, int height) {
    using var ms = new MemoryStream();
    ms.Write(_BuildSequenceHeader(width, height, level: 2));
    // Entry point header (00 00 01 0E) with CODED_SIZE_FLAG = 0
    ms.Write([0x00, 0x00, 0x01, 0x0E, 0x00, 0x00, 0x80]);
    // Frame 0 (I-picture: PTYPE = 110 -> 0xC0) + 1 slice (00 00 01 0B)
    ms.Write([0x00, 0x00, 0x01, 0x0D, 0xC8, 0x11, 0x22, 0x33, 0x80]);
    ms.Write([0x00, 0x00, 0x01, 0x0B, 0x02, 0x44, 0x55, 0x80]);
    // Frame 1 (P-picture: PTYPE = 0 -> 0x00)
    ms.Write([0x00, 0x00, 0x01, 0x0D, 0x40, 0xAA, 0xBB, 0x80]);
    // End of sequence (00 00 01 0A)
    ms.Write([0x00, 0x00, 0x01, 0x0A]);
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void EmulationPrevention_RoundTripsExactly() {
    byte[] rbdu = [0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x02, 0x00, 0x00, 0x03, 0x00, 0x00, 0x04];
    var ebdu = Vc1VideoReader.InsertEmulationPrevention(rbdu);
    Assert.That(ebdu, Is.EqualTo(new byte[] {
      0x00, 0x00, 0x03, 0x00,
      0x00, 0x03, 0x01,
      0x00, 0x00, 0x03, 0x02,
      0x00, 0x00, 0x03, 0x03,
      0x00, 0x00, 0x04,
    }));
    Assert.That(Vc1VideoReader.RemoveEmulationPrevention(ebdu), Is.EqualTo(rbdu));
  }

  [Test]
  [Category("Unit")]
  public void AdvancedProfileStream_DemuxesMetadataSplitsFramesAndRemuxesIdentically() {
    var raw = _BuildSampleStream(320, 240);

    Assert.That(Vc1VideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.Vc1Video));

    var container = Vc1VideoContainer.FromBytes(raw);
    var streams = Vc1VideoContainer.Streams(container);
    var packets = Vc1VideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("WVC1")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });

    var remuxed = VideoIO.Mux<Vc1VideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndShortData_AreRejected() {
    var raw = _BuildSampleStream(64, 48);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);

    Assert.That(Vc1VideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Vc1VideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => Vc1VideoContainer.FromBytes([0x00, 0x00, 0x01, 0x0F]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeReadsSequenceHeaderDimensionsAndProfileIdentically() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("vc1-oracle");
    try {
      var raw = _BuildSampleStream(320, 240);
      // ffprobe reads what our muxer wrote, not the hand-built input.
      var demuxed = Vc1VideoContainer.FromBytes(raw);
      var muxed = VideoIO.Mux<Vc1VideoWriter>(Vc1VideoContainer.Streams(demuxed), Vc1VideoContainer.ReadPackets(demuxed).ToList());
      Assert.That(muxed, Is.EqualTo(raw));
      var path = Path.Combine(dir.FullName, "clip.vc1");
      File.WriteAllBytes(path, muxed);

      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _RunAllowError(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-show_packets", "-f", "vc1", path);
      var ffSizes = probeOut.Split('\n')
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..].Trim()))
        .ToList();
      // FFmpeg 8 hands the closing end-of-sequence start code (00 00 01 0A) out as a packet of its
      // own; FFmpeg 9 keeps it on the picture before it, as we do. Fold the older split so the
      // comparison holds against either version instead of against whichever the runner has.
      if (ffSizes.Count >= 2 && ffSizes[^1] == 4) {
        ffSizes[^2] += 4;
        ffSizes.RemoveAt(ffSizes.Count - 1);
      }
      var ourSizes = Vc1VideoContainer.ReadPackets(Vc1VideoContainer.FromBytes(raw)).Select(static p => p.Data.Length).ToList();
      Assert.Multiple(() => {
        Assert.That(probeOut, Does.Contain("codec_name=vc1"));
        Assert.That(probeOut, Does.Contain("profile=Advanced"));
        Assert.That(probeOut, Does.Contain("level=2"));
        Assert.That(probeOut, Does.Contain("width=320"));
        Assert.That(probeOut, Does.Contain("height=240"));
        Assert.That(ourSizes, Is.EqualTo(ffSizes));
      });
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static string _RunAllowError(string exe, params string[] args) {
    var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in args) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!;
    var stdout = p.StandardOutput.ReadToEnd();
    _ = p.StandardError.ReadToEnd();
    p.WaitForExit(30_000);
    return stdout;
  }
}
