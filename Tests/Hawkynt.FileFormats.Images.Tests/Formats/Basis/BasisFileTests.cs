using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Basis.Tests;

/// <summary>
/// The .basis container end to end: basisu-made fixtures decoded byte for byte against basisu's own
/// RGBA32 and half-float unpacking, the refusals, and the writer.
/// </summary>
[TestFixture]
public sealed class BasisFileTests {

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Basis", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  // stem, images, levels per image
  private static IEnumerable<TestCaseData> _LdrFixtures() {
    yield return new TestCaseData("uastc_rgba", 1, 1).SetName("UASTC LDR 4x4, RGBA 37x23");
    yield return new TestCaseData("uastc_mip", 1, 7).SetName("UASTC LDR 4x4, 7 mip levels");
    yield return new TestCaseData("uastc_array", 3, 1).SetName("UASTC LDR 4x4, 2D array of 3");
    yield return new TestCaseData("uastc_1x1", 1, 1).SetName("UASTC LDR 4x4, 1x1");
    yield return new TestCaseData("astc6x6", 1, 1).SetName("ASTC LDR 6x6, sRGB");
    yield return new TestCaseData("etc1s_cube", 6, 1).SetName("ETC1S cubemap");
    yield return new TestCaseData("etc1s_rgb", 1, 1).SetName("ETC1S RGB");
    yield return new TestCaseData("etc1s_alpha", 1, 1).SetName("ETC1S with alpha slices");
    yield return new TestCaseData("etc1s_mip", 1, 3).SetName("ETC1S, 3 mip levels");
    yield return new TestCaseData("etc1s_video", 4, 1).SetName("ETC1S video with P-frames");
  }

  [TestCaseSource(nameof(_LdrFixtures))]
  [Category("Integration")]
  public void Decode_MatchesBasisuUnpack(string stem, int images, int levels) {
    var file = BasisReader.FromBytes(_Bytes(stem + ".basis"));
    Assert.That(file.Images, Has.Count.EqualTo(images));
    for (var i = 0; i < images; ++i) {
      Assert.That(file.Images[i].Levels, Has.Length.EqualTo(levels));
      for (var l = 0; l < levels; ++l) {
        var expected = _Bytes($"{stem}.i{i}.l{l}.rgba");
        Assert.That(file.Images[i].Levels[l].Rgba, Is.EqualTo(expected), $"image {i} level {l}");
      }
    }
  }

