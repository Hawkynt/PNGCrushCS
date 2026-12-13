using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Codecs.H264.Tests;
using System.Linq;
using FileFormat.Core;
using FileFormat.LuoDat;

namespace Hawkynt.FileFormats.Video.Tests.Formats.LuoDat;

[TestFixture]
public sealed class LuoDatContainerTests {

  [Test]
  [Category("Unit")]
  public void InterleavedCamerasPreservePacketsAndMetadata() {
    var bytes = _Recording(_Record(17, 25, 0x100000002L, true, [1, 2, 3]), _Record(3, 30, -2, false, [4, 5]), _Record(17, 25, 0x100000003L, false, [6]));
    var container = LuoDatContainer.FromBytes(bytes);
    var streams = LuoDatContainer.Streams(container);
    var packets = LuoDatContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.LuoDat));
      Assert.That(streams.Select(s => s.Index), Is.EqualTo(new[] { 0, 1 }));
      Assert.That(streams.Select(s => s.Codec), Is.All.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[1].FrameRate, Is.EqualTo(new Rational(30, 1)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0x100000002L, -2, 0x100000003L }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.All.Null);
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
      Assert.That(LuoDatContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 4, 5 }));
      Assert.That(LuoDatContainer.ReadPackets(container, 2), Is.Empty);
      Assert.That(VideoFormatRegistry.WritableFormats.Any(e => e.Format == VideoFormat.LuoDat), Is.False);
      Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.LuoDat, streams, packets), Throws.TypeOf<NotSupportedException>().With.Message.Contains("LuoDat"));
    });
  }

  [Test]
  [Category("Unit")]
  public void DetectRequiresFullSignatureEvenForDatExtension() {
    var bytes = _Recording(_Record(17, 25, 0, true, [1]));
    Assert.That(LuoDatContainer.MatchesSignature(bytes.AsSpan(0, 4096)), Is.Not.True);
    var dir = Directory.CreateTempSubdirectory("luodat");
    try {
      var path = Path.Combine(dir.FullName, "recording.dat");
      File.WriteAllBytes(path, bytes);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.LuoDat));
      bytes[0x207c] = 0;
      File.WriteAllBytes(path, bytes);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.Not.EqualTo(VideoFormat.LuoDat));
      Assert.That(() => LuoDatContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
      File.WriteAllBytes(path, new byte[9000]);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.Not.EqualTo(VideoFormat.LuoDat));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void DamagedHeaderResyncsAndTruncatedTailIsDropped() {
    var first = _Record(1, 25, 1, true, [1]);
    var corrupt = _Record(2, 25, 2, true, [2]);
    BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(60), uint.MaxValue);
    var last = _Record(3, 25, 3, true, [3]);
    var truncated = _Record(4, 25, 4, true, [4, 5])[..^1];
    var container = LuoDatContainer.FromBytes(_Recording(first, corrupt, new byte[4096], last, truncated));
    Assert.That(LuoDatContainer.Streams(container), Has.Count.EqualTo(2));
    Assert.That(LuoDatContainer.ReadPackets(container).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroSizedRecordEndsWalk() {
    var container = LuoDatContainer.FromBytes(_Recording(_Record(1, 25, 1, true, [1]), _Record(1, 25, 2, false, []), _Record(2, 25, 3, true, [2])));
    Assert.That(LuoDatContainer.ReadPackets(container).Count(), Is.EqualTo(1));
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeReadsConstructedCameraRecords() {
    FFmpegOracle.RequireAvailable();
    var builder = new H264TestStream().SequenceParameterSet(widthInMbs: 20, heightInMbs: 15).PictureParameterSet();
    builder.BeginIdrSliceHeader();
    for (var i = 0; i < 300; ++i)
      builder.FlatIntra16x16Macroblock();
    builder.EndNal(5, 3);
    var payload = builder.ToArray();
    var bytes = _Recording(_Record(17, 25, 42, true, payload), _Record(3, 30, 21, true, payload));
    var scratch = Directory.CreateTempSubdirectory("luodat-oracle");
    try {
      var path = Path.Combine(scratch.FullName, "constructed.dat");
      File.WriteAllBytes(path, bytes);
      _CompareProbe(path);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  public void RealRecordingsMatchFFprobeWhenAvailable() {
    var directory = Environment.GetEnvironmentVariable("LUODAT_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set LUODAT_SAMPLES to a directory of Luo DAT recordings.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.GetFiles(directory!, "*.dat");
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files)
      _CompareProbe(path);
  }

  [Test]
  [Category("Conformance")]
  public void PinnedTracewindSampleMatchesCapturedHeaderObservations() {
    var directory = Environment.GetEnvironmentVariable("LUODAT_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set LUODAT_SAMPLES to the directory containing the pinned file0000.dat.");
    var path = Path.Combine(directory!, "file0000.dat");
    if (!File.Exists(path))
      Assert.Inconclusive("The pinned Tracewind sample file0000.dat is unavailable.");
    var bytes = File.ReadAllBytes(path);
    Assert.That(bytes, Has.Length.EqualTo(8_388_608));
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(16));
      Assert.That(streams.Select(s => s.Width), Is.All.EqualTo(352));
      Assert.That(streams.Select(s => s.Height), Is.All.EqualTo(288));
      Assert.That(streams.Select(s => s.TimeBase), Is.All.EqualTo(new Rational(1, 16)));
      Assert.That(packets, Has.Length.EqualTo(2107));
      Assert.That(packets.Count(p => p.IsKeyFrame), Is.EqualTo(66));
      Assert.That(packets.Take(6).Select(p => p.Data.Length), Is.EqualTo(new[] { 42895, 2464, 2079, 3879, 1988, 2897 }));
      Assert.That(packets.Take(6).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1310209, 1310210, 1310211, 1310212, 1310213, 1310214 }));
    });
  }

  private static void _CompareProbe(string path) {
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("No ffprobe beside ffmpeg.");
    var info = new ProcessStartInfo(ffprobe) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-v", "error", "-f", "luodat", "-fflags", "+noparse+nofillin", "-show_packets", "-show_streams",
      "-show_data_hash", "sha256", "-of", "json", path,
    })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    using var document = JsonDocument.Parse(output);
    var data = File.ReadAllBytes(path);
    var ours = VideoFormatRegistry.ReadPackets(data).ToArray();
    var theirs = document.RootElement.GetProperty("packets");
    Assert.That(ours, Has.Length.EqualTo(theirs.GetArrayLength()), path);
    for (var i = 0; i < ours.Length; ++i) {
      var packet = theirs[i];
      Assert.Multiple(() => {
        Assert.That(ours[i].StreamIndex, Is.EqualTo(packet.GetProperty("stream_index").GetInt32()), $"packet {i}");
        Assert.That(ours[i].PresentationTimestamp, Is.EqualTo(packet.GetProperty("pts").GetInt64()), $"packet {i}");
        Assert.That(ours[i].Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(packet.GetProperty("size").GetString()), $"packet {i}");
        Assert.That(ours[i].IsKeyFrame, Is.EqualTo(packet.GetProperty("flags").GetString()!.Contains('K')), $"packet {i}");
        Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(ours[i].Data.Span)).ToLowerInvariant(),
          Is.EqualTo(packet.GetProperty("data_hash").GetString()), $"packet {i}");
      });
    }

    var streams = VideoFormatRegistry.ReadStreams(data);
    var expected = document.RootElement.GetProperty("streams");
    Assert.That(streams, Has.Count.EqualTo(expected.GetArrayLength()));
    for (var i = 0; i < streams.Count; ++i) {
      var stream = expected[i];
      Assert.Multiple(() => {
        Assert.That(stream.GetProperty("codec_name").GetString(), Is.EqualTo("h264"));
        Assert.That(stream.GetProperty("codec_type").GetString(), Is.EqualTo("video"));
        Assert.That(streams[i].Width, Is.EqualTo(stream.GetProperty("width").GetInt32()));
        Assert.That(streams[i].Height, Is.EqualTo(stream.GetProperty("height").GetInt32()));
        Assert.That(stream.GetProperty("time_base").GetString(), Is.EqualTo($"1/{streams[i].TimeBase.Denominator}"));
      });
    }
  }

  private static byte[] _Recording(params byte[][] records) {
    var header = new byte[0x2000];
    "luo "u8.CopyTo(header);
    " oul"u8.CopyTo(header.AsSpan(0x1ffc));
    return header.Concat(records.SelectMany(r => r)).ToArray();
  }

  private static byte[] _Record(int channel, int fps, long pts, bool key, byte[] payload) {
    var record = new byte[128 + payload.Length];
    "liu "u8.CopyTo(record);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), channel);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(8), 320);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(12), 240);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(16), fps);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(36), key ? 1 : 0);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(44), 999);
    BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(52), pts);
    BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(60), payload.Length);
    " uil"u8.CopyTo(record.AsSpan(124));
    payload.CopyTo(record, 128);
    return record;
  }
}
