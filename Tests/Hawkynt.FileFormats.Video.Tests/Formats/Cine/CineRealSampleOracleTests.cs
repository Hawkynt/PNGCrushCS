using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileFormat.Cine;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cine;

/// <summary>Checks complete, independently readable camera recordings, not synthetic round trips.</summary>
/// <remarks>Point CINE_SAMPLES at the complete .cine files from samples.ffmpeg.org/V-codecs/Phantom_Cine.
/// FFprobe's demuxer does not support every Cine variant; those files still exercise packet-copy
/// preservation, and its refusal is reported rather than counted as an external pass.</remarks>
[TestFixture]
[Category("Conformance")]
public sealed class CineRealSampleOracleTests {

  // FFmpeg 8.0 added CFA_BAYERFLIPB and CFA_BAYERFLIPH (absent from n7.1).
  internal static bool FFmpegSupportsAllBayerPhases {
    get {
      var version = Regex.Match(FFmpegOracle.Banner, @"ffmpeg version n?(?:\d+:)?(\d+)\.");
      return !version.Success || int.Parse(version.Groups[1].Value, CultureInfo.InvariantCulture) >= 8;
    }
  }

  [Test]
  public void FatePacketChecksumMatchesPublishedReference() {
    var path = Environment.GetEnvironmentVariable("CINE_FATE_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set CINE_FATE_SAMPLE to fate-suite.ffmpeg.org/cine/bayer_gbrg8.cine.");
    // The FATE sample is cut inside its second frame. FFmpeg's demuxer returns the complete first
    // frame and a 60-byte partial second packet (ffmpeg -c copy -f framecrc); this reader returns
    // the first frame and refuses the partial one.
    var bytes = File.ReadAllBytes(path!);
    var cine = CineContainer.FromBytes(bytes);
    var first = cine.ReadFrame(0).Data.Span;
    Assert.That(first.Length, Is.EqualTo(1_024_000));
    Assert.That(_Adler32(0, first), Is.EqualTo(0x7f72eb5cu), "FFmpeg framecrc, packet 0");
    Assert.Throws<InvalidDataException>(() => cine.ReadFrame(1));
    // tests/ref/fate/cine-demux: FFmpeg's crc muxer, Adler-32 seeded with 1 over both packets,
    // the second being the last 60 bytes of the file.
    Assert.That(_Adler32(_Adler32(1, first), bytes.AsSpan(bytes.Length - 60)), Is.EqualTo(0x8555ed33u),
      "FFmpeg tests/ref/fate/cine-demux, packet-copy Adler-32");
  }

  private static uint _Adler32(uint seed, ReadOnlySpan<byte> data) {
    uint a = seed & 0xFFFF, b = seed >> 16;
    foreach (var value in data) {
      a = (a + value) % 65521;
      b = (b + a) % 65521;
    }
    return (b << 16) | a;
  }

  [Test]
  public void CameraFilesMatchFFprobeAndRoundTrip() {
    var root = Environment.GetEnvironmentVariable("CINE_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set CINE_SAMPLES to a directory of complete Phantom Cine recordings.");
    FFmpegOracle.RequireAvailable();
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".cine", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    var externallyChecked = 0;
    foreach (var path in files) {
      var name = Path.GetFileName(path);
      var bytes = File.ReadAllBytes(path);
      var cine = CineContainer.FromBytes(bytes);
      var stream = CineContainer.Streams(cine).Single();
      var packets = CineContainer.ReadPackets(cine).ToArray();
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Cine), name);
      Assert.That(packets.Length, Is.EqualTo(cine.FrameCount), name);
      var output = VideoIO.Mux<CineWriter>([stream], packets, CineContainer.Metadata(cine));
      var copy = CineContainer.FromBytes(output);
      Assert.That(CineContainer.Streams(copy).Single().ContainerPrivateData.ToArray(),
        Is.EqualTo(stream.ContainerPrivateData.ToArray()), name);
      for (var i = 0; i < packets.Length; ++i) {
        var a = packets[i];
        var b = copy.ReadFrame(i);
        Assert.That(b.Data.Span.SequenceEqual(a.Data.Span), Is.True, $"{name}: packet {i}");
        Assert.That(b.ContainerPrivateData.Span.SequenceEqual(a.ContainerPrivateData.Span), Is.True, $"{name}: annotation {i}");
        Assert.That(copy.ReadTimestamp(i), Is.EqualTo(cine.ReadTimestamp(i)), $"{name}: time {i}");
        Assert.That(copy.ReadExposureFraction(i), Is.EqualTo(cine.ReadExposureFraction(i)), $"{name}: exposure {i}");
      }

