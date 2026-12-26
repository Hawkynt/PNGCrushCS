using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Arriraw;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Arriraw;

[TestFixture]
public sealed class ArrirawWriterTests {
  private static RawImage _Mosaic(int width, int height, int seed, RawCfaPattern phase = RawCfaPattern.Grbg, int precision = 12) {
    var random = new Random(seed);
    var data = new byte[width * height * 2];
    for (var i = 0; i < width * height; ++i) {
      // Smooth ramps with noise, saturated corners and the full code range, so every group encoding occurs.
      var x = i % width;
      var value = (i % 97) switch {
        0 => 0,
        1 => (1 << precision) - 1,
        _ => Math.Clamp(256 + x * 3 + random.Next(-40, 41) + (i / width % 7 == 0 ? random.Next(2000) : 0), 0, (1 << precision) - 1),
      };
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)value);
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Cfa16, CfaInfo = new(phase, precision), PixelData = data };
  }

  private static MediaStreamInfo _Stream(string tag, string id, int width, int height, int bits = 12) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), CodecId = id,
    Width = width, Height = height, BitsPerPixel = bits, TimeBase = new(1, 24), FrameRate = new(24, 1),
  };

  [Test]
  [Category("Unit")]
  public void NewPackedFrameReadsBackAsTheSamePacketAndSamples() {
    var mosaic = _Mosaic(64, 6, 1);
    var encoder = ArrirawVideoEncoder.Create(_Stream("AR12", "ARRIRAW", 64, 6));
    Assert.That(encoder.TryEncode(mosaic, 0, out var packet), Is.True);
    var file = VideoIO.Mux<ArrirawWriter>([encoder.DescribeStream()], [packet]);

    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Arriraw));
    var container = ArrirawContainer.FromBytes(file);
    var stream = ArrirawContainer.Streams(container).Single();
    var read = ArrirawContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That((stream.Codec, stream.CodecId, stream.Width, stream.Height), Is.EqualTo((CodecTag.FromCharacters("AR12"), "ARRIRAW", 64, 6)));
      Assert.That(read.Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
      Assert.That(container.FirstFrame.ExposureIndex, Is.Null, "No camera setting is invented.");
      Assert.That(VideoFormatRegistry.DecodeFrames(file).Single().Image.PixelData, Is.EqualTo(mosaic.PixelData));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void PacketCopyRemuxReproducesTheFrameFileByteForByte(bool hde) {
    var original = hde ? ArrirawContainerTests.HdeFrame() : ArrirawContainerTests.Frame();
    var container = ArrirawContainer.FromBytes(original);
    var copy = VideoIO.Mux<ArrirawWriter>(ArrirawContainer.Streams(container), ArrirawContainer.ReadPackets(container).ToArray());
    Assert.That(copy, Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void AResizedImageCannotDisplaceAKeptLookCurve() {
    var container = ArrirawContainer.FromBytes(ArrirawContainerTests.Frame());
    var packet = ArrirawContainer.ReadPackets(container).Single();
    var writer = ArrirawWriter.Create(ArrirawContainer.Streams(container), new());
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packet with { Data = new byte[36] }));
  }

  [TestCase(RawCfaPattern.Grbg)]
  [TestCase(RawCfaPattern.Rggb)]
  [Category("Unit")]
  public void NewHdeFrameIsWrittenAsArxAndDecodesLosslessly(RawCfaPattern phase) {
    var mosaic = _Mosaic(70, 10, 2, phase);
    var encoder = ArrirawVideoEncoder.Create(_Stream("AH12", "ARRIRAW HDE", 70, 10));
    Assert.That(encoder.TryEncode(mosaic, 0, out var packet), Is.True);
    var file = VideoIO.Mux<ArrirawWriter>([encoder.DescribeStream()], [packet]);

    Assert.That(file.AsSpan(0, 4).ToArray(), Is.EqualTo("CDXA"u8.ToArray()));
    var container = ArrirawContainer.FromBytes(file);
    Assert.That(ArrirawContainer.Streams(container).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("AH12")));
    var frame = VideoFormatRegistry.DecodeFrames(file).Single().Image;
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(phase, 12)));
    Assert.That(frame.PixelData, Is.EqualTo(mosaic.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AClipIsWrittenAsANumberedSequenceThatReadsBack() {
    var encoder = ArrirawVideoEncoder.Create(_Stream("AR12", "ARRIRAW", 16, 2));
    var packets = Enumerable.Range(0, 3).Select(i => {
      Assert.That(encoder.TryEncode(_Mosaic(16, 2, 10 + i), i, out var packet), Is.True);
      return packet;
    }).ToArray();
    var writer = ArrirawWriter.Create([encoder.DescribeStream()], new());
    foreach (var packet in packets)
      writer.WritePacket(packet);

    Assert.Throws<NotSupportedException>(() => writer.Finish());
    Assert.Throws<ArgumentException>(() => writer.FinishFiles("clip.ari"));
    Assert.Throws<ArgumentException>(() => writer.FinishFiles("clip.8.ari"));
    var files = writer.FinishFiles("A001C001.0000098.ari");
    Assert.That(files.Select(f => f.Name), Is.EqualTo(new[] { "A001C001.0000098.ari", "A001C001.0000099.ari", "A001C001.0000100.ari" }));

    var folder = Directory.CreateTempSubdirectory("arriraw-sequence-");
    try {
      foreach (var file in files)
        File.WriteAllBytes(Path.Combine(folder.FullName, file.Name), file.Data);
      var sequence = ArrirawContainer.FromSequence(new(Path.Combine(folder.FullName, files[0].Name)));
      Assert.That(ArrirawContainer.ReadPackets(sequence).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    } finally {
      folder.Delete(true);
    }
  }

  [TestCase("AR13", "ARRIRAW", 12)]
  [TestCase("AR12", "ARRIRAW", 13)]
  [TestCase("AH13", "ARRIRAW HDE", 12)]
  [Category("Unit")]
  public void EssenceOnlyMxfCanCarryIsRefused(string tag, string id, int bits)
    => Assert.Throws<NotSupportedException>(() => ArrirawWriter.Create([_Stream(tag, id, 16, 2, bits)], new()));

  [Test]
  [Category("Unit")]
  public void APacketThatIsNotAFrameOfTheStreamIsRefused() {
    var writer = ArrirawWriter.Create([_Stream("AR12", "ARRIRAW", 16, 2)], new());
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[47])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[48], ContainerPrivateData: new byte[100])));
  }

  // dcraw 9.28 (Dave Coffin) reads legacy ARI frames; point DCRAW_EXECUTABLE at a build of it.
  [Test]
  [Category("ExternalTool")]
  public void DcrawReadsTheWrittenFramesSamples() {
    var dcraw = Environment.GetEnvironmentVariable("DCRAW_EXECUTABLE");
    if (string.IsNullOrWhiteSpace(dcraw) || !File.Exists(dcraw))
      Assert.Inconclusive("Set DCRAW_EXECUTABLE to a dcraw build that reads ARRIRAW.");

    var mosaic = _Mosaic(1920, 1080, 3);
    var encoder = ArrirawVideoEncoder.Create(_Stream("AR12", "ARRIRAW", 1920, 1080));
    Assert.That(encoder.TryEncode(mosaic, 0, out var packet), Is.True);
    var folder = Directory.CreateTempSubdirectory("arriraw-dcraw-");
    try {
      var path = Path.Combine(folder.FullName, "written.ari");
      File.WriteAllBytes(path, VideoIO.Mux<ArrirawWriter>([encoder.DescribeStream()], [packet]));
      var start = new ProcessStartInfo(dcraw!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      foreach (var argument in new[] { "-D", "-4", "-c", path })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start)!;
      using var output = new MemoryStream();
      process.StandardOutput.BaseStream.CopyTo(output);
      Assert.That(process.WaitForExit(60_000), Is.True);
      Assert.That(process.ExitCode, Is.Zero, process.StandardError.ReadToEnd());

      var pgm = output.ToArray();
      var header = "P5\n1920 1080\n65535\n"u8.ToArray();
      Assert.That(pgm.AsSpan(0, header.Length).ToArray(), Is.EqualTo(header));
      var samples = pgm.AsSpan(header.Length);
      Assert.That(samples.Length, Is.EqualTo(mosaic.PixelData.Length));
      for (var i = 0; i < 1920 * 1080; ++i)
        if (BinaryPrimitives.ReadUInt16BigEndian(samples[(i * 2)..]) != BinaryPrimitives.ReadUInt16LittleEndian(mosaic.PixelData.AsSpan(i * 2)))
          Assert.Fail($"dcraw reads sample {i} differently.");
    } finally {
      folder.Delete(true);
    }
  }
}
