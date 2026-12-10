using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Vc1Rcv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vc1Rcv;

[TestFixture]
public sealed class Vc1RcvContainerTests {

  private static RawImage _Solid(int width, int height, byte r, byte g, byte b) {
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < rgb.Length; i += 3) {
      rgb[i] = r;
      rgb[i + 1] = g;
      rgb[i + 2] = b;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static (byte[] RcvBytes, List<CodedPacket> Packets, MediaStreamInfo Stream) _EncodeRcv(int width, int height, int frames) {
    var requested = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("WMV3"),
      Width = width,
      Height = height,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    };
    var encoder = Vc1VideoEncoder.Create(requested);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i)
      if (encoder.TryEncode(_Solid(width, height, (byte)(40 + i * 50), (byte)(120 + i * 20), (byte)(200 - i * 30)), i, out var pkt))
        packets.Add(pkt);
    packets.AddRange(encoder.Flush());
    var stream = encoder.DescribeStream();
    var rcv = VideoIO.Mux<Vc1RcvWriter>([stream], packets);
    return (rcv, packets, stream);
  }

  [Test]
  [Category("Unit")]
  public void RcvV2RoundTrip_PreservesHeaderFrameCountTimestampsAndDecodes() {
    var (rcv, encodedPackets, _) = _EncodeRcv(64, 48, 3);

    Assert.That(Vc1RcvContainer.MatchesSignature(rcv), Is.True);
    Assert.That(VideoFormatRegistry.Detect(rcv), Is.EqualTo(VideoFormat.Vc1Rcv));

    var container = Vc1RcvContainer.FromBytes(rcv);
    var streams = Vc1RcvContainer.Streams(container);
    var packets = Vc1RcvContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(container.IsVersion2, Is.True);
      Assert.That(container.DeclaredFrameCount, Is.EqualTo(encodedPackets.Count));
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Width, Is.EqualTo(64));
      Assert.That(streams[0].Height, Is.EqualTo(48));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("WMV3")));
      Assert.That(streams[0].CodecPrivateData.Length, Is.EqualTo(4));
      Assert.That(packets, Has.Count.EqualTo(encodedPackets.Count));
      Assert.That(packets[0].IsKeyFrame, Is.True);
    });

    for (var i = 0; i < packets.Count; ++i)
      Assert.That(packets[i].Data.ToArray(), Is.EqualTo(encodedPackets[i].Data.ToArray()), $"frame {i}");

    var remuxed = VideoIO.Mux<Vc1RcvWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(rcv));

    var decoded = VideoFormatRegistry.DecodeFrames(remuxed).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void RcvV1Format_DemuxesAndDecodesWithRegistryVc1Decoder() {
    var (_, encodedPackets, _) = _EncodeRcv(64, 48, 2);

    // Build a 20-byte RCV v1 header (marker 0x85, no STRUCT_B, no per-frame timestamps).
    using var ms = new MemoryStream();
    Span<byte> hdr = stackalloc byte[20];
    hdr[0] = (byte)encodedPackets.Count;
    hdr[1] = 0;
    hdr[2] = 0;
    hdr[3] = Vc1RcvReader.MarkerV1;
    BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..8], 4u);
    new byte[] { 0x40, 0x01, 0x00, 0x1D }.CopyTo(hdr[8..12]);
    BinaryPrimitives.WriteUInt32LittleEndian(hdr[12..16], 48u); // height first (STRUCT_A)
    BinaryPrimitives.WriteUInt32LittleEndian(hdr[16..20], 64u); // width second (STRUCT_A)
    ms.Write(hdr);

    Span<byte> lenBuf = stackalloc byte[4];
    foreach (var pkt in encodedPackets) {
      BinaryPrimitives.WriteUInt32LittleEndian(lenBuf, (uint)pkt.Data.Length);
      ms.Write(lenBuf);
      ms.Write(pkt.Data.Span);
    }

    var v1Bytes = ms.ToArray();
    Assert.That(Vc1RcvContainer.MatchesSignature(v1Bytes), Is.True);

    var container = Vc1RcvContainer.FromBytes(v1Bytes);
    Assert.That(container.IsVersion2, Is.False);
    var packets = Vc1RcvContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(2));

    var decoded = VideoFormatRegistry.DecodeFrames(v1Bytes).ToList();
    Assert.That(decoded, Has.Count.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedFrame_AreRejected() {
    var (rcv, _, _) = _EncodeRcv(64, 48, 2);
    var zeroed = (byte[])rcv.Clone();
    Array.Clear(zeroed, 0, 16);

    Assert.That(Vc1RcvContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => Vc1RcvContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    var truncated = rcv[..^3];
    var c = Vc1RcvContainer.FromBytes(truncated);
    Assert.That(() => Vc1RcvContainer.ReadPackets(c).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegReadsAndDecodesOurRcvStreamAndMatchesOurDecoder() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("rcv-oracle");
    try {
      var (rcv, _, _) = _EncodeRcv(64, 48, 3);
      var rcvPath = Path.Combine(dir.FullName, "clip.rcv");
      File.WriteAllBytes(rcvPath, rcv);

      var (decodedOk, detail) = FFmpegOracle.TryDecodeFrameCount(rcvPath, 64, 48, 3);
      Assert.That(decodedOk, Is.True, detail);

      // Verify ffprobe sees exact dimensions, wmv3 codec, and packet sizes.
      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _Run(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-show_packets", "-f", "vc1test", rcvPath);
      Assert.That(probeOut, Does.Contain("codec_name=wmv3"));
      Assert.That(probeOut, Does.Contain("width=64"));
      Assert.That(probeOut, Does.Contain("height=48"));

      var ffSizes = probeOut.Split('\n')
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..].Trim()))
        .ToList();
      var ourSizes = Vc1RcvContainer.ReadPackets(Vc1RcvContainer.FromBytes(rcv)).Select(static p => p.Data.Length).ToList();
      Assert.That(ourSizes, Is.EqualTo(ffSizes));

      // Verify FFmpeg remux via -f vc1test round-trips identically through our demuxer.
      var ffRemuxPath = Path.Combine(dir.FullName, "ff_remux.rcv");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "vc1test", "-i", rcvPath, "-c:v", "copy", "-f", "vc1test", ffRemuxPath);
      var ffRcvBytes = File.ReadAllBytes(ffRemuxPath);
      var ffContainer = Vc1RcvContainer.FromBytes(ffRcvBytes);
      var ffRemuxPackets = Vc1RcvContainer.ReadPackets(ffContainer).Select(static p => p.Data.ToArray()).ToList();
      var origPackets = Vc1RcvContainer.ReadPackets(Vc1RcvContainer.FromBytes(rcv)).Select(static p => p.Data.ToArray()).ToList();
      Assert.That(ffRemuxPackets.Count, Is.EqualTo(origPackets.Count));
      for (var i = 0; i < origPackets.Count; ++i)
        Assert.That(ffRemuxPackets[i], Is.EqualTo(origPackets[i]));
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
