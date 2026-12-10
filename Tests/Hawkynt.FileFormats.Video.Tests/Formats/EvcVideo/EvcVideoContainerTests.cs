using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.EvcVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.EvcVideo;

[TestFixture]
public sealed class EvcVideoContainerTests {

  private sealed class BitWriter {
    private readonly List<int> _bits = [];
    public void Put(int value, int count) {
      for (var i = count - 1; i >= 0; --i)
        this._bits.Add((value >> i) & 1);
    }

    public void PutUe(uint value) {
      var codeNum = value + 1;
      var len = 0;
      for (var t = codeNum; t > 1; t >>= 1) ++len;
      this.Put(0, len);
      this.Put((int)codeNum, len + 1);
    }

    public byte[] ToBytes() {
      while (this._bits.Count % 8 != 0) this._bits.Add(0);
      var bytes = new byte[this._bits.Count / 8];
      for (var i = 0; i < bytes.Length; ++i) {
        byte b = 0;
        for (var j = 0; j < 8; ++j) b = (byte)((b << 1) | this._bits[i * 8 + j]);
        bytes[i] = b;
      }

      return bytes;
    }
  }

  private static byte[] _MakeNal(int nalType, byte[] payload) {
    var nalLen = 2 + payload.Length;
    var buf = new byte[4 + nalLen];
    BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)nalLen);
    buf[4] = (byte)(((nalType + 1) << 1) & 0x7E);
    buf[5] = 0x00;
    payload.CopyTo(buf, 6);
    return buf;
  }

  private static byte[] _BuildEvcStream(int width, int height, byte profileIdc = 0, int bitDepthMinus8 = 0) {
    var sps = new BitWriter();
    sps.PutUe(0);                 // sps_seq_parameter_set_id
    sps.Put(profileIdc, 8);       // profile_idc (0=Baseline, 1=Main)
    sps.Put(30, 8);               // level_idc
    sps.Put(0, 32);               // toolset_idc_h
    sps.Put(0, 32);               // toolset_idc_l
    sps.PutUe(1);                 // chroma_format_idc = 4:2:0
    sps.PutUe((uint)width);       // pic_width_in_luma_samples
    sps.PutUe((uint)height);      // pic_height_in_luma_samples
    sps.PutUe((uint)bitDepthMinus8);
    sps.PutUe((uint)bitDepthMinus8);
    for (var i = 0; i < 13; ++i) sps.Put(0, 1); // tool flags
    sps.PutUe(0);                 // log2_sub_gop_length
    sps.PutUe(0);                 // log2_ref_pic_gap_length
    sps.PutUe(1);                 // max_num_tid0_ref_pics
    sps.Put(0, 1);                // picture_cropping_flag
    sps.Put(0, 1);                // chroma_qp_table_present_flag
    sps.Put(0, 1);                // vui_parameters_present_flag
    sps.Put(1, 1);                // rbsp_stop_one_bit

    var pps = new BitWriter();
    pps.PutUe(0); pps.PutUe(0); pps.PutUe(0); pps.PutUe(0); pps.PutUe(0);
    pps.Put(0, 1); pps.Put(1, 1); pps.PutUe(0);
    pps.Put(0, 1); pps.Put(0, 1); pps.Put(0, 1); pps.Put(0, 1); pps.Put(0, 1);
    pps.Put(1, 1);

    var idr = new BitWriter();
    idr.PutUe(0); idr.PutUe(2); idr.Put(0, 1); idr.Put(0, 24);

    var nonIdr = new BitWriter();
    nonIdr.PutUe(0); nonIdr.PutUe(1); nonIdr.Put(0, 24);

    using var ms = new MemoryStream();
    ms.Write(_MakeNal(EvcVideoReader.NalSps, sps.ToBytes()));
    ms.Write(_MakeNal(EvcVideoReader.NalPps, pps.ToBytes()));
    ms.Write(_MakeNal(EvcVideoReader.NalIdr, idr.ToBytes()));
    ms.Write(_MakeNal(EvcVideoReader.NalNonIdr, nonIdr.ToBytes()));
    return ms.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void EvcBaselineAndMain_ParseSpsSplitAccessUnitsAndRemuxBitExact() {
    var baseline = _BuildEvcStream(64, 48, profileIdc: 0, bitDepthMinus8: 0);
    Assert.That(EvcVideoContainer.MatchesSignature(baseline), Is.True);
    Assert.That(VideoFormatRegistry.Detect(baseline), Is.EqualTo(VideoFormat.EvcVideo));

    var container = EvcVideoContainer.FromBytes(baseline);
    var streams = EvcVideoContainer.Streams(container);
    var packets = EvcVideoContainer.ReadPackets(container).ToList();
    var meta = EvcVideoContainer.Metadata(container);

    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("evc1")));
      Assert.That(streams[0].CodecId, Is.EqualTo("evc"));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(8));
      Assert.That(meta.TextEntries.First(static e => e.Keyword == "profile").Text, Is.EqualTo("Baseline"));
      Assert.That(packets, Has.Count.EqualTo(2));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
    });

    Assert.That(VideoIO.Mux<EvcVideoWriter>(streams, packets), Is.EqualTo(baseline));

    var main10 = _BuildEvcStream(128, 96, profileIdc: 1, bitDepthMinus8: 2);
    var cMain = EvcVideoContainer.FromBytes(main10);
    Assert.Multiple(() => {
      Assert.That(EvcVideoContainer.Streams(cMain)[0].Width, Is.EqualTo(128));
      Assert.That(EvcVideoContainer.Streams(cMain)[0].Height, Is.EqualTo(96));
      Assert.That(EvcVideoContainer.Streams(cMain)[0].BitsPerPixel, Is.EqualTo(10));
      Assert.That(EvcVideoContainer.Metadata(cMain).TextEntries.First(static e => e.Keyword == "profile").Text, Is.EqualTo("Main"));
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedAndTruncatedLengthPrefixes_AreRejected() {
    var zeroed = new byte[64];
    Assert.That(EvcVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => EvcVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    var valid = _BuildEvcStream(64, 48);
    var truncated = valid[..^3];
    Assert.That(() => EvcVideoContainer.FromBytes(truncated), Throws.TypeOf<InvalidDataException>());

    // Huge NAL size prefix must fail cleanly without allocating.
    byte[] huge = [0x7F, 0xFF, 0xFF, 0xFF, 0x32, 0x00, 0x00, 0x00];
    Assert.That(EvcVideoContainer.MatchesSignature(huge), Is.Null);
    Assert.That(() => EvcVideoContainer.FromBytes(huge), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeEvc_AutoDetectsAndMatchesWidthHeightAndPackets() {
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("ffprobe binary not found alongside ffmpeg.");

    var data = _BuildEvcStream(64, 48, profileIdc: 0);
    var container = EvcVideoContainer.FromBytes(data);
    var remuxed = VideoIO.Mux<EvcVideoWriter>(EvcVideoContainer.Streams(container), EvcVideoContainer.ReadPackets(container));
    var ourPackets = EvcVideoContainer.ReadPackets(container).ToList();

    var dir = Directory.CreateTempSubdirectory("evc-oracle");
    try {
      var path = Path.Combine(dir.FullName, "clip.evc");
      File.WriteAllBytes(path, remuxed);
      var stdout = _Run(ffprobe, "-hide_banner", "-v", "error", "-show_format", "-show_streams", "-show_packets", path);

      Assert.That(stdout, Does.Contain("format_name=evc"));
      Assert.That(stdout, Does.Contain("codec_name=evc"));
      Assert.That(stdout, Does.Contain("width=64"));
      Assert.That(stdout, Does.Contain("height=48"));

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
