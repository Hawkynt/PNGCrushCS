using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using FileFormat.Core;
using FileFormat.Mcraw;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mcraw;

[TestFixture]
[Category("Conformance")]
public sealed class McrawReferenceOracleTests {

  internal static void VerifyWriter() {
    var executable = _RequireOracle();
    _VerifyWriter(executable, 64, 4);
    _VerifyWriter(executable, 64, 5);
  }

  private static void _VerifyWriter(string executable, int width, int height) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MCRW"),
      CodecId = "mcraw", Width = width, Height = height, TimeBase = new Rational(1, 1_000_000_000),
      ContainerPrivateData = """{"sensorArrangment":"rggb","blackLevel":[0,0,0,0],"whiteLevel":65535,"extraData":{"audioSampleRate":48000,"audioChannels":1}}"""u8.ToArray(),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("sowt"),
      SampleRate = 48000, Channels = 1, BitsPerSample = 16, TimeBase = stream.TimeBase,
    };
    var encoder = McrawVideoEncoder.Create(stream);
    var expected = new List<byte[]>();
    var packets = new List<CodedPacket>();
    foreach (var depth in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 16 }) {
      var data = new byte[width * height * 2];
      var mask = (1 << depth) - 1;
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var ordinal = y / 2 * 32 + x / 2;
          var value = ordinal == 63 ? mask : ordinal == 0 ? 0 : (ordinal * 197 + y * 17 + x * 29) & mask;
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((y * width + x) * 2), (ushort)value);
        }
      var image = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Cfa16,
        CfaInfo = new(RawCfaPattern.Rggb, 16), PixelData = data,
      };
      Assert.That(encoder.TryEncode(image, expected.Count * 40_000_000L + 1_000_000_000, out var packet), Is.True);
      expected.Add(data);
      packets.Add(packet);
    }
    packets.Add(new(1, new byte[] { 1, 0, 0xfe, 0xff }, 1_400_000_000, 1_400_000_000));
    var clip = VideoIO.Mux<McrawWriter>([encoder.DescribeStream(), audio], packets);
    var directory = Directory.CreateTempSubdirectory("mcraw-writer-oracle-");
    try {
      var input = Path.Combine(directory.FullName, "written.mcraw");
      File.WriteAllBytes(input, clip);
      var output = Path.Combine(directory.FullName, "decoded");
      _Run(executable, input, output);
      _Compare(clip, output);
      for (var i = 0; i < expected.Count; ++i)
        Assert.That(File.ReadAllBytes(Path.Combine(output, $"frame-{i}.raw")), Is.EqualTo(expected[i]), $"packing case {i}");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void VendorSampleMatchesReferenceAndRemuxes() {
    var executable = _RequireOracle();
    var sample = Environment.GetEnvironmentVariable("MCRAW_SAMPLE");
    if (string.IsNullOrWhiteSpace(sample))
      Assert.Inconclusive("Set MCRAW_SAMPLE to the vendor-linked recording or another real MotionCam clip.");
    Assert.That(File.Exists(sample), Is.True, "Configured MotionCam recording does not exist.");
    var directory = Directory.CreateTempSubdirectory("mcraw-sample-oracle-");
    try {
      var source = File.ReadAllBytes(sample!);
      var original = Path.Combine(directory.FullName, "original");
      _Run(executable, sample!, original);
      _Compare(source, original);

      var copy = VideoFormatRegistry.Mux(VideoFormatRegistry.Detect(source),
        VideoFormatRegistry.ReadStreams(source), VideoFormatRegistry.ReadPackets(source), VideoFormatRegistry.ReadMetadata(source));
      var remuxed = Path.Combine(directory.FullName, "remuxed.mcraw");
      File.WriteAllBytes(remuxed, copy);
      var result = Path.Combine(directory.FullName, "remuxed");
      _Run(executable, remuxed, result);
      _Compare(copy, result);
      foreach (var file in Directory.GetFiles(original))
        Assert.That(File.ReadAllBytes(Path.Combine(result, Path.GetFileName(file))), Is.EqualTo(File.ReadAllBytes(file)), Path.GetFileName(file));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static string _RequireOracle() {
    var executable = Environment.GetEnvironmentVariable("MCRAW_REFERENCE_ORACLE");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set MCRAW_REFERENCE_ORACLE to the executable built from the pinned MotionCam reference.");
    Assert.That(File.Exists(executable), Is.True, "Configured MotionCam oracle does not exist.");
    return executable!;
  }

  private static void _Run(string executable, string input, string output) {
    var info = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    info.ArgumentList.Add(input);
    info.ArgumentList.Add(output);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("MotionCam reference oracle could not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(180_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("MotionCam reference oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
  }

  private static void _Compare(byte[] source, string output) {
    using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "manifest.json")));
    var root = manifest.RootElement;
    var container = McrawContainer.FromBytes(source);
    var streams = McrawContainer.Streams(container);
    var video = streams.Single(s => s.Kind == MediaStreamKind.Video);
    using var camera = JsonDocument.Parse(video.ContainerPrivateData);
    Assert.That(JsonNode.DeepEquals(JsonNode.Parse(camera.RootElement.GetRawText()), JsonNode.Parse(root.GetProperty("camera").GetRawText())), Is.True);
    var packets = McrawContainer.ReadPackets(container, video.Index).OrderBy(p => p.PresentationTimestamp).ToArray();
    var frames = root.GetProperty("frames");
    Assert.That(packets, Has.Length.EqualTo(frames.GetArrayLength()));
    var decoder = McrawVideoDecoder.Create(video);
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      var expected = frames[i];
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(expected.GetProperty("timestamp").GetInt64()));
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(container.ReadFrame(packet.PresentationTimestamp!.Value).Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(File.ReadAllBytes(Path.Combine(output, $"frame-{i}.packet"))));
      Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(File.ReadAllBytes(Path.Combine(output, $"frame-{i}.json"))));
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.Width, Is.EqualTo(expected.GetProperty("width").GetInt32()));
      Assert.That(frame.Height, Is.EqualTo(expected.GetProperty("height").GetInt32()));
      Assert.That(frame.PixelData, Is.EqualTo(File.ReadAllBytes(Path.Combine(output, $"frame-{i}.raw"))));
    }
    var audio = root.GetProperty("audio");
    var audioStream = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
    if (audio.GetArrayLength() == 0) {
      Assert.That(audioStream == null || !McrawContainer.ReadPackets(container, audioStream.Index).Any(), Is.True);
      return;
    }
    Assert.That(audioStream, Is.Not.Null);
    Assert.That(audioStream!.SampleRate, Is.EqualTo(root.GetProperty("audioSampleRate").GetInt32()));
    Assert.That(audioStream.Channels, Is.EqualTo(root.GetProperty("audioChannels").GetInt32()));
    var audioPackets = McrawContainer.ReadPackets(container, audioStream.Index).ToArray();
    Assert.That(audioPackets, Has.Length.EqualTo(audio.GetArrayLength()));
    for (var i = 0; i < audioPackets.Length; ++i) {
      Assert.That(audioPackets[i].PresentationTimestamp ?? -1, Is.EqualTo(audio[i].GetInt64()));
      Assert.That(audioPackets[i].Data.ToArray(), Is.EqualTo(File.ReadAllBytes(Path.Combine(output, $"audio-{i}.raw"))));
    }
  }
}
