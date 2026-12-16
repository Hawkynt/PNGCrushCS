using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Hnm6;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hnm6;

[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class Hnm6OracleTests {

  internal static void VerifyIntraFixture() {
    var executable = _OracleExecutable();
    var header = new byte[64];
    "HNM6"u8.CopyTo(header);
    header[7] = 16;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 15);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), 4096);
    "Pascal URRO  R&D"u8.CopyTo(header.AsSpan(32));
    "-Copyright CRYO-"u8.CopyTo(header.AsSpan(48));

    // One normal intra 8x8 key block, with three zero-DC and end-of-block planes.
    var picture = new byte[36];
    BinaryPrimitives.WriteInt32LittleEndian(picture, -50);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(4), 24);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(8), 28);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(12), 28);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(16), 28);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(20), (uint)picture.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(24), 0xC0000000);
    var stream = Hnm6Container.Streams(Hnm6Container.FromBytes(header)).Single();
    var packet = new CodedPacket(0, picture, 0, 0, 1, true,
      ContainerPrivateData: new byte[] { (byte)'I', (byte)'X', 0, 0, 0 });
    var file = VideoIO.Mux<Hnm6Writer>([stream], [packet]);

    var directory = Directory.CreateTempSubdirectory("hnm6-oracle-");
    try {
      var input = Path.Combine(directory.FullName, "intra.hnm");
      var output = Path.Combine(directory.FullName, "intra.avi");
      File.WriteAllBytes(input, file);
      _Decode(executable, input, output);
      var avi = File.ReadAllBytes(output);
      var video = VideoFormatRegistry.ReadStreams(avi).Single(s => s.Kind == MediaStreamKind.Video);
      Assert.That(video.Width, Is.EqualTo(8));
      Assert.That(video.Height, Is.EqualTo(8));
      Assert.That(VideoFormatRegistry.ReadPackets(avi, video.Index).Count(), Is.EqualTo(1));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void RealFilesAndPacketCopiesDecodeIdentically() {
    var executable = _OracleExecutable();
    var root = Environment.GetEnvironmentVariable("HNM6_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set HNM6_SAMPLES to a directory of independently obtained HNM6 movies.");

    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".hnm", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".hns", StringComparison.OrdinalIgnoreCase))
      .ToArray();
    Assert.That(files, Is.Not.Empty);
    var directory = Directory.CreateTempSubdirectory("hnm6-samples-");
    try {
      foreach (var input in files) {
        var original = File.ReadAllBytes(input);
        Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.Hnm6), input);
        var container = Hnm6Container.FromBytes(original);
        var streams = Hnm6Container.Streams(container);
        var packets = Hnm6Container.ReadPackets(container).ToArray();
        var copy = VideoIO.Mux<Hnm6Writer>(streams, packets, Hnm6Container.Metadata(container));
        var copiedPackets = Hnm6Container.ReadPackets(Hnm6Container.FromBytes(copy)).ToArray();
        Assert.That(copiedPackets.Length, Is.EqualTo(packets.Length), input);
        for (var i = 0; i < packets.Length; ++i) {
          Assert.That(copiedPackets[i].Data.Span.SequenceEqual(packets[i].Data.Span), Is.True, $"{input}: packet {i}");
          Assert.That(copiedPackets[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
          Assert.That(copiedPackets[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame));
        }

        var remuxed = Path.Combine(directory.FullName, "remuxed" + Path.GetExtension(input));
        var firstAvi = Path.Combine(directory.FullName, "original.avi");
        var secondAvi = Path.Combine(directory.FullName, "remuxed.avi");
        File.WriteAllBytes(remuxed, copy);
        _Decode(executable, input, firstAvi);
        _Decode(executable, remuxed, secondAvi);
        var first = File.ReadAllBytes(firstAvi);
        var second = File.ReadAllBytes(secondAvi);
        var firstStreams = VideoFormatRegistry.ReadStreams(first);
        var secondStreams = VideoFormatRegistry.ReadStreams(second);
        Assert.That(secondStreams.Count, Is.EqualTo(firstStreams.Count), input);
        var video = firstStreams.Single(s => s.Kind == MediaStreamKind.Video);
        Assert.That(video.Width, Is.EqualTo(streams[0].Width), input);
        Assert.That(video.Height, Is.EqualTo(streams[0].Height), input);
        Assert.That(VideoFormatRegistry.ReadPackets(first, video.Index).LongCount(),
          Is.EqualTo(packets.LongCount(p => p.StreamIndex == 0)), input);
        foreach (var s in firstStreams) {
          var other = secondStreams.Single(v => v.Index == s.Index);
          Assert.That(other.Kind, Is.EqualTo(s.Kind));
          Assert.That(other.Codec, Is.EqualTo(s.Codec));
          Assert.That(other.Width, Is.EqualTo(s.Width));
          Assert.That(other.Height, Is.EqualTo(s.Height));
          Assert.That(other.SampleRate, Is.EqualTo(s.SampleRate));
          Assert.That(other.Channels, Is.EqualTo(s.Channels));
          var expected = VideoFormatRegistry.ReadPackets(first, s.Index).Select(p => p.Data.ToArray()).ToArray();
          var actual = VideoFormatRegistry.ReadPackets(second, s.Index).Select(p => p.Data.ToArray()).ToArray();
          Assert.That(actual, Is.EqualTo(expected), $"{input}: independent decoded stream {s.Index}");
        }

        File.Delete(firstAvi);
        File.Delete(secondAvi);
        File.Delete(remuxed);
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static string _OracleExecutable() {
    var executable = Environment.GetEnvironmentVariable("HNM6_ORACLE");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set HNM6_ORACLE to the na_game_tool 0.6.0 executable.");
    return Path.GetFullPath(executable!);
  }

  private static void _Decode(string executable, string input, string output) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "hnm6", input, output })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"NihAV timed out on {input}");
    }

    var log = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
    Assert.That(process.ExitCode, Is.Zero, log);
    Assert.That(File.Exists(output), Is.True, log);
  }
}
