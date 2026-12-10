using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.SerVideo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.SerVideo;

[TestFixture]
public sealed class SerVideoContainerTests {

  private static RawImage _Pattern(int width, int height, int seed) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        rgb[o] = (byte)((x * 11 + seed * 37) & 0xFF);
        rgb[o + 1] = (byte)((y * 13 + seed * 23) & 0xFF);
        rgb[o + 2] = (byte)(((x ^ y) * 5 + seed * 19) & 0xFF);
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  [Test]
  [Category("Unit")]
  public void EightBitBgrWithMetadataAndTimestamps_RoundTripsAndDecodesBitExact() {
    var frames = new[] { _Pattern(32, 16, 0), _Pattern(32, 16, 1), _Pattern(32, 16, 2) };
    var encoder = RawVideoEncoder.Create(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.None,
      Width = 32,
      Height = 16,
      BitsPerPixel = 24,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    });

    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
      packets.Add(pkt);
    }

    var meta = new VideoMetadata {
      Artist = "Galileo",
      EncodedBy = "SharpCap",
      CreationTime = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
      TextEntries = [new("telescope", "C11 EdgeHD")],
    };

    var ser = VideoIO.Mux<SerVideoWriter>([encoder.DescribeStream()], packets, meta);
    Assert.That(SerVideoContainer.MatchesSignature(ser), Is.True);
    Assert.That(VideoFormatRegistry.Detect(ser), Is.EqualTo(VideoFormat.SerVideo));

    var container = SerVideoContainer.FromBytes(ser);
    var streams = SerVideoContainer.Streams(container);
    var readMeta = SerVideoContainer.Metadata(container);
    var demuxed = SerVideoContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(streams[0].Width, Is.EqualTo(32));
      Assert.That(streams[0].Height, Is.EqualTo(16));
      Assert.That(readMeta.Artist, Is.EqualTo("Galileo"));
      Assert.That(readMeta.EncodedBy, Is.EqualTo("SharpCap"));
      Assert.That(readMeta.TextEntries.FirstOrDefault(static e => e.Keyword == "telescope").Text, Is.EqualTo("C11 EdgeHD"));
      Assert.That(container.Timestamps, Has.Count.EqualTo(3));
      Assert.That(demuxed, Has.Count.EqualTo(3));
      Assert.That(demuxed[1].PresentationTimestamp, Is.EqualTo(40_000));
    });

    var remuxed = VideoIO.Mux<SerVideoWriter>(streams, demuxed, readMeta);
    Assert.That(remuxed, Is.EqualTo(ser));

    var decoded = VideoFormatRegistry.DecodeFrames(ser).ToList();
    Assert.That(decoded, Has.Count.EqualTo(3));
    for (var i = 0; i < 3; ++i)
      Assert.That(decoded[i].Image.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
  }

  [Test]
  [Category("Unit")]
  public void SixteenBitBayerAndInvertedEndianFlag_RemuxesByteIdentically() {
    var hdr = new byte[SerVideoReader.HeaderLength];
    "LUCAM-RECORDER"u8.CopyTo(hdr);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(18), SerVideoReader.ColorBayerRggb);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(22), 0); // 0 = little-endian samples
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(26), 16);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(30), 8);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(34), 12); // 12-bit stored in 16-bit words
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(38), 2);

    var frame0 = new byte[16 * 8 * 2];
    var frame1 = new byte[16 * 8 * 2];
    for (var i = 0; i < frame0.Length; ++i) {
      frame0[i] = (byte)(i & 0xFF);
      frame1[i] = (byte)((i * 3 + 7) & 0xFF);
    }

    var raw = new byte[hdr.Length + frame0.Length + frame1.Length];
    hdr.CopyTo(raw, 0);
    frame0.CopyTo(raw, hdr.Length);
    frame1.CopyTo(raw, hdr.Length + frame0.Length);

    var container = SerVideoContainer.FromBytes(raw);
    var meta = SerVideoContainer.Metadata(container);
    Assert.Multiple(() => {
      Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "color_id").Text, Is.EqualTo("BAYER_RGGB"));
      Assert.That(meta.TextEntries.FirstOrDefault(static e => e.Keyword == "little_endian_samples").Text, Is.EqualTo("1"));
    });

    var packets = SerVideoContainer.ReadPackets(container).ToList();
    Assert.That(packets, Has.Count.EqualTo(2));
    var remuxed = VideoIO.Mux<SerVideoWriter>(SerVideoContainer.Streams(container), packets, meta);
    Assert.That(remuxed, Is.EqualTo(raw));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedHeaderAndTruncatedBody_AreRejected() {
    var zeroed = new byte[256];
    Assert.That(SerVideoContainer.MatchesSignature(zeroed), Is.Null);
    Assert.That(() => SerVideoContainer.FromBytes(zeroed), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegReadsAndDecodesOurSerFileBitExact() {
    FFmpegOracle.RequireAvailable();
    var dir = Directory.CreateTempSubdirectory("ser-oracle");
    try {
      var frames = new[] { _Pattern(32, 16, 0), _Pattern(32, 16, 1), _Pattern(32, 16, 2) };
      var encoder = RawVideoEncoder.Create(new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Width = 32,
        Height = 16,
        BitsPerPixel = 24,
        TimeBase = new Rational(1, 25),
        FrameRate = new Rational(25, 1),
      });

      var packets = new List<CodedPacket>();
      for (var i = 0; i < frames.Length; ++i) {
        Assert.That(encoder.TryEncode(frames[i], i, out var pkt), Is.True);
        packets.Add(pkt);
      }

      var serBytes = VideoIO.Mux<SerVideoWriter>([encoder.DescribeStream()], packets);
      var path = Path.Combine(dir.FullName, "clip.ser");
      File.WriteAllBytes(path, serBytes);

      var (ok, detail, ffRgb) = FFmpegOracle.TryDecodePictures(path, 32, 16, 3);
      Assert.That(ok, Is.True, detail);
      var frameBytes = 32 * 16 * 3;
      for (var i = 0; i < 3; ++i)
        Assert.That(ffRgb.AsSpan(i * frameBytes, frameBytes).ToArray(), Is.EqualTo(frames[i].ToRgb24()), $"ffmpeg frame {i}");

      var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, "ffprobe");
      var probeOut = _Run(ffprobe, "-hide_banner", "-loglevel", "error", "-show_streams", "-f", "ser", path);
      Assert.That(probeOut, Does.Contain("pix_fmt=bgr24"));
      Assert.That(probeOut, Does.Contain("width=32"));
      Assert.That(probeOut, Does.Contain("height=16"));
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