  [TestCase("hdr4x4", TestName = "UASTC HDR 4x4 matches basisu's half-float unpack")]
  [TestCase("hdr6x6", TestName = "ASTC HDR 6x6 matches basisu's half-float unpack")]
  [Category("Integration")]
  public void DecodeHdr_MatchesBasisuUnpack(string stem) {
    var file = BasisReader.FromBytes(_Bytes(stem + ".basis"));
    var level = file.Images[0].Levels[0];
    Assert.Multiple(() => {
      Assert.That(level.IsHdr, Is.True);
      Assert.That(level.RgbaHalf, Is.EqualTo(_Bytes($"{stem}.i0.l0.rgbah")));
      var raw = BasisFile.ToRawImage(file);
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.RgbaF16));
      Assert.That((raw.Width, raw.Height), Is.EqualTo((19, 13)));
    });
  }

  [TestCase("hdr6x6i", "UASTC HDR 6x6 intermediate")]
  [TestCase("xuastc4x4", "XUASTC LDR")]
  [TestCase("xubc7", "XUBC7")]
  [Category("Unit")]
  public void SupercompressedBasisu2Streams_AreRefusedByName(string stem, string name)
    => Assert.That(() => BasisReader.FromBytes(_Bytes(stem + ".basis")),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains(name));

  [Test]
  [Category("Unit")]
  public void Detection_RecognisesBasisFiles() {
    foreach (var stem in new[] { "uastc_rgba", "etc1s_rgb", "hdr4x4" })
      Assert.That(FormatRegistry.DetectFromBytes(_Bytes(stem + ".basis")), Is.EqualTo(ImageFormat.Basis), stem);
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Jpeg)]
  [Category("Unit")]
  public void OtherFormatsRenamedToBasisAreRefused(ImageFormat other) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var bytes = FormatRegistry.Write(picture, other)!;
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.Basis));
      Assert.That(BasisFile.ReadImageInfo(bytes), Is.Null);
      Assert.Throws<InvalidDataException>(() => BasisReader.FromBytes(bytes));
    });
  }

  [TestCase("uastc_rgba")]
  [TestCase("uastc_mip")]
  [TestCase("uastc_array")]
  [TestCase("etc1s_cube")]
  [TestCase("etc1s_video")]
  [TestCase("hdr4x4")]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithTheFullDecode(string stem) {
    var bytes = _Bytes(stem + ".basis");
    var info = BasisFile.ReadImageInfo(bytes);
    var file = BasisReader.FromBytes(bytes);
    var first = BasisFile.ToRawImage(file);
    Assert.That(info, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(info!.Value.Width, Is.EqualTo(first.Width));
      Assert.That(info.Value.Height, Is.EqualTo(first.Height));
      Assert.That(info.Value.FrameCount, Is.EqualTo(BasisFile.ImageCount(file)));
    });
  }

  [Test]
  [Category("Unit")]
  public void MultiImage_EnumeratesImagesThenLevels() {
    var file = BasisReader.FromBytes(_Bytes("uastc_mip.basis"));
    Assert.That(BasisFile.ImageCount(file), Is.EqualTo(7));
    var sizes = Enumerable.Range(0, 7).Select(i => BasisFile.ToRawImage(file, i)).Select(r => (r.Width, r.Height)).ToArray();
    Assert.That(sizes, Is.EqualTo(new[] { (64, 40), (32, 20), (16, 10), (8, 5), (4, 2), (2, 1), (1, 1) }));
    Assert.That(() => BasisFile.ToRawImage(file, 7), Throws.InstanceOf<ArgumentOutOfRangeException>());

    var cube = BasisReader.FromBytes(_Bytes("etc1s_cube.basis"));
    Assert.That(cube.TextureType, Is.EqualTo(BasisTextureType.CubemapArray));
    Assert.That(BasisFile.ImageCount(cube), Is.EqualTo(6));
  }

  [TestCase(76, TestName = "Cut inside the header")]
  [TestCase(100, TestName = "Cut inside the slice descriptors")]
  [TestCase(-1, TestName = "Cut one byte short")]
  [Category("Unit")]
  public void Truncated_IsRefused(int length) {
    var bytes = _Bytes("uastc_rgba.basis");
    var cut = bytes[..(length < 0 ? bytes.Length + length : length)];
    Assert.Throws<InvalidDataException>(() => BasisReader.FromBytes(cut));
  }

  [Test]
  [Category("Unit")]
  public void HeaderCrcMismatch_IsRefused() {
    var bytes = _Bytes("uastc_rgba.basis");
    bytes[17] ^= 1; // a header byte inside the CRC-covered range (total images)
    Assert.That(() => BasisReader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("CRC"));
  }

  [Test]
  [Category("Unit")]
  public void DataCrcMismatch_IsRefused() {
    var bytes = _Bytes("uastc_rgba.basis");
    bytes[^1] ^= 0x40;
    Assert.That(() => BasisReader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("CRC"));
  }

  [Test]
  [Category("Unit")]
  public void OversizedSlice_IsRefused() {
    // Claim a 65535x65535 slice and re-seal both CRCs, so only the size check can object.
    var bytes = _Bytes("uastc_rgba.basis");
    var sliceTable = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(65));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sliceTable + 5), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sliceTable + 7), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sliceTable + 9), 0x4000);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sliceTable + 11), 0x4000);
    _Reseal(bytes);
    Assert.Throws<InvalidDataException>(() => BasisReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void OlderVersion_IsRefusedByName() {
    // basisu before 1.16 wrote version 0x10 files, a different layout this reader does not take on.
    var bytes = _Bytes("uastc_rgba.basis");
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 0x10);
    Assert.That(() => BasisReader.FromBytes(bytes), Throws.TypeOf<NotSupportedException>().With.Message.Contains("version 0x10"));
  }

  // Recomputes the data CRC (bytes 77 on, over data_size) and then the header CRC (bytes 8..77).
  private static void _Reseal(byte[] bytes) {
    var dataSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), BasisCrc16.Compute(bytes.AsSpan(77, dataSize)));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), BasisCrc16.Compute(bytes.AsSpan(8, 77 - 8)));
  }

  private static byte[] _Picture(int width, int height, bool alpha) {
    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 4;
        rgba[o] = (byte)(x * 255 / Math.Max(1, width - 1));
        rgba[o + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        rgba[o + 2] = (byte)((x * 7 + y * 13) & 0xFF);
        rgba[o + 3] = alpha ? (byte)(255 - x * 200 / Math.Max(1, width - 1)) : (byte)255;
      }

    return rgba;
  }

  private static double _MeanAbsoluteError(byte[] a, byte[] b) => a.Zip(b, static (x, y) => (double)Math.Abs(x - y)).Average();

  [TestCase(BasisTextureFormat.UastcLdr4x4, 1, 1, false)]
  [TestCase(BasisTextureFormat.UastcLdr4x4, 37, 23, false)]
  [TestCase(BasisTextureFormat.UastcLdr4x4, 37, 23, true)]
  [TestCase(BasisTextureFormat.UastcLdr4x4, 5, 3, true)]
  [TestCase(BasisTextureFormat.Etc1s, 1, 1, false)]
  [TestCase(BasisTextureFormat.Etc1s, 37, 23, false)]
  [TestCase(BasisTextureFormat.Etc1s, 29, 19, true)]
  [Category("Integration")]
  public void Write_RoundTripsCloselyAndReadsBackItsGeometry(BasisTextureFormat format, int width, int height, bool alpha) {
    var rgba = _Picture(width, height, alpha);
    var original = new BasisFile { Format = format, Images = [new BasisImage { Levels = [new BasisLevel { Width = width, Height = height, Rgba = rgba }] }] };
    var bytes = BasisWriter.ToBytes(original);
    var back = BasisReader.FromBytes(bytes);
    var level = back.Images[0].Levels[0];
    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(format));
      Assert.That((level.Width, level.Height), Is.EqualTo((width, height)));
      Assert.That(_MeanAbsoluteError(level.Rgba!, rgba), Is.LessThan(12), "block compression error");
      if (!alpha)
        Assert.That(level.Rgba!.Where(static (_, i) => i % 4 == 3), Is.All.EqualTo((byte)255));
    });
  }

  [Test]
  [Category("Integration")]
  public void Write_IsDeterministic() {
    var file = BasisFile.FromRawImage(new RawImage { Width = 13, Height = 9, Format = PixelFormat.Rgba32, PixelData = _Picture(13, 9, true) });
    var first = BasisWriter.ToBytes(file);
    var second = BasisWriter.ToBytes(file);
    Assert.That(second, Is.EqualTo(first));
  }

  [Test]
  [Category("Integration")]
  public void Write_MultiImageMipmappedArray_RoundTrips() {
    BasisImage Image(int seed) => new() {
      Levels = [
        new BasisLevel { Width = 10, Height = 6, Rgba = _Picture(10, 6, seed == 1) },
        new BasisLevel { Width = 5, Height = 3, Rgba = _Picture(5, 3, seed == 1) },
        new BasisLevel { Width = 2, Height = 1, Rgba = _Picture(2, 1, seed == 1) },
        new BasisLevel { Width = 1, Height = 1, Rgba = _Picture(1, 1, seed == 1) },
      ],
    };

    foreach (var format in new[] { BasisTextureFormat.UastcLdr4x4, BasisTextureFormat.Etc1s }) {
      var original = new BasisFile { Format = format, TextureType = BasisTextureType.Texture2DArray, Images = [Image(0), Image(1)] };
      var back = BasisReader.FromBytes(BasisWriter.ToBytes(original));
      Assert.That(back.TextureType, Is.EqualTo(BasisTextureType.Texture2DArray));
      Assert.That(BasisFile.ImageCount(back), Is.EqualTo(8), format.ToString());
      Assert.That(back.Images.SelectMany(static i => i.Levels).Select(static l => (l.Width, l.Height)),
        Is.EqualTo(original.Images.SelectMany(static i => i.Levels).Select(static l => (l.Width, l.Height))));
    }
  }

  [Test]
  [Category("Integration")]
  public void Write_Video_KeepsFrameTimingAndDecodes() {
    var frames = Enumerable.Range(0, 3).Select(f => {
      var rgba = _Picture(16, 16, false);
      for (var i = 0; i < 4 * 16; ++i)
        rgba[f * 64 + i] = 0xFF;
      return new BasisImage { Levels = [new BasisLevel { Width = 16, Height = 16, Rgba = rgba }] };
    }).ToArray();
    var original = new BasisFile { Format = BasisTextureFormat.Etc1s, TextureType = BasisTextureType.VideoFrames, MicrosecondsPerFrame = 33333, Images = frames };
    var back = BasisReader.FromBytes(BasisWriter.ToBytes(original));
    Assert.Multiple(() => {
      Assert.That(back.TextureType, Is.EqualTo(BasisTextureType.VideoFrames));
      Assert.That(back.MicrosecondsPerFrame, Is.EqualTo(33333));
      for (var f = 0; f < 3; ++f)
        Assert.That(_MeanAbsoluteError(back.Images[f].Levels[0].Rgba!, frames[f].Levels[0].Rgba!), Is.LessThan(12), $"frame {f}");
    });
  }

  [Test]
  [Category("Integration")]
  public void Metadata_RoundTrips() {
    var original = BasisFile.FromRawImage(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgba32, PixelData = _Picture(4, 4, false) }) with {
      Srgb = false,
      YFlipped = true,
      UserData0 = 0x12345678,
      UserData1 = 0x9ABCDEF0,
      KeyValues = [new BasisKeyValue("Author", "Hawkynt"u8.ToArray()), new BasisKeyValue("empty", [])],
    };
    var back = BasisReader.FromBytes(BasisWriter.ToBytes(original));
    Assert.Multiple(() => {
      Assert.That(back.Srgb, Is.False);
      Assert.That(back.YFlipped, Is.True);
      Assert.That(back.UserData0, Is.EqualTo(0x12345678u));
      Assert.That(back.UserData1, Is.EqualTo(0x9ABCDEF0u));
      Assert.That(back.KeyValues.Select(static kv => kv.Key), Is.EqualTo(new[] { "Author", "empty" }));
      Assert.That(back.KeyValues[0].Value, Is.EqualTo("Hawkynt"u8.ToArray()));
      Assert.That(back.KeyValues[1].Value, Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void Write_HdrIsRefusedByName() {
    var original = new BasisFile { Format = BasisTextureFormat.UastcHdr4x4, Images = [new BasisImage { Levels = [new BasisLevel { Width = 4, Height = 4, Rgba = new byte[64] }] }] };
    Assert.That(() => BasisWriter.ToBytes(original), Throws.TypeOf<NotSupportedException>().With.Message.Contains("UastcHdr4x4"));
  }

  [TestCase(BasisTextureFormat.UastcLdr4x4)]
  [TestCase(BasisTextureFormat.Etc1s)]
  [Category("Integration")]
  public void Basisu_DecodesWhatThisWriterWrote(BasisTextureFormat format) {
    var directory = Path.Combine(Path.GetTempPath(), "basis-oracle-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var rgba = _Picture(37, 23, alpha: true);
      var file = new BasisFile { Format = format, Images = [new BasisImage { Levels = [new BasisLevel { Width = 37, Height = 23, Rgba = rgba }] }] };
      var bytes = BasisWriter.ToBytes(file);
      var path = Path.Combine(directory, "probe.basis");
      File.WriteAllBytes(path, bytes);

      using (var validate = ExternalTool.StartOrIgnore("basisu", $"-validate \"{path}\"")) {
        var log = validate.StandardOutput.ReadToEnd() + validate.StandardError.ReadToEnd();
        validate.WaitForExit();
        Assert.That(validate.ExitCode, Is.Zero, log);
      }

      using (var unpack = ExternalTool.StartOrIgnore("basisu", $"-unpack -no_ktx -output_path \"{directory}\" \"{path}\"")) {
        var log = unpack.StandardOutput.ReadToEnd() + unpack.StandardError.ReadToEnd();
        unpack.WaitForExit();
        Assert.That(unpack.ExitCode, Is.Zero, log);
      }

      var png = Path.Combine(directory, "probe_unpacked_rgba_RGBA32_0_0000.png");
      var theirs = FormatRegistry.GetEntry(ImageFormat.Png)!.LoadRawImageFromBytes(File.ReadAllBytes(png))!.ToRgba32();
      var ours = BasisReader.FromBytes(bytes).Images[0].Levels[0].Rgba;
      Assert.That(theirs, Is.EqualTo(ours));
    } finally {
      Directory.Delete(directory, recursive: true);
    }
  }
}
