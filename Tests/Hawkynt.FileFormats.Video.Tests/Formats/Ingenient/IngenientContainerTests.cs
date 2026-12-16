using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Ingenient;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ingenient;

[TestFixture]
public sealed class IngenientContainerTests {

  private static byte[] _Record(byte[] jpeg) {
    var record = new byte[48 + jpeg.Length];
    "MJPG"u8.CopyTo(record);
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), (uint)jpeg.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(10), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(16), (uint)jpeg.Length + 7);
    "2005-04-03 02:01:00"u8.CopyTo(record.AsSpan(26));
    jpeg.CopyTo(record, 48);
    return record;
  }

  [Test]
  [Category("Unit")]
  public void ConsecutiveRecordsExposeOriginalJpegsAndHeaders() {
    var jpegs = Enumerable.Range(0, 100).Select(AviReaderTests._Jpeg).ToArray();
    var records = jpegs.Select(_Record).ToArray();
    var bytes = records.SelectMany(static r => r).ToArray();
    var container = IngenientContainer.FromBytes(bytes);
    var stream = IngenientContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Ingenient));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Ingenient)!.SupportsWrite, Is.False);
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("MJPG")));
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(4));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1200000)));
      Assert.That(IngenientContainer.Metadata(container).CreationTime, Is.Null);
      Assert.That(IngenientContainer.ReadPackets(container, 1), Is.Empty);
    });

    var packets = IngenientContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(100));
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      Assert.Multiple(() => {
        Assert.That(packet.Data.ToArray(), Is.EqualTo(jpegs[i]));
        Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(records[i][..48]));
        Assert.That(IngenientContainer.GetCaptureTime(packet), Is.EqualTo(new DateTime(2005, 4, 3, 2, 1, 0, DateTimeKind.Unspecified)));
        Assert.That(IngenientContainer.GetCaptureTime(packet)?.Kind, Is.EqualTo(DateTimeKind.Unspecified));
        Assert.That(packet.StreamIndex, Is.Zero);
        Assert.That(packet.IsKeyFrame, Is.True);
        Assert.That(packet.PresentationTimestamp, Is.EqualTo(i * 48000L));
        Assert.That(packet.DecodeTimestamp, Is.EqualTo(packet.PresentationTimestamp));
        Assert.That(packet.Duration, Is.EqualTo(48000L));
        Assert.That(MemoryMarshal.TryGetArray(packet.Data, out var segment) && ReferenceEquals(segment.Array, bytes), Is.True);
      });
    }
    Assert.That(IngenientContainer.ReadPackets(container).Count(), Is.EqualTo(100));
  }

  [Test]
  [Category("Unit")]
  public void DamagedHeadersAndTruncatedPayloadsResynchronise() {
    var first = _Record(AviReaderTests._Jpeg(0));
    var last = _Record(AviReaderTests._Jpeg(2));
    var invalid = _Record(AviReaderTests._Jpeg(1));
    BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(4), uint.MaxValue);
    var missingEnd = _Record(AviReaderTests._Jpeg(3));
    missingEnd[^1] = 0;
    var bytes = first.Concat(new byte[4096]).Concat(invalid).Concat(missingEnd).Concat(last).Concat(last[..50]).ToArray();
    var packets = IngenientContainer.ReadPackets(IngenientContainer.FromBytes(bytes)).ToArray();
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(new[] { first[48..], last[48..] }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroingFourKiBOfAnExistingRecordingRecoversAtTheNextHeader() {
    var records = Enumerable.Range(0, 20).Select(i => _Record(AviReaderTests._Jpeg(i))).ToArray();
    var bytes = records.SelectMany(static r => r).ToArray();
    var start = records[0].Length;
    var end = start + 4096;
    Assert.That(bytes.Length, Is.GreaterThan(end));
    bytes.AsSpan(start, 4096).Clear();

    var offset = 0;
    var expected = records.Where(record => {
      var survived = offset < start || offset >= end;
      offset += record.Length;
      return survived;
    }).Select(static record => record[48..]).ToArray();
    Assert.That(expected.Length, Is.GreaterThan(1));
    Assert.That(IngenientContainer.ReadPackets(IngenientContainer.FromBytes(bytes)).Select(p => p.Data.ToArray()), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void MissingOrInvalidCameraClockDoesNotInventAnInstant() {
    var record = _Record(AviReaderTests._Jpeg(0));
    record.AsSpan(26, 19).Clear();
    var packet = IngenientContainer.ReadPackets(IngenientContainer.FromBytes(record)).Single();
    Assert.That(IngenientContainer.GetCaptureTime(packet), Is.Null);
    Assert.That(IngenientContainer.GetCaptureTime(packet with { ContainerPrivateData = default }), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void GenericFileWithCgiExtensionDoesNotMatchTheSignature() {
    var folder = Directory.CreateTempSubdirectory("ingenient-probe");
    try {
      var file = new FileInfo(Path.Combine(folder.FullName, "script.cgi"));
      File.WriteAllText(file.FullName, "#!/bin/sh\necho hello");
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Unknown));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresBothMarkersAndOpeningCanBeLazy() {
    var record = _Record(AviReaderTests._Jpeg(0));
    Assert.That(IngenientContainer.MatchesSignature(record[..49]), Is.False);
    Assert.That(IngenientContainer.MatchesSignature(new byte[64]), Is.False);
    Assert.Throws<InvalidDataException>(() => IngenientContainer.FromBytes(new byte[64]));
    Assert.That(IngenientContainer.MatchesSignature(record[..50]), Is.True);
    Assert.That(IngenientContainer.ReadPackets(IngenientContainer.FromBytes(record[..50])), Is.Empty);
    Assert.That(IngenientContainer.MatchesSignature(AviReaderTests._Jpeg(0)), Is.False);
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegReadsTheSameConstructedRecording() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("ingenient-oracle");
    try {
      var jpegs = Enumerable.Range(0, 100).Select(AviReaderTests._Jpeg).ToArray();
      var bytes = jpegs.SelectMany(_Record).ToArray();
      var path = Path.Combine(folder.FullName, "clip.cgi");
      var rawPath = Path.Combine(folder.FullName, "clip.mjpg");
      File.WriteAllBytes(path, bytes);
      File.WriteAllBytes(rawPath, jpegs.SelectMany(static j => j).ToArray());

      // Packet-copy output is independent of the managed JPEG decoder.
      var copiedPath = Path.Combine(folder.FullName, "copy.mjpg");
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-y", "-f", "ingenient", "-i", path,
        "-map", "0:v:0", "-c:v", "copy", "-f", "mjpeg", copiedPath,
      })
        start.ArgumentList.Add(argument);
      using (var process = Process.Start(start)!) {
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail("FFmpeg packet copy timed out.");
        }
        // Some versions report invalid data when trying to read a header at EOF.
        Assert.That(File.Exists(copiedPath), Is.True, stdout.Result + stderr.Result);
        Assert.That(File.ReadAllBytes(copiedPath), Is.EqualTo(File.ReadAllBytes(rawPath)));
      }

      var (ok, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
      var (rawOk, rawDetail, rawPictures) = FFmpegOracle.TryDecodeUnscaled(rawPath, "rgb24");
      Assert.That(ok, Is.True, detail);
      Assert.That(rawOk, Is.True, rawDetail);
      Assert.That(pictures.Length, Is.EqualTo(8 * 4 * 3 * jpegs.Length));
      Assert.That(pictures, Is.EqualTo(rawPictures));
      Assert.That(VideoFormatRegistry.DecodeFrames(bytes).Count(), Is.EqualTo(jpegs.Length));
    } finally {
      folder.Delete(recursive: true);
    }
  }
  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFprobeReportsTheSameStreamsAndPackets() {
    FFmpegOracle.RequireAvailable();
    var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
    var besideFfmpeg = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!) ?? "", name);
    var ffprobe = File.Exists(besideFfmpeg) ? besideFfmpeg :
      (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
      .Where(static directory => !string.IsNullOrWhiteSpace(directory))
      .Select(directory => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
    if (ffprobe == null)
      Assert.Ignore("ffprobe is not installed.");

    var folder = Directory.CreateTempSubdirectory("ingenient-ffprobe");
    try {
      var bytes = Enumerable.Range(0, 3).SelectMany(i => _Record(AviReaderTests._Jpeg(i))).ToArray();
      var path = Path.Combine(folder.FullName, "clip.cgi");
      File.WriteAllBytes(path, bytes);
      var start = new ProcessStartInfo(ffprobe!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };
      foreach (var argument in new[] {
        "-v", "error", "-f", "ingenient", "-show_streams", "-show_packets",
        "-show_data_hash", "sha256", "-of", "json", path,
      })
        start.ArgumentList.Add(argument);

      using var process = Process.Start(start)!;
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("ffprobe timed out.");
      }

      // The reference demuxer can report an invalid header when it reaches EOF.
      // Complete JSON and exact stream/packet contents, not a clean EOF diagnostic, are the oracle.
      var json = stdout.Result;
      Assert.That(json, Is.Not.Empty, stderr.Result);
      using var result = JsonDocument.Parse(json);
      var stream = result.RootElement.GetProperty("streams").EnumerateArray().Single();
      var container = IngenientContainer.FromBytes(bytes);
      var info = IngenientContainer.Streams(container).Single();
      Assert.Multiple(() => {
        Assert.That(stream.GetProperty("codec_name").GetString(), Is.EqualTo("mjpeg"));
        Assert.That(stream.GetProperty("codec_type").GetString(), Is.EqualTo("video"));
        Assert.That(stream.GetProperty("width").GetInt32(), Is.EqualTo(info.Width));
        Assert.That(stream.GetProperty("height").GetInt32(), Is.EqualTo(info.Height));
        Assert.That(stream.GetProperty("avg_frame_rate").GetString(), Is.EqualTo("25/1"));
        Assert.That(stream.GetProperty("time_base").GetString(), Is.EqualTo("1/1200000"));
      });

      var expected = result.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      var actual = IngenientContainer.ReadPackets(container).ToArray();
      Assert.That(actual, Has.Length.EqualTo(expected.Length));
      Assert.That(actual, Has.Length.EqualTo(3));
      for (var i = 0; i < actual.Length; ++i) {
        var oracle = expected[i];
        var packet = actual[i];
        Assert.Multiple(() => {
          Assert.That(oracle.GetProperty("stream_index").GetInt32(), Is.EqualTo(packet.StreamIndex));
          Assert.That(_Number(oracle, "size"), Is.EqualTo(packet.Data.Length));
          Assert.That(oracle.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(packet.IsKeyFrame));
          Assert.That(oracle.GetProperty("data_hash").GetString(),
            Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span))).IgnoreCase);
          // Some raw-video versions omit timestamps rather than synthesising them.
          // Compare every reported value; the managed playback convention is tested separately.
          if (_Number(oracle, "pts") is { } pts)
            Assert.That(packet.PresentationTimestamp, Is.EqualTo(pts));
          if (_Number(oracle, "dts") is { } dts)
            Assert.That(packet.DecodeTimestamp, Is.EqualTo(dts));
          if (_Number(oracle, "duration") is > 0 and var duration)
            Assert.That(packet.Duration, Is.EqualTo(duration));
        });
      }
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static long? _Number(JsonElement element, string property)
    => element.TryGetProperty(property, out var value)
       && long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
      ? number : null;
}
