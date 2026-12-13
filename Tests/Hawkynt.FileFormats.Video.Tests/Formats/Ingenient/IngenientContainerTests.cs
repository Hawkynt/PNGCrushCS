using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
      var jpegs = Enumerable.Range(0, 3).Select(AviReaderTests._Jpeg).ToArray();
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
}