      var info = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      foreach (var arg in new[] {
        "-v", "error", "-f", "cine", "-show_streams", "-show_packets", "-show_data_hash", "SHA256",
        "-show_entries", "stream=codec_name,width,height,time_base,r_frame_rate,duration_ts,nb_frames:packet=pts,dts,size,flags,data_hash",
        "-of", "json", path,
      })
        info.ArgumentList.Add(arg);
      using var process = Process.Start(info)!;
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(120_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail($"{name}: ffprobe timed out");
      }
      var json = stdout.GetAwaiter().GetResult();
      var error = stderr.GetAwaiter().GetResult();
      if (process.ExitCode != 0 && (cine.Version == 0 || cine.Compression == 1
          || cine.BitmapCompression == 0x400 || (cine.Compression == 2 && ((cine.ColorFilterArray & 0xFFFFFF) is not (3 or 4 or 5 or 6)
            || ((cine.ColorFilterArray & 0xFFFFFF) is 5 or 6 && !FFmpegSupportsAllBayerPhases))))) {
        TestContext.Out.WriteLine($"{name}: packet copy checked; ffprobe refused this variant: {error}");
        continue;
      }
      Assert.That(process.ExitCode, Is.Zero, $"{name}: {error}");
      using var doc = JsonDocument.Parse(json);
      var otherStream = doc.RootElement.GetProperty("streams").EnumerateArray().Single();
      Assert.That(otherStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), name);
      Assert.That(otherStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), name);
      Assert.That(otherStream.GetProperty("time_base").GetString(),
        Is.EqualTo($"{stream.TimeBase.Numerator}/{stream.TimeBase.Denominator}"), name);
      if (otherStream.TryGetProperty("duration_ts", out var duration))
        Assert.That(_Long(duration), Is.EqualTo(cine.FrameCount), name);
      if (otherStream.TryGetProperty("nb_frames", out var count) && count.ToString() != "N/A")
        Assert.That(_Long(count), Is.EqualTo(cine.FrameCount), name);
      var otherPackets = doc.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(otherPackets.Length, Is.EqualTo(packets.Length), name);
      for (var i = 0; i < packets.Length; ++i) {
        var expected = otherPackets[i];
        var actual = packets[i];
        Assert.That(_Long(expected.GetProperty("size")), Is.EqualTo(actual.Data.Length), $"{name}: size {i}");
        Assert.That(_Long(expected.GetProperty("pts")), Is.EqualTo(actual.PresentationTimestamp), $"{name}: PTS {i}");
        Assert.That(_Long(expected.GetProperty("dts")), Is.EqualTo(actual.DecodeTimestamp), $"{name}: DTS {i}");
        Assert.That(expected.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(actual.IsKeyFrame), $"{name}: key {i}");
        Assert.That(expected.GetProperty("data_hash").GetString(),
          Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(actual.Data.Span))).IgnoreCase, $"{name}: payload {i}");
      }

      if (cine.BitmapCompression == 0)
        _CompareNativePixels(path, cine, stream, packets);
      else
        TestContext.Out.WriteLine($"{name}: packed pixel values need a separate native unpacking oracle; packet hash checked.");

      ++externallyChecked;
      TestContext.Out.WriteLine($"{name}: {packets.Length} packets match ffprobe and remux identically.");
    }
    Assert.That(externallyChecked, Is.GreaterThan(0), "No file could be independently checked by ffprobe.");
  }

  private static void _CompareNativePixels(string path, CineContainer cine, MediaStreamInfo stream, CodedPacket[] packets) {
    var pixelFormat = (cine.Compression, stream.BitsPerPixel, cine.ColorFilterArray) switch {
      (0, 8, _) => "gray",
      (0, 16, _) => "gray16le",
      (0, 24, _) => "bgr24",
      (0, 48, _) => "bgr48le",
      (2, 8, 3) => "bayer_gbrg8",
      (2, 8, 4) => "bayer_rggb8",
      (2, 8, 5) => "bayer_grbg8",
      (2, 8, 6) => "bayer_bggr8",
      (2, 16, 3) => "bayer_gbrg16le",
      (2, 16, 4) => "bayer_rggb16le",
      (2, 16, 5) => "bayer_grbg16le",
      (2, 16, 6) => "bayer_bggr16le",
      _ => null,
    };
    if (pixelFormat == null) {
      TestContext.Out.WriteLine($"{path}: no independent native pixel mapping for this layout.");
      return;
    }
    var frameBytes = checked(stream.Width * stream.Height * (stream.BitsPerPixel / 8));
    var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, stream.Width, stream.Height, packets.Length, pixelFormat, frameBytes, "cine");
    Assert.That(decoded, Is.True, $"{path}: {output}");
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    // FFmpeg's raw decoder widens 9- to 15-bit samples of a 16-bit-per-pixel format to the full
    // range (rawdec.c SCALE16); this decoder keeps the sensor values and states their precision.
    var bits = (int)cine.ActualBitDepth;
    var widen = stream.BitsPerPixel == 16 && bits is > 8 and < 16;
    ushort Widened(int v) => widen ? (ushort)((v << (16 - bits)) | (v >> (2 * bits - 16))) : (ushort)v;
    for (var i = 0; i < packets.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True);
      var expected = pixels.AsSpan(i * frameBytes, frameBytes);
      var actual = picture.PixelData.AsSpan();
      var equal = true;
      if (picture.Format == PixelFormat.Cfa16 && stream.BitsPerPixel == 8) {
        for (var p = 0; p < expected.Length && equal; ++p)
          equal = BinaryPrimitives.ReadUInt16LittleEndian(actual[(p * 2)..]) == expected[p];
      } else if (picture.Format == PixelFormat.Cfa16) {
        for (var p = 0; p < expected.Length && equal; p += 2)
          equal = Widened(BinaryPrimitives.ReadUInt16LittleEndian(actual[p..])) == BinaryPrimitives.ReadUInt16LittleEndian(expected[p..]);
      } else if (picture.Format == PixelFormat.Gray16) {
        for (var p = 0; p < expected.Length && equal; p += 2)
          equal = Widened(BinaryPrimitives.ReadUInt16BigEndian(actual[p..])) == BinaryPrimitives.ReadUInt16LittleEndian(expected[p..]);
      } else if (picture.Format == PixelFormat.Rgb48) {
        for (var p = 0; p < expected.Length && equal; p += 6)
          for (var c = 0; c < 3 && equal; ++c)
            equal = BinaryPrimitives.ReadUInt16BigEndian(actual[(p + c * 2)..])
              == BinaryPrimitives.ReadUInt16LittleEndian(expected[(p + (2 - c) * 2)..]);
      } else
        equal = actual.SequenceEqual(expected);
      Assert.That(equal, Is.True, $"{path}: native sample mismatch in frame {i}");
    }
  }

  private static long _Long(JsonElement element)
    => long.Parse(element.ToString(), CultureInfo.InvariantCulture);
}
