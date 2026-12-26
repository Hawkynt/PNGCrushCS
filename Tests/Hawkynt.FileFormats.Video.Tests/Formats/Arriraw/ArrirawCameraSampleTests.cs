using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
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
      // A picture track whose labels are neither RDD 54 nor the ARRI-private ones mapped in MxfLabels.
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

  // Packed and HDE recordings of the same take, made by the camera; the digests are SHA-256 of the
  // first decoded mosaic (CFA16 little-endian), captured once from an independent decode of both
  // files that agreed sample for sample. The recordings are ARRI sample footage and stay local.
  private static readonly (string Packed, string Hde, int Width, int Height, int Bits, RawCfaPattern Phase, string Sha256)[] _Twins = [
    ("SM0001C024_231013_144155_a12SO.mxf", "SM0001C024_231013_144155_h12SO.mxf", 4608, 2592, 13, RawCfaPattern.Rggb,
      "6a54586f59572f3508c749ccb577e9f940445e1feaa9589e27d756fa51028d95"),
    ("F004C028_190925_MN99.ARRIRAW.mxf", "F004C028_190925_MN99.HDE.mxf", 3840, 2160, 12, RawCfaPattern.Gbrg,
      "3216878b914aae2ae22a89ebaeea7bcb937ab026ae67d54e2c0e056ed1528f6b"),
    ("M003C005_161207_R00H.ARRIRAW.mxf", "M003C005_161207_R00H.HDE.mxf", 2880, 1620, 12, RawCfaPattern.Bggr,
      "b9af6be4afb39e4aaa13a4287a4781d5d60e92aa9d41bdae76ad263f8d0c7be9"),
  ];

  [Test]
  [Category("Conformance")]
  public void CameraPackedAndHdeTwinsDecodeToTheSameMosaic() {
    var root = Environment.GetEnvironmentVariable("ARRIRAW_TWINS");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set ARRIRAW_TWINS to a directory of ARRI packed and HDE recordings of the same takes.");

    var checkedTwins = 0;
    foreach (var twin in _Twins) {
      var packedPath = Path.Combine(root!, twin.Packed);
      var hdePath = Path.Combine(root!, twin.Hde);
      if (!File.Exists(packedPath) || !File.Exists(hdePath))
        continue;
      var packed = _FirstFrame(packedPath);
      var hde = _FirstFrame(hdePath);
      Assert.Multiple(() => {
        Assert.That((packed.Width, packed.Height), Is.EqualTo((twin.Width, twin.Height)), twin.Packed);
        Assert.That(packed.CfaInfo, Is.EqualTo(new RawCfaInfo(twin.Phase, twin.Bits)), twin.Packed);
        Assert.That(hde.CfaInfo, Is.EqualTo(packed.CfaInfo), twin.Hde);
        Assert.That(Convert.ToHexStringLower(SHA256.HashData(packed.PixelData)), Is.EqualTo(twin.Sha256), twin.Packed);
        Assert.That(hde.PixelData.AsSpan().SequenceEqual(packed.PixelData), Is.True, twin.Hde);
      });

      // The HDE encoder must reproduce the camera's mosaic too, and no worse than twice its size.
      var encoded = ArrirawVideoEncoder.EncodeHde(packed, twin.Bits, twin.Phase);
      var camera = MxfContainer.ReadPackets(MxfContainer.FromFile(new FileInfo(hdePath))).First().Data.ToArray();
      var cameraSize = camera.Length;
      var differs = Enumerable.Range(0, Math.Min(camera.Length, encoded.Length)).Where(i => i is < 5 or > 8 && camera[i] != encoded[i]).Take(1).ToArray();
      TestContext.Out.WriteLine($"{twin.Hde}: re-encoded HDE {(differs.Length == 0 && camera.Length == encoded.Length ? "equals the camera's apart from the encoder ID" : $"first differs at byte {(differs.Length > 0 ? differs[0] : Math.Min(camera.Length, encoded.Length))}")}.");
      Assert.That(ArrirawHdeRoundTrip(encoded, packed), Is.True, twin.Packed);
      TestContext.Out.WriteLine($"{twin.Packed}: {twin.Width}x{twin.Height} {twin.Bits}-bit {twin.Phase}; packed, camera HDE ({cameraSize} B) "
        + $"and re-encoded HDE ({encoded.Length} B) agree.");
      Assert.That(encoded.Length, Is.LessThan(cameraSize * 2L));
      ++checkedTwins;
    }

    if (checkedTwins == 0)
      Assert.Inconclusive("ARRIRAW_TWINS holds none of the expected recordings.");
  }

  private static bool ArrirawHdeRoundTrip(byte[] encoded, RawImage original) {
    // 13-bit HDE is carried only in MXF, labelled by its RDD 54 coding UL.
    var twelve = original.CfaInfo!.Value.BitDepth == 12;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(twelve ? "AH12" : "AH13"),
      CodecId = twelve ? "ARRIRAW HDE" : "urn:smpte:ul:060e2b34.0401010d.04010201.02010202",
      Width = original.Width, Height = original.Height, BitsPerPixel = twelve ? 12 : 13,
    };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    return decoder.TryDecode(new(0, encoded), out var frame) && frame.PixelData.AsSpan().SequenceEqual(original.PixelData);
  }

  private static RawImage _FirstFrame(string path) {
    var container = MxfContainer.FromFile(new FileInfo(path));
    var stream = MxfContainer.Streams(container).Single(static s => s.Kind == MediaStreamKind.Video);
    var packet = MxfContainer.ReadPackets(container).First(p => p.StreamIndex == stream.Index);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True, path);
    return frame;
  }
}
