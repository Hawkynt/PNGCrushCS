using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Cfast;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cfast;

[TestFixture]
public sealed class CfastContainerTests {

  // One plane, two literal bytes, one additional RGB entry and one 44-byte cycling record.
  private static readonly byte[] _FIRST = [0, 0, 0, 4, 0, 0, 0xAA, 0x55, 1, 0x12, 0x34, 0x56, 1, .. Enumerable.Range(0, 44).Select(i => (byte)i)];
  private static readonly byte[] _SECOND = [0, 0, 0, 4, 0, 0, 0x55, 0xAA, 0, 0];
  private static readonly byte[] _CONFIG = [1, 1, 2, 3, 4, 5, 6, 2, 0xAB, 0xCD];

  private static byte[] _File(string signature = "GUCF", int planes = 1, uint frameCount = 2) {
    var prefix = System.Text.Encoding.ASCII.GetBytes(signature);
    byte[] message = signature == "GUCF" ? [] : [0, 3, 65, 66, 67];
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32BigEndian(header, 16);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 320);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(12), 200);
    var config = (byte[])_CONFIG.Clone();
    config[0] = (byte)planes;
    var count = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(count, frameCount);
    return [.. prefix, .. message, .. header, .. config, .. count, .. _FIRST, .. _SECOND];
  }

  [TestCase("GUCF")]
  [TestCase("STDY")]
  [TestCase("LOCK")]
  [Category("Unit")]
  public void GivenDocumentedVariant_WhenDemuxed_ThenPreservesConfigurationAndFrames(string signature) {
    var file = _File(signature);
    var container = CfastContainer.FromBytes(file);
    var stream = CfastContainer.Streams(container).Single();
    var packets = CfastContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfast));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Cfast)!.SupportsWrite, Is.False);
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("GUCF")));
      Assert.That(stream.Handler, Is.EqualTo(CodecTag.FromCharacters(signature)));
      Assert.That(stream.CodecId, Is.EqualTo("cfast"));
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(1));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(15, 1)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(_CONFIG));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[..(signature == "GUCF" ? 20 : 25)]));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _FIRST, _SECOND }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.Duration == 1 && p.IsKeyFrame && p.StreamIndex == 0), Is.True);
      Assert.That(CfastContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _FIRST, _SECOND }));
    });
    Array.Clear(file, 0, 16);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Unknown));
  }

  [Test]
  [Category("Unit")]
  public void GivenFivePlanes_WhenDemuxed_ThenAllPlaneRecordsStayInThePacket() {
    var file = _File(planes: 5, frameCount: 1);
    byte[] packet = [.. Enumerable.Range(0, 5).SelectMany(_ => new byte[] { 0, 0, 0, 4, 0, 0, 0x12, 0x34 }), 0, 0];
    byte[] withTrailer = [.. file[..34], .. packet, 99, 88, 77];
    var container = CfastContainer.FromBytes(withTrailer);
    Assert.That(CfastContainer.Streams(container).Single().BitsPerPixel, Is.EqualTo(5));
    Assert.That(CfastContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(packet));
  }

  [TestCase(1)]
  [TestCase(2)]
  [TestCase(5)]
  [TestCase(8)]
  [TestCase(10)]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvives(int cut) {
    var file = _File();
    var container = CfastContainer.FromBytes(file[..^cut]);
    using var packets = CfastContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(_FIRST));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [TestCase(0)]
  [TestCase(6)]
  [Category("Unit")]
  public void InvalidPlaneCountIsRejected(int planes)
    => Assert.Throws<InvalidDataException>(() => CfastContainer.FromBytes(_File(planes: planes)));

  [Test]
  [Category("Unit")]
  public void OversizedPlaneAndTruncatedHeaderAreRejectedWithoutAllocation() {
    var file = _File();
    Assert.Throws<InvalidDataException>(() => CfastContainer.FromBytes(file[..33]));
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(34), uint.MaxValue);
    var container = CfastContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => CfastContainer.ReadPackets(container).ToArray());
  }

  [TestCase("GUCF")]
  [TestCase("STDY")]
  [Category("ExternalTool")]
  public void ConstructedFileAgreesWithLibrempegPacketOracle(string signature) {
    var probe = _OraclePath();
    var folder = Directory.CreateTempSubdirectory("cfast-oracle-");
    try {
      var path = Path.Combine(folder.FullName, "constructed.cft");
      File.WriteAllBytes(path, _File(signature));
      _CompareWithOracle(probe, path);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void RealCfastCorpusAgreesWithLibrempegPacketOracle() {
    var probe = _OraclePath();
    var corpus = Environment.GetEnvironmentVariable("CFAST_SAMPLES");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set CFAST_SAMPLES to a directory of original CFT files.");

    var paths = Directory.EnumerateFiles(corpus!)
      .Where(static path => Path.GetExtension(path).Equals(".cft", StringComparison.OrdinalIgnoreCase))
      .OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(paths, Is.Not.Empty);
    var compared = 0;
    foreach (var path in paths) {
      var file = File.ReadAllBytes(path);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Cfast), path);
      if (file.AsSpan().StartsWith("LOCK"u8)) {
        TestContext.Out.WriteLine($"{path}: LOCK is not supported by the Librempeg probe.");
        continue;
      }

      _CompareWithOracle(probe, path);
      ++compared;
      Array.Clear(file, 0, Math.Min(16, file.Length));
      Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Cfast), path);
    }
    Assert.That(compared, Is.GreaterThan(0), "No GUCF or STDY sample was compared.");
  }

  private static string _OraclePath() {
    var path = Environment.GetEnvironmentVariable("LIBREMPEG_FFPROBE");
    if (string.IsNullOrWhiteSpace(path))
      Assert.Inconclusive("Set LIBREMPEG_FFPROBE to an ffprobe executable built from Librempeg.");
    return path!;
  }

  private static void _CompareWithOracle(string probe, string path) {
    var file = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    var start = new ProcessStartInfo(probe) {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in new[] {
      "-v", "error", "-f", "cfast", "-show_streams", "-show_packets",
      "-show_data_hash", "sha256", "-of", "json", path,
    })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Librempeg ffprobe failed to start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"Librempeg ffprobe timed out: {path}");
    }

    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    using var document = JsonDocument.Parse(output.GetAwaiter().GetResult());
    var reportedStream = document.RootElement.GetProperty("streams").EnumerateArray().Single();
    var reportedPackets = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
    Assert.Multiple(() => {
      Assert.That(reportedStream.GetProperty("codec_name").GetString(), Is.EqualTo(stream.CodecId), path);
      Assert.That(reportedStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), path);
      Assert.That(reportedStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), path);
      Assert.That(reportedStream.GetProperty("time_base").GetString(), Is.EqualTo("1/15"), path);
      Assert.That(reportedStream.GetProperty("r_frame_rate").GetString(), Is.EqualTo("15/1"), path);
      Assert.That(reportedStream.GetProperty("nb_frames").GetString(), Is.EqualTo(stream.DeclaredFrameCount?.ToString(System.Globalization.CultureInfo.InvariantCulture)), path);
      Assert.That(reportedStream.GetProperty("duration_ts").GetInt64(), Is.EqualTo(stream.DeclaredFrameCount), path);
      Assert.That(reportedPackets, Has.Length.EqualTo(packets.Length), path);
    });

    for (var i = 0; i < packets.Length; ++i) {
      var ours = packets[i];
      var theirs = reportedPackets[i];
      var hash = "SHA256:" + Convert.ToHexString(SHA256.HashData(ours.Data.Span));
      Assert.Multiple(() => {
        Assert.That(theirs.GetProperty("stream_index").GetInt32(), Is.EqualTo(ours.StreamIndex), $"packet {i}: {path}");
        Assert.That(theirs.GetProperty("pts").GetInt64(), Is.EqualTo(ours.PresentationTimestamp), $"packet {i}: {path}");
        Assert.That(theirs.GetProperty("dts").GetInt64(), Is.EqualTo(ours.DecodeTimestamp), $"packet {i}: {path}");
        Assert.That(theirs.GetProperty("duration").GetInt64(), Is.EqualTo(ours.Duration), $"packet {i}: {path}");
        Assert.That(theirs.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(ours.IsKeyFrame), $"packet {i}: {path}");
        Assert.That(theirs.GetProperty("data_hash").GetString(), Is.EqualTo(hash).IgnoreCase, $"packet {i}: {path}");
      });
    }
  }
}
