using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.ApvVideo;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.ApvVideo;

[TestFixture]
public sealed class ApvVideoContainerTests {

  private static byte[] _BuildAccessUnitPayload(int width, int height, byte profileIdc = 33, byte bitDepth = 10, bool includeMetadata = false) {
    using var ms = new MemoryStream();
    Span<byte> buf4 = stackalloc byte[4];

    // AU signature "aPv1"
    BinaryPrimitives.WriteUInt32BigEndian(buf4, ApvVideoReader.SignatureApv1);
    ms.Write(buf4);

    // Primary Frame PBU (pbu_type=1, group_id=0, reserved=0) + 12-byte frame_info + 16-byte dummy tile body
    var body = new byte[28];
    body[0] = profileIdc;
    body[1] = 30; // level_idc
    body[2] = 0; // band_idc=0, reserved=0
    body[3] = (byte)(width >> 16);
    body[4] = (byte)(width >> 8);
    body[5] = (byte)width;
    body[6] = (byte)(height >> 16);
    body[7] = (byte)(height >> 8);
    body[8] = (byte)height;
    body[9] = (byte)((2 << 4) | ((bitDepth - 8) & 0x0F)); // 4:2:2 + bit_depth_minus8
    body[10] = 0; // capture_time_distance
    body[11] = 0; // reserved_zero_8bits

    BinaryPrimitives.WriteUInt32BigEndian(buf4, (uint)(4 + body.Length));
    ms.Write(buf4);
    ms.Write([ApvVideoReader.PbuPrimaryFrame, 0x00, 0x00, 0x00]);
    ms.Write(body);

    if (includeMetadata) {
      byte[] metaPayload = [0x01, 0x02, 0x03, 0x04];
      BinaryPrimitives.WriteUInt32BigEndian(buf4, (uint)(4 + metaPayload.Length));
      ms.Write(buf4);
      ms.Write([ApvVideoReader.PbuMetadata, 0x00, 0x00, 0x00]);
      ms.Write(metaPayload);
    }

    return ms.ToArray();
  }

  private static byte[] _BuildApvFile(int accessUnits, int width = 64, int height = 48) {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("apv1") };
    var packets = Enumerable.Range(0, accessUnits)
      .Select(i => new CodedPacket(0, _BuildAccessUnitPayload(width, height, includeMetadata: i == 0), i, i, IsKeyFrame: true))
      .ToList();
    return VideoIO.Mux<ApvVideoWriter>([stream], packets);
  }

  [Test]
  [Category("Unit")]
  public void ApvRawStream_ParsesFrameInfoSplitsAccessUnitsAndRemuxesIdentically() {
    var raw = _BuildApvFile(3, 1920, 1080);

    Assert.That(ApvVideoContainer.MatchesSignature(raw), Is.True);
    Assert.That(VideoFormatRegistry.Detect(raw), Is.EqualTo(VideoFormat.ApvVideo));

    var container = ApvVideoContainer.FromBytes(raw);
    var streams = ApvVideoContainer.Streams(container);
    var packets = ApvVideoContainer.ReadPackets(container).ToList();
    var meta = ApvVideoContainer.Metadata(container);

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("apv1")));
      Assert.That(streams[0].Width, Is.EqualTo(1920));
      Assert.That(streams[0].Height, Is.EqualTo(1080));
      Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "profile_idc").Text, Is.EqualTo("33"));
      Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "bit_depth").Text, Is.EqualTo("10"));
      Assert.That(packets, Has.Count.EqualTo(3));
      Assert.That(packets.All(static p => p.IsKeyFrame), Is.True);
    });

    var remuxed = VideoIO.Mux<ApvVideoWriter>(streams, packets);
    Assert.That(remuxed, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void Apac3ImageDataZeroedHeaderAndCorruptAuSize_AreRejected() {
    // Apac3 .apv image (7680 bytes of raw Atari Graphics 9+11 pixel data, no "aPv1" magic).
    var apac3 = new byte[7680];
    for (var i = 0; i < apac3.Length; ++i)
      apac3[i] = (byte)(i * 7 + 13);

    Assert.That(ApvVideoContainer.MatchesSignature(apac3), Is.Null);
    Assert.That(() => ApvVideoContainer.FromBytes(apac3), Throws.TypeOf<InvalidDataException>());

    var raw = _BuildApvFile(2);
    var zeroed = (byte[])raw.Clone();
    Array.Clear(zeroed, 0, 16);
    Assert.That(ApvVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => ApvVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());

    // Truncated second AU.
    var truncated = raw[..^5];
    var c = ApvVideoContainer.FromBytes(truncated);
    Assert.That(() => ApvVideoContainer.ReadPackets(c).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeApvDemuxer_AuPacketSizesMatchExactly() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("apv-oracle");
    try {
      var raw = _BuildApvFile(3, 64, 48);
      var path = Path.Combine(dir.FullName, "clip.apv");
      File.WriteAllBytes(path, raw);

      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _RunAllowError(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-show_packets", "-f", "apv", path);
      Assert.That(probeOut, Does.Contain("codec_name=apv"));

      var ffSizes = probeOut.Split('\n')
        .Where(static l => l.StartsWith("size=", StringComparison.Ordinal))
        .Select(static l => int.Parse(l["size=".Length..].Trim()))
        .ToList();
      var ourSizes = ApvVideoContainer.ReadPackets(ApvVideoContainer.FromBytes(raw)).Select(static p => p.Data.Length).ToList();
      Assert.That(ourSizes, Is.EqualTo(ffSizes));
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
