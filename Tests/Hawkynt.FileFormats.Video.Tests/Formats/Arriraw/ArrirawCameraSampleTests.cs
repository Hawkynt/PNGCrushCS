using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Arriraw;
using FileFormat.Core;
using FileFormat.Mxf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Arriraw;

[TestFixture]
public sealed class ArrirawCameraSampleTests {
  private static byte[] _Frame() {
    var bytes = new byte[4096 + 24 + 4];
    "ARRI"u8.CopyTo(bytes);
    new byte[] { 0x12, 0x34, 0x56, 0x78 }.CopyTo(bytes, 4);
    foreach (var (offset, value) in new (int, uint)[] {
      (8, 4096), (12, 3), (16, 60), (20, 8), (24, 2), (28, 1), (32, 1), (68, 4096), (72, 24), (84, 224),
      (92, 5600), (116, 800), (236, 1), (240, 4120), (244, 4), (352, 408), (420, 24000), (880, 116), (892, 50000),
    })
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    return bytes;
  }

  private static void _ReadAll(byte[] bytes) {
    var container = ArrirawContainer.FromBytes(bytes);
    _ = ArrirawContainer.Streams(container);
    _ = ArrirawContainer.Metadata(container);
    foreach (var packet in ArrirawContainer.ReadPackets(container))
      _ = packet.Data.Length;
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedFramesEitherReadOrRefuseCleanly() {
    var random = new Random(1555);
    var original = _Frame();
    for (var trial = 0; trial < 1500; ++trial) {
      var bytes = (byte[])original.Clone();
      if (trial % 3 == 0)
        bytes = bytes[..random.Next(bytes.Length)];
      else
        for (var flips = random.Next(1, 9); flips > 0; --flips)
          bytes[random.Next(bytes.Length)] ^= (byte)(1 << random.Next(8));
      if (trial % 5 == 0)
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * random.Next(Math.Min(bytes.Length, 1024) / 4)), uint.MaxValue - (uint)random.Next(16));
      try {
        _ReadAll(bytes);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  // Real ALEXA recordings are not redistributable; point ARRIRAW_SAMPLES at a directory holding .ari
  // frames and MXF clips (or their heads) with a sibling <clip>.frame0.bin, the first picture KLV value
  // extracted independently of this reader.
  [Test]
  [Category("Conformance")]
  public void CameraFilesMatchTheirIndependentlyExtractedPayloads() {
    var root = Environment.GetEnvironmentVariable("ARRIRAW_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set ARRIRAW_SAMPLES to a directory of real ARRIRAW .ari and .mxf files.");

    var checkedFiles = 0;
    foreach (var path in Directory.EnumerateFiles(root!, "*.ari").Order()) {
      var file = File.ReadAllBytes(path);
      var imageOffset = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(68));
      var imageSize = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(72));
      var container = ArrirawContainer.FromFile(new FileInfo(path));
      var stream = ArrirawContainer.Streams(container).Single();
      var packet = ArrirawContainer.ReadPackets(container).Single();
      Assert.Multiple(() => {
        Assert.That(stream.Width, Is.EqualTo(BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(20))), path);
        Assert.That(stream.Height, Is.EqualTo(BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(24))), path);
        Assert.That(packet.Data.ToArray(), Is.EqualTo(file.AsSpan(imageOffset, imageSize).ToArray()), path);
      });
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {stream.Width}x{stream.Height}, {packet.Data.Length} payload bytes match.");
      ++checkedFiles;
    }

    foreach (var path in Directory.EnumerateFiles(root!, "*.mxf").Order()) {
      var expected = path + ".frame0.bin";
      if (!File.Exists(expected))
        continue;
      var container = MxfContainer.FromFile(new FileInfo(path));
      var stream = MxfContainer.Streams(container).Single(static s => s.Kind == MediaStreamKind.Video);
      // Recordings written before RDD 54 (ALEXA Mini LF, for one) label descriptor, coding and essence
      // with ARRI-private 0f01 keys that no disclosure maps; they are not identified as ARRIRAW.
      if (stream.BitsPerPixel == 0) {
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: picture labels are not RDD 54 ({stream.CodecId}), skipped.");
        continue;
      }
      var packet = MxfContainer.ReadPackets(container).First(p => p.StreamIndex == stream.Index);
      var value = File.ReadAllBytes(expected);
      Assert.That(packet.ContainerPrivateData.ToArray().Concat(packet.Data.ToArray()), Is.EqualTo(value), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {stream.Codec} {stream.Width}x{stream.Height}, "
        + $"{packet.ContainerPrivateData.Length} padding + {packet.Data.Length} essence bytes match.");
      ++checkedFiles;
    }

    if (checkedFiles == 0)
      Assert.Inconclusive("ARRIRAW_SAMPLES holds no .ari or .mxf files with a .frame0.bin.");
  }
}
