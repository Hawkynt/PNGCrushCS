using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.H264Video;
using FileFormat.H265Video;
using FileFormat.VvcVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.VvcVideo;

[TestFixture]
public sealed class VvcVideoContainerTests {

  private static byte[] _PackBits(List<int> bits) {
    while (bits.Count % 8 != 0)
      bits.Add(0);
    var bytes = new byte[bits.Count / 8];
    for (var i = 0; i < bits.Count; ++i)
      bytes[i >> 3] |= (byte)(bits[i] << (7 - (i & 7)));
    return bytes;
  }

  private static byte[] _BuildVvcNal(int nalType, byte[] rbsp) {
    var nal = new byte[6 + rbsp.Length];
    nal[3] = 0x01;
    nal[4] = 0x00;
    nal[5] = (byte)((nalType << 3) | 1);
    rbsp.CopyTo(nal.AsSpan(6));
    return nal;
  }

  private static byte[] _BuildVvcSpsNal(int width, int height, int bitDepth = 10) {
    var bits = new List<int>();
    void WriteBits(int val, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((val >> i) & 1);
    }

    void WriteUe(int val) {
      var code = val + 1;
      var len = 0;
      for (var t = code; t > 1; t >>= 1) ++len;
      for (var i = 0; i < len; ++i) bits.Add(0);
      WriteBits(code, len + 1);
    }

    // Complete conforming ITU-T H.266 clause 7.3.2.4 SPS RBSP (Main 10, 4:2:0, CTU 32).
    WriteBits(0, 4); WriteBits(0, 4); WriteBits(0, 3); WriteBits(1, 2); WriteBits(0, 2); WriteBits(1, 1);
    WriteBits(1, 7); WriteBits(0, 1); WriteBits(51, 8); WriteBits(1, 1); WriteBits(0, 1); WriteBits(0, 1);
    while (bits.Count % 8 != 0) bits.Add(0);
    WriteBits(0, 8); // ptl_num_sub_profiles
    WriteBits(0, 1); WriteBits(0, 1); // gdr, rpr
    WriteUe(width); WriteUe(height);
    WriteBits(0, 1); WriteBits(0, 1); // conformance_window, subpic_info
    WriteUe(bitDepth - 8);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 4); WriteBits(0, 1); WriteBits(0, 2); WriteBits(0, 2);
    WriteUe(0); WriteUe(0); WriteUe(0); WriteUe(0); WriteBits(0, 1); WriteUe(0); WriteUe(0); WriteBits(0, 1); WriteUe(0); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(1, 1); WriteUe(0); WriteUe(0); WriteUe(0); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(1, 1); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(1, 1);
    return _BuildVvcNal(VvcVideoReader.NalSps, _PackBits(bits));
  }

  private static byte[] _BuildVvcPpsNal(int width, int height) {
    var bits = new List<int>();
    void WriteBits(int val, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((val >> i) & 1);
    }

    void WriteUe(int val) {
      var code = val + 1;
      var len = 0;
      for (var t = code; t > 1; t >>= 1) ++len;
      for (var i = 0; i < len; ++i) bits.Add(0);
      WriteBits(code, len + 1);
    }

    WriteBits(0, 6); WriteBits(0, 4); WriteBits(0, 1); WriteUe(width); WriteUe(height);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(1, 1); WriteBits(0, 1); WriteBits(0, 1);
    WriteUe(0); WriteUe(0); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteUe(0);
    WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(1, 1);
    return _BuildVvcNal(VvcVideoReader.NalPps, _PackBits(bits));
  }

  private static byte[] _BuildVvcIdrSliceNal() {
    var bits = new List<int>();
    void WriteBits(int val, int count) {
      for (var i = count - 1; i >= 0; --i)
        bits.Add((val >> i) & 1);
    }

    WriteBits(1, 1); // sh_picture_header_in_slice_header_flag=1
    WriteBits(1, 1); WriteBits(0, 1); WriteBits(0, 1); WriteBits(0, 1); // gdr_or_irap=1, non_ref=0, gdr=0, inter=0
    WriteBits(1, 1); // ph_pps_id=ue(0)
    WriteBits(0, 4); // ph_poc_lsb=0
    WriteBits(0, 1); // sh_no_output_of_prior_pics=0
    WriteBits(1, 1); // sh_qp_delta=se(0)
    WriteBits(1, 1); // byte_alignment_bit_equal_to_one
    var header = _PackBits(bits);
    var rbsp = new byte[header.Length + 2];
    header.CopyTo(rbsp, 0);
    rbsp[^2] = 0x80;
    rbsp[^1] = 0x80;
    return _BuildVvcNal(VvcVideoReader.NalIdrWRadl, rbsp);
  }

  private static byte[] _BuildVvcSampleStream(int width, int height, int bitDepth = 10) {
    using var ms = new MemoryStream();
    var idr = _BuildVvcIdrSliceNal();
    // AU 0: AUD (20) + SPS (15) + PPS (16) + IDR_W_RADL (7)
    ms.Write(_BuildVvcNal(VvcVideoReader.NalAud, [0x88]));
    ms.Write(_BuildVvcSpsNal(width, height, bitDepth));
    ms.Write(_BuildVvcPpsNal(width, height));
    ms.Write(idr);
    // AU 1: AUD (20) + IDR_W_RADL (7)
    ms.Write(_BuildVvcNal(VvcVideoReader.NalAud, [0x88]));
    ms.Write(idr);
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void VvcAnnexBStream_ParsesSpsSplitsAccessUnitsAndRemuxesIdentically() {
    var raw = _BuildVvcSampleStream(64, 48, 10);

    Assert.That(VvcVideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.VvcVideo));

    var container = VvcVideoContainer.FromBytes(raw);
    var streams = VvcVideoContainer.Streams(container);
    var packets = VvcVideoContainer.ReadPackets(container).ToList();
    var meta = VvcVideoContainer.Metadata(container);

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("vvc1")));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "bit_depth").Text, Is.EqualTo("10"));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.True);
    });

    var remuxed = VideoIO.Mux<VvcVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void H264AndH265AndZeroedHeader_AreNotClaimedByVvc() {
    byte[] h264 = [0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1E, 0x8D, 0x84, 0x05, 0x81];
    byte[] h265 = [0x00, 0x00, 0x00, 0x01, 0x40, 0x01, 0x0C, 0x01, 0xFF, 0xFF, 0x01, 0x60];

    Assert.That(VvcVideoContainer.MatchesSignature(h264), Is.Null);
    Assert.That(VvcVideoContainer.MatchesSignature(h265), Is.Null);
    Assert.That(H264VideoContainer.MatchesSignature(h264), Is.True);
    Assert.That(H265VideoContainer.MatchesSignature(h265), Is.True);

    var raw = _BuildVvcSampleStream(64, 48);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);
    Assert.That(VvcVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => VvcVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeVvcDemuxer_ReadsAccessUnitsIdentically() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("vvc-oracle");
    try {
      var raw = _BuildVvcSampleStream(64, 48, 10);
      // ffprobe reads what our muxer wrote, not the hand-built input.
      var demuxed = VvcVideoContainer.FromBytes(raw);
      var muxed = VideoIO.Mux<VvcVideoWriter>(VvcVideoContainer.Streams(demuxed), VvcVideoContainer.ReadPackets(demuxed).ToList());
      Assert.That(muxed, Is.EqualTo(raw));
      var path = Path.Combine(dir.FullName, "clip.vvc");
      File.WriteAllBytes(path, muxed);

      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _RunAllowError(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-show_packets", "-f", "vvc", path);
      var ffSizes = probeOut.Split('\n')
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..].Trim()))
        .ToList();
      var ourSizes = VvcVideoContainer.ReadPackets(VvcVideoContainer.FromBytes(raw)).Select(static p => p.Data.Length).ToList();
      Assert.Multiple(() => {
        Assert.That(probeOut, Does.Contain("codec_name=vvc"));
        Assert.That(probeOut, Does.Contain("width=64"));
        Assert.That(probeOut, Does.Contain("height=48"));
        Assert.That(probeOut, Does.Contain("pix_fmt=yuv420p10le"));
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
