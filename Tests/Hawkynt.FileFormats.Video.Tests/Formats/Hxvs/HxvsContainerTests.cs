using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hxvs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hxvs;

[TestFixture]
public sealed class HxvsContainerTests {

  [TestCase("HXVS", "avc1")]
  [TestCase("HXVT", "hvc1")]
  [Category("Unit")]
  public void CameraRecordsExposeStreamsAndPreservePayloads(string magic, string codec) {
    var data = _Recording(magic, writer => {
      _Record(writer, "HXVF", 100, 1, [0, 0, 0, 1, 0x67]);
      _Record(writer, "HXAF", 105, 0, [0, 0, 1, 0xFA, 0xD5, 0x55]);
      _Record(writer, "HXVF", 100, 0, [0, 0, 0, 1, 0x65]);
      _Record(writer, "HXVF", 140, 0, [0, 0, 1, 0x41]);
    });

    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Hxvs));
    var container = HxvsContainer.FromBytes(data);
    var streams = HxvsContainer.Streams(container);
    var packets = HxvsContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(codec)));
      Assert.That(streams[0].Width, Is.EqualTo(640));
      Assert.That(streams[0].Height, Is.EqualTo(480));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("alaw")));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets, Has.Length.EqualTo(3));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 1, 0x67, 0, 0, 0, 1, 0x65 }));
      Assert.That(packets[0].Fragments, Is.EqualTo(new[] { 0, 5 }));
      Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(100L));
      Assert.That(packets[0].DecodeTimestamp, Is.Null);
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0xD5, 0x55 }));
      Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(105L));
      Assert.That(packets[2].IsKeyFrame, Is.False);
      Assert.That(HxvsContainer.ReadRecords(container).Count(), Is.EqualTo(4));
      Assert.That(HxvsContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 0xD5, 0x55 }));
      Assert.That(HxvsContainer.ReadPackets(container, 99), Is.Empty);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Hxvs)!.Mux, Is.Null);
    });
  }

  [TestCase("valid")]
  [TestCase("offset")]
  [TestCase("length")]
  [TestCase("timestamp")]
  [Category("Unit")]
  public void IndexSeeksToFirstRecordAndDamagedIndexFallsBack(string damage) {
    var second = 0;
    var data = _Recording("HXVS", writer => {
      _Record(writer, "HXVF", 100, 1, [0, 0, 1, 0x67]);
      _Record(writer, "HXVF", 100, 1, [0, 0, 1, 0x65]);
      second = (int)writer.BaseStream.Position;
      _Record(writer, "HXVF", 300, 1, [0, 0, 1, 0x65]);
      writer.Write("HXFI"u8);
      writer.Write(damage == "length" ? uint.MaxValue : 200000u);
      writer.Write(240u);
      writer.Write(0u);
      writer.Write(damage == "offset" ? uint.MaxValue : 16u);
      writer.Write(0u);
      writer.Write(36u);
      writer.Write(0u);
      writer.Write((uint)second);
      writer.Write(damage == "timestamp" ? 201u : 200u);
      writer.Write(new byte[200000 - 24]);
    });

    var container = HxvsContainer.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(HxvsContainer.Seek(container, 100), Is.EqualTo(16));
      Assert.That(HxvsContainer.Seek(container, 299), Is.EqualTo(16));
      Assert.That(HxvsContainer.Seek(container, 300), Is.EqualTo(second));
      Assert.That(HxvsContainer.ReadPacketsFrom(container, 300).Single().PresentationTimestamp, Is.EqualTo(300L));
      Assert.That(HxvsContainer.Metadata(container).Duration, Is.EqualTo(damage == "valid" ? TimeSpan.FromMilliseconds(240) : (TimeSpan?)null));
      Assert.That(HxvsContainer.Streams(container), Has.Count.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordingResynchronizesWithoutAllocatingDeclaredSize() {
    var data = _Recording("HXVS", writer => {
      _Record(writer, "HXVF", 1, 1, [0, 0, 1, 0x65]);
      writer.Write(new byte[4096]);
      writer.Write("HXVF"u8);
      writer.Write(uint.MaxValue);
      writer.Write(2u);
      writer.Write(0u);
      _Record(writer, "HXVF", 3, 0, [0, 0, 1, 0x41]);
      writer.Write("HXAF"u8);
      writer.Write(400u);
      writer.Write(4u);
      writer.Write(0u);
    });
    var container = HxvsContainer.FromBytes(data);
    Assert.That(HxvsContainer.ReadPackets(container).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1, 3 }));
    Assert.That(HxvsContainer.MatchesSignature(new byte[64]), Is.Not.True);
    Assert.That(() => HxvsContainer.FromBytes(new byte[64]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Oracle")]
  public void FFmpegDemuxesConstructedCameraRecordsWithIdenticalPayloads() {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("avc1"),
      Width = 32,
      Height = 32,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    if (encoder.TryEncode(new RawImage {
      Width = 32, Height = 32, Format = PixelFormat.Rgb24, PixelData = new byte[32 * 32 * 3],
    }, 0, out var packet))
      packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var annexB = VideoFormatRegistry.Mux(VideoFormat.H264Video, [encoder.DescribeStream()], packets);
    var sound = new byte[] { 0xD5, 0x55, 0xD4, 0x54 };
    var data = _Recording("HXVS", writer => {
      // The elementary writer produces Annex B. Each camera record holds one NAL unit.
      var starts = new List<int>();
      for (var i = 0; i <= annexB.Length - 3; ++i)
        if (annexB.AsSpan(i).StartsWith(new byte[] { 0, 0, 0, 1 })) {
          starts.Add(i);
          i += 3;
        } else if (annexB.AsSpan(i).StartsWith(new byte[] { 0, 0, 1 })) {
          starts.Add(i);
          i += 2;
        }
      starts.Add(annexB.Length);
      for (var i = 0; i + 1 < starts.Count; ++i)
        _Record(writer, "HXVF", 100, 1, annexB[starts[i]..starts[i + 1]]);
      _Record(writer, "HXAF", 100, 0, [0, 0, 1, 0xFA, .. sound]);
    }, 32, 32);

    var managed = HxvsContainer.ReadPackets(HxvsContainer.FromBytes(data)).ToArray();
    Assert.That(managed.Single(p => p.StreamIndex == 0).Data.ToArray(), Is.EqualTo(annexB));
    Assert.That(managed.Single(p => p.StreamIndex == 1).Data.ToArray(), Is.EqualTo(sound));

    var dir = Directory.CreateTempSubdirectory("hxvs-oracle");
    try {
      var input = Path.Combine(dir.FullName, "clip.264");
      var video = Path.Combine(dir.FullName, "video.h264");
      var audio = Path.Combine(dir.FullName, "audio.alaw");
      File.WriteAllBytes(input, data);
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardError = true,
        UseShellExecute = false,
      };
      foreach (var arg in new[] {
        "-hide_banner", "-loglevel", "error", "-f", "hxvs", "-i", input,
        "-map", "0:v:0", "-c", "copy", "-f", "h264", video,
        "-map", "0:a:0", "-c", "copy", "-f", "alaw", audio,
      })
        start.ArgumentList.Add(arg);
      using var process = Process.Start(start)!;
      var diagnostics = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg HXVS demux timed out.");
      }

      if (diagnostics.Result.Contains("Unknown input format", StringComparison.OrdinalIgnoreCase))
        Assert.Inconclusive("This FFmpeg build has no HXVS demuxer.");
      Assert.That(process.ExitCode, Is.Zero, diagnostics.Result);
      Assert.That(File.ReadAllBytes(video), Is.EqualTo(annexB));
      Assert.That(File.ReadAllBytes(audio), Is.EqualTo(sound));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Unit")]
  public void CameraSignatureDoesNotClaimRawAnnexBOrRenamedText() {
    var rawAvc = new byte[] { 0, 0, 0, 1, 0x67, 0x42, 0, 0x1E };
    var rawHevc = new byte[] { 0, 0, 0, 1, 0x40, 0x01, 0x0C, 0x01 };
    Assert.Multiple(() => {
      Assert.That(HxvsContainer.MatchesSignature(rawAvc), Is.False);
      Assert.That(HxvsContainer.MatchesSignature(rawHevc), Is.False);
      Assert.That(VideoFormatRegistry.Detect(rawAvc), Is.EqualTo(VideoFormat.H264Video));
      Assert.That(VideoFormatRegistry.Detect(rawHevc), Is.EqualTo(VideoFormat.H265Video));
      Assert.That(VideoFormatRegistry.Detect("This file is not a camera recording."u8.ToArray()), Is.Not.EqualTo(VideoFormat.Hxvs));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordingsAreReadOrRefusedCleanly() {
    var data = _Recording("HXVS", writer => {
      _Record(writer, "HXVF", 100, 1, [0, 0, 0, 1, 0x67, 0x42]);
      _Record(writer, "HXAF", 105, 0, [0, 0, 1, 0xFA, 0xD5, 0x55]);
      _Record(writer, "HXVF", 140, 0, [0, 0, 1, 0x41, 0x9A]);
    });
    MalformedInputProbe.Run(data, static bytes => {
      var container = HxvsContainer.FromBytes(bytes);
      _ = HxvsContainer.Streams(container);
      foreach (var packet in HxvsContainer.ReadPackets(container))
        _ = packet.Data.Length;
    });
  }

  [Test]
  [Category("Unit")]
  public void HxvsIsReadOnlyAndMuxingIsRefusedByName() {
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Hxvs)!.SupportsWrite, Is.False);
    Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Hxvs, [], []),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("Hxvs"));
  }

  private static byte[] _Recording(string magic, Action<BinaryWriter> records, uint width = 640, uint height = 480) {
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write(System.Text.Encoding.ASCII.GetBytes(magic));
    writer.Write(width);
    writer.Write(height);
    writer.Write(0u);
    records(writer);
    return stream.ToArray();
  }

  private static void _Record(BinaryWriter writer, string tag, uint pts, uint flags, byte[] payload) {
    writer.Write(System.Text.Encoding.ASCII.GetBytes(tag));
    writer.Write((uint)payload.Length);
    writer.Write(pts);
    writer.Write(flags);
    writer.Write(payload);
  }
}
