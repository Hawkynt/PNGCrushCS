using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DiracVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DiracVideo;

[TestFixture]
public sealed class DiracVideoContainerTests {

  private static byte[] _EncodeDiracSeqHeader(int baseVideoFormat) {
    var bits = new System.Collections.Generic.List<int>();
    void WriteUint(int value) {
      var code = (uint)(value + 1);
      var top = 31;
      while (top > 0 && ((code >> top) & 1) == 0)
        --top;
      for (var i = top - 1; i >= 0; --i) {
        bits.Add(0); // continue bit
        bits.Add((int)((code >> i) & 1));
      }
      bits.Add(1); // stop bit
    }

    WriteUint(2); // version_major
    WriteUint(0); // version_minor
    WriteUint(3); // profile (VC-2 HQ)
    WriteUint(0); // level
    WriteUint(baseVideoFormat); // 8 = SD576i-50 (720x576, 25fps)
    bits.Add(0); // custom_dimensions_flag
    bits.Add(0); // custom_chroma_format_flag
    bits.Add(0); // custom_scan_format_flag
    bits.Add(0); // custom_frame_rate_flag
    while (bits.Count % 8 != 0)
      bits.Add(0);

    var bytes = new byte[bits.Count / 8];
    for (var i = 0; i < bits.Count; ++i)
      bytes[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));
    return bytes;
  }

  private static byte[] _BuildSyntheticDirac(int frames) {
    using var ms = new MemoryStream();
    Span<byte> hdr = stackalloc byte[13];

    var seqPayload = _EncodeDiracSeqHeader(8);
    var seqSize = (uint)(13 + seqPayload.Length);
    var picSize = 13u + 16u;

    for (var i = 0; i < frames; ++i) {
      // Sequence Header (0x00)
      BinaryPrimitives.WriteUInt32BigEndian(hdr[..4], DiracVideoReader.MagicBbcd);
      hdr[4] = DiracVideoReader.ParseCodeSequenceHeader;
      BinaryPrimitives.WriteUInt32BigEndian(hdr[5..9], seqSize);
      BinaryPrimitives.WriteUInt32BigEndian(hdr[9..13], 0u);
      ms.Write(hdr);
      ms.Write(seqPayload);

      // VC-2 HQ Intra Picture (0xE8)
      BinaryPrimitives.WriteUInt32BigEndian(hdr[..4], DiracVideoReader.MagicBbcd);
      hdr[4] = 0xE8;
      BinaryPrimitives.WriteUInt32BigEndian(hdr[5..9], picSize);
      BinaryPrimitives.WriteUInt32BigEndian(hdr[9..13], seqSize);
      ms.Write(hdr);
      ms.Write(new byte[16]);

      // End of Sequence (0x10)
      BinaryPrimitives.WriteUInt32BigEndian(hdr[..4], DiracVideoReader.MagicBbcd);
      hdr[4] = DiracVideoReader.ParseCodeEndOfSequence;
      BinaryPrimitives.WriteUInt32BigEndian(hdr[5..9], 13u);
      BinaryPrimitives.WriteUInt32BigEndian(hdr[9..13], picSize);
      ms.Write(hdr);
    }

    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void SyntheticDiracStream_ParsesOffsetChainAndRemuxesIdentically() {
    var raw = _BuildSyntheticDirac(3);

    Assert.That(DiracVideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.DiracVideo));

    var container = DiracVideoContainer.FromBytes(raw);
    var streams = DiracVideoContainer.Streams(container);
    var packets = DiracVideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("drac")));
      Assert.That(streams[0].Width, Is.EqualTo(720));
      Assert.That(streams[0].Height, Is.EqualTo(576));
      // Three pictures, each packet closing on one, and the last end-of-sequence unit on its own —
      // the units FFmpeg's dirac_parser.c hands out.
      Assert.That(packets, Has.Count.EqualTo(4));
      Assert.That(packets.Take(3).All(static p => p.IsKeyFrame), Is.True);
      Assert.That(packets[3].Data.Length, Is.EqualTo(13));
      Assert.That(packets[1].Data.Span[4], Is.EqualTo(DiracVideoReader.ParseCodeEndOfSequence));
    });

    var remuxed = VideoIO.Mux<DiracVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedParseOffsetAndZeroedHeader_AreDetected() {
    var raw = _BuildSyntheticDirac(2);
    var firstUnitLen = (int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(5));
    var secondUnitLen = (int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(firstUnitLen + 5));

    // Corrupt prev_parse_offset of the second parse unit (caught eagerly on open).
    var badSecondPrev = (byte[])raw.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(badSecondPrev.AsSpan(firstUnitLen + 9), 999u);
    Assert.That(() => DiracVideoContainer.FromBytes(badSecondPrev), Throws.TypeOf<InvalidDataException>());

    // Corrupt prev_parse_offset of the third parse unit (caught during packet walk).
    var badThirdPrev = (byte[])raw.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(badThirdPrev.AsSpan(firstUnitLen + secondUnitLen + 9), 777u);
    var c1 = DiracVideoContainer.FromBytes(badThirdPrev);
    Assert.That(() => DiracVideoContainer.ReadPackets(c1).ToList(), Throws.TypeOf<InvalidDataException>());

    // Corrupt next_parse_offset beyond EOF.
    var badNext = (byte[])raw.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(badNext.AsSpan(5), 0x00FFFFFFu);
    var c2 = DiracVideoContainer.FromBytes(badNext);
    Assert.That(() => DiracVideoContainer.ReadPackets(c2).ToList(), Throws.TypeOf<InvalidDataException>());

    // Zeroed first 16 bytes.
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);
    Assert.That(DiracVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => DiracVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegVc2DiracStream_DimensionsMatchFFprobeAndRemuxDecodesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("dirac-oracle");
    try {
      var drcPath = Path.Combine(dir.FullName, "clip.drc");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=25:duration=0.12",
        "-c:v", "vc2", "-pix_fmt", "yuv420p", "-f", "dirac", drcPath);

      var bytes = File.ReadAllBytes(drcPath);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.DiracVideo));

      var container = DiracVideoContainer.FromBytes(bytes);
      var streams = DiracVideoContainer.Streams(container);
      var packets = DiracVideoContainer.ReadPackets(container).ToList();

      Assert.Multiple(() => {
        Assert.That(streams[0].Width, Is.EqualTo(64));
        Assert.That(streams[0].Height, Is.EqualTo(48));
        Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
        Assert.That(packets, Has.Count.EqualTo(4));
        // FFmpeg's parser loses an end-of-sequence unit that another sequence follows (the next
        // sequence header's prev_parse_offset is zero, so the unit never joins the chain); here it
        // opens the next packet, so a remux keeps every byte.
        Assert.That(
          packets.Select(static (p, i) => p.Data.Length - (i > 0 && p.Data.Length > 13 && p.Data.Span[4] == DiracVideoReader.ParseCodeEndOfSequence ? 13 : 0)).ToList(),
          Is.EqualTo(_FfprobePacketSizes(drcPath)));
      });

      var remuxed = VideoIO.Mux<DiracVideoWriter>(streams, packets);
      Assert.That(remuxed, Is.EqualTo(bytes));

      var remuxPath = Path.Combine(dir.FullName, "remux.drc");
      File.WriteAllBytes(remuxPath, remuxed);
      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(remuxPath, 64, 48, 3);
      Assert.That(decodedOk, Is.True, detail);
    } finally {
      try { dir.Delete(recursive: true); } catch { /* ignore */ }
    }
  }

  private static List<int> _FfprobePacketSizes(string path) {
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    return _Run(ffprobe, "-hide_banner", "-loglevel", "error", "-show_packets", "-f", "dirac", path)
      .Split('\n')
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
