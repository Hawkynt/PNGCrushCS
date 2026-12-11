using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Ktx.Tests;

/// <summary>
/// KTX2 with BasisLZ, Zstandard and zlib supercompression and with UASTC / ETC1S / UASTC HDR payloads:
/// basisu- and KTX-Software-made fixtures decoded against those tools' own output, the data format
/// descriptor, KTXorientation and KTXswizzle, the refusals, and the writer.
/// </summary>
[TestFixture]
public sealed class Ktx2SupercompressionTests {

  private static string _Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Ktx", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static string _Expected(string stem, int level, int face, int layer) => $"{stem}.level_{level}_face_{face}_layer{layer:0000}.rgba";

  // file, levels, layers, faces, scheme, expected-stem (null: the 37x23 source picture)
  private static IEnumerable<TestCaseData> _Fixtures() {
    yield return new TestCaseData("etc1s_rgba", 1, 1, 1, 1, "etc1s_rgba").SetName("BasisLZ ETC1S with alpha");
    yield return new TestCaseData("etc1s_mip", 7, 1, 1, 1, "etc1s_mip").SetName("BasisLZ ETC1S, 7 levels");
    yield return new TestCaseData("etc1s_video", 1, 4, 1, 1, "etc1s_video").SetName("BasisLZ ETC1S video, 4 frames");
    yield return new TestCaseData("uastc_raw", 1, 1, 1, 0, "uastc_raw").SetName("UASTC, no supercompression");
    yield return new TestCaseData("uastc_zstd", 1, 1, 1, 2, "uastc_zstd").SetName("UASTC, Zstandard");
    yield return new TestCaseData("uastc_zlib", 1, 1, 1, 3, "uastc_raw").SetName("UASTC, zlib (ktx deflate)");
    yield return new TestCaseData("uastc_cube", 1, 1, 6, 2, "uastc_cube").SetName("UASTC cubemap, Zstandard");
    yield return new TestCaseData("rgba8_plain", 1, 1, 1, 0, null).SetName("R8G8B8A8_SRGB, no supercompression");
    yield return new TestCaseData("rgba8_zlib", 1, 1, 1, 3, null).SetName("R8G8B8A8_SRGB, zlib (ktx deflate)");
    yield return new TestCaseData("rgba8_zstd", 1, 1, 1, 2, null).SetName("R8G8B8A8_SRGB, Zstandard (ktx deflate)");
  }

  [TestCaseSource(nameof(_Fixtures))]
  [Category("Integration")]
  public void Decode_MatchesTheOracle(string stem, int levels, int layers, int faces, int scheme, string? expectedStem) {
    var file = KtxReader.FromBytes(_Bytes(stem + ".ktx2"));
    Assert.That(file.SupercompressionScheme, Is.EqualTo(scheme));
    Assert.That(KtxFile.ImageCount(file), Is.EqualTo(levels * layers * faces));

    var index = 0;
    for (var level = 0; level < levels; ++level)
      for (var layer = 0; layer < layers; ++layer)
        for (var face = 0; face < faces; ++face, ++index) {
          var raw = KtxFile.ToRawImage(file, index);
          var expected = expectedStem == null ? _Bytes("rgba37x23.source.rgba") : _Bytes(_Expected(expectedStem, level, face, layer));
          Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgba32));
          Assert.That(raw.PixelData, Is.EqualTo(expected), $"level {level} layer {layer} face {face}");
        }
  }

  [Test]
  [Category("Integration")]
  public void UastcHdr_DecodesToBasisusHalfFloats() {
    var file = KtxReader.FromBytes(_Bytes("hdr4x4.ktx2"));
    var raw = KtxFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(file.VkFormat, Is.EqualTo(1000066000));
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.RgbaF16));
      Assert.That(raw.PixelData, Is.EqualTo(_Bytes("hdr4x4.level_0_face_0_layer0000.rgbah")));
    });
  }

  [TestCase("etc1s_rgba", Ktx2DataFormatDescriptor.ModelEtc1s, true)]
  [TestCase("etc1s_mip", Ktx2DataFormatDescriptor.ModelEtc1s, false)]
  [TestCase("uastc_zstd", Ktx2DataFormatDescriptor.ModelUastc, true)]
  [TestCase("uastc_cube", Ktx2DataFormatDescriptor.ModelUastc, false)]
  [TestCase("hdr4x4", Ktx2DataFormatDescriptor.ModelUastcHdr4x4, false)]
  [TestCase("rgba8_plain", Ktx2DataFormatDescriptor.ModelRgbsda, true)]
  [Category("Unit")]
  public void DataFormatDescriptor_IsParsed(string stem, int model, bool alpha) {
    var dfd = Ktx2DataFormatDescriptor.Parse(KtxReader.FromBytes(_Bytes(stem + ".ktx2")).DataFormatDescriptor!);
    Assert.Multiple(() => {
      Assert.That(dfd.ColorModel, Is.EqualTo(model));
      Assert.That(dfd.HasAlpha, Is.EqualTo(alpha));
      Assert.That(dfd.ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes(stem + ".ktx2")).DataFormatDescriptor!), "re-serialises unchanged");
    });
  }

  [Test]
  [Category("Unit")]
  public void DataFormatDescriptors_ThisWriterBuilds_AreBasisusOwn() {
    Assert.Multiple(() => {
      Assert.That(Ktx2DataFormatDescriptor.ForEtc1s(hasAlpha: true, srgb: true).ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes("etc1s_rgba.ktx2")).DataFormatDescriptor!));
      Assert.That(Ktx2DataFormatDescriptor.ForEtc1s(hasAlpha: false, srgb: true).ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes("etc1s_mip.ktx2")).DataFormatDescriptor!));
      Assert.That(Ktx2DataFormatDescriptor.ForUastc(hasAlpha: true, srgb: true).ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes("uastc_raw.ktx2")).DataFormatDescriptor!));
      Assert.That(Ktx2DataFormatDescriptor.ForUastc(hasAlpha: false, srgb: true).ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes("uastc_cube.ktx2")).DataFormatDescriptor!));
      Assert.That(Ktx2DataFormatDescriptor.ForUnorm8(4, srgb: true).ToBytes(), Is.EqualTo(KtxReader.FromBytes(_Bytes("rgba8_plain.ktx2")).DataFormatDescriptor!));
    });
  }

  [TestCase("etc1s_video")]
  [TestCase("uastc_cube")]
  [TestCase("etc1s_mip")]
  [TestCase("hdr4x4")]
  [TestCase("rgba8_zlib")]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithTheFullDecode(string stem) {
    var bytes = _Bytes(stem + ".ktx2");
    var info = KtxFile.ReadImageInfo(bytes);
    var file = KtxReader.FromBytes(bytes);
    var first = KtxFile.ToRawImage(file);
    Assert.That(info, Is.Not.Null);
    Assert.Multiple(() => {
      Assert.That(info!.Value.Width, Is.EqualTo(first.Width));
      Assert.That(info.Value.Height, Is.EqualTo(first.Height));
      Assert.That(info.Value.FrameCount, Is.EqualTo(KtxFile.ImageCount(file)));
    });
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Jpeg)]
  [Category("Unit")]
  public void OtherFormatsRenamedToKtx2AreRefused(ImageFormat other) {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[8 * 8 * 3] };
    var bytes = FormatRegistry.Write(picture, other)!;
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.Ktx));
      Assert.That(KtxFile.ReadImageInfo(bytes), Is.Null);
      Assert.Throws<InvalidDataException>(() => KtxReader.FromBytes(bytes));
    });
  }

  [Test]
  [Category("Unit")]
  public void Detection_RecognisesKtx2() {
    foreach (var stem in new[] { "etc1s_rgba", "uastc_zstd", "rgba8_zlib" })
      Assert.That(FormatRegistry.DetectFromBytes(_Bytes(stem + ".ktx2")), Is.EqualTo(ImageFormat.Ktx), stem);
  }

  [TestCase("uastc_zstd", 100, TestName = "Cut inside the level index")]
  [TestCase("uastc_zstd", -1, TestName = "Zstandard level cut one byte short")]
  [TestCase("rgba8_zlib", -10, TestName = "zlib level cut ten bytes short")]
  [TestCase("etc1s_rgba", 300, TestName = "BasisLZ cut inside the global data")]
  [Category("Unit")]
  public void Truncated_IsRefused(string stem, int length) {
    var bytes = _Bytes(stem + ".ktx2");
    var cut = bytes[..(length < 0 ? bytes.Length + length : length)];
    Assert.Throws<InvalidDataException>(() => KtxFile.ToRawImage(KtxReader.FromBytes(cut)));
  }

  private static long _LevelOffset(byte[] bytes, int level) => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(80 + level * 24));

  [TestCase("uastc_zstd")]
  [TestCase("rgba8_zlib")]
  [Category("Unit")]
  public void CorruptSupercompressedLevel_IsRefused(string stem) {
    var bytes = _Bytes(stem + ".ktx2");
    var offset = (int)_LevelOffset(bytes, 0);
    for (var i = 0; i < 8; ++i)
      bytes[offset + 4 + i] ^= 0xA5;
    Assert.Throws<InvalidDataException>(() => KtxFile.ToRawImage(KtxReader.FromBytes(bytes)));
  }

  [Test]
  [Category("Unit")]
  public void LyingUncompressedLength_IsRefused() {
    var bytes = _Bytes("uastc_zstd.ktx2");
    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(80 + 16), 961);
    Assert.Throws<InvalidDataException>(() => KtxReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void HugeUncompressedLength_IsRefusedBeforeInflating() {
    var bytes = _Bytes("uastc_zstd.ktx2");
    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(80 + 16), 1L << 40);
    Assert.Throws<InvalidDataException>(() => KtxReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void OversizedTexture_IsRefused() {
    var bytes = _Bytes("uastc_raw.ktx2");
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), 1 << 20);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 1 << 20);
    Assert.Throws<InvalidDataException>(() => KtxReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void BasisLzGlobalDataOfTheWrongSize_IsRefused() {
    var bytes = _Bytes("etc1s_mip.ktx2");
    // One image fewer than the seven levels hold: the descriptor table no longer fits the global data.
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), 6);
    Assert.Throws<InvalidDataException>(() => KtxReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void UnknownSupercompressionScheme_IsRefusedByNumber() {
    var bytes = _Bytes("uastc_raw.ktx2");
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(44), 4);
    Assert.That(() => KtxReader.FromBytes(bytes), Throws.TypeOf<NotSupportedException>().With.Message.Contains("scheme 4"));
  }

  [Test]
  [Category("Unit")]
  public void UastcHdr6x6Intermediate_IsRefusedByName() {
    var file = KtxReader.FromBytes(_Bytes("uastc_raw.ktx2"));
    var dfd = Ktx2DataFormatDescriptor.Parse(file.DataFormatDescriptor!) with { ColorModel = Ktx2DataFormatDescriptor.ModelUastcHdr6x6 };
    var modified = file with { DataFormatDescriptor = dfd.ToBytes() };
    Assert.That(() => KtxFile.ToRawImage(modified), Throws.TypeOf<NotSupportedException>().With.Message.Contains("UASTC HDR 6x6"));
  }

  private static RawImage _Picture(int width, int height, bool alpha) {
    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 4;
        rgba[o] = (byte)(x * 255 / Math.Max(1, width - 1));
        rgba[o + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        rgba[o + 2] = (byte)((x * 11 + y * 5) & 0xFF);
        rgba[o + 3] = alpha ? (byte)(x * 255 / Math.Max(1, width - 1)) : (byte)255;
      }

    return new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  private static RawImage[] _Chain(int width, int height, bool alpha) {
    var levels = new List<RawImage>();
    for (var level = 0; ; ++level) {
      int w = Math.Max(1, width >> level), h = Math.Max(1, height >> level);
      levels.Add(_Picture(w, h, alpha));
      if (w == 1 && h == 1)
        break;
    }

    return levels.ToArray();
  }

  private static double _MeanAbsoluteError(byte[] a, byte[] b) => a.Zip(b, static (x, y) => (double)Math.Abs(x - y)).Average();

  [TestCase(Ktx2SupercompressionScheme.None)]
  [TestCase(Ktx2SupercompressionScheme.Zstandard)]
  [TestCase(Ktx2SupercompressionScheme.Zlib)]
  [Category("Integration")]
  public void WriteUastc_EverySchemeDecodesToTheSamePixels(int scheme) {
    var chain = _Chain(21, 11, alpha: true);
    var file = KtxFile.CreateUastc(chain, scheme);
    var back = KtxReader.FromBytes(KtxWriter.ToBytes(file));
    var plain = KtxReader.FromBytes(KtxWriter.ToBytes(KtxFile.CreateUastc(chain, Ktx2SupercompressionScheme.None)));
    Assert.That(back.SupercompressionScheme, Is.EqualTo(scheme));
    Assert.That(KtxFile.ImageCount(back), Is.EqualTo(chain.Length));
    for (var i = 0; i < chain.Length; ++i) {
      var raw = KtxFile.ToRawImage(back, i);
      Assert.That((raw.Width, raw.Height), Is.EqualTo((chain[i].Width, chain[i].Height)));
      Assert.That(raw.PixelData, Is.EqualTo(KtxFile.ToRawImage(plain, i).PixelData), $"level {i}");
      Assert.That(_MeanAbsoluteError(raw.PixelData, chain[i].PixelData), Is.LessThan(10), $"level {i}");
    }
  }

  [TestCase(1, 1, false)]
  [TestCase(37, 23, false)]
  [TestCase(29, 19, true)]
  [Category("Integration")]
  public void WriteEtc1s_RoundTripsCloselyThroughBasisLz(int width, int height, bool alpha) {
    var chain = _Chain(width, height, alpha);
    var bytes = KtxWriter.ToBytes(KtxFile.CreateEtc1s(chain));
    var back = KtxReader.FromBytes(bytes);
    Assert.That(back.SupercompressionScheme, Is.EqualTo(Ktx2SupercompressionScheme.BasisLz));
    Assert.That(Ktx2DataFormatDescriptor.Parse(back.DataFormatDescriptor!).HasAlpha, Is.EqualTo(alpha));
    for (var i = 0; i < chain.Length; ++i) {
      // ETC1S is one colour line per 4x4 block, so a level smaller than 8x8 squeezes the whole two-axis gradient
      // into one or two blocks; basisu -etc1s -q 255 itself lands at MAE 35.5 on the 4x2 level and 38.7 on the 3x2 one with alpha.
      var small = chain[i].Width < 8 || chain[i].Height < 8;
      Assert.That(_MeanAbsoluteError(KtxFile.ToRawImage(back, i).PixelData, chain[i].PixelData), Is.LessThan(small ? 48 : 24), $"level {i}");
    }
  }

  [TestCase(Ktx2SupercompressionScheme.Zlib)]
  [TestCase(Ktx2SupercompressionScheme.Zstandard)]
  [Category("Integration")]
  public void Supercompressing_AnExistingFile_KeepsItsPixels(int scheme) {
    var plain = KtxReader.FromBytes(_Bytes("rgba8_plain.ktx2"));
    var bytes = KtxWriter.ToBytes(plain with { SupercompressionScheme = scheme });
    var back = KtxReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(back.SupercompressionScheme, Is.EqualTo(scheme));
      Assert.That(bytes.Length, Is.LessThan(_Bytes("rgba8_plain.ktx2").Length + 64));
      Assert.That(KtxFile.ToRawImage(back).PixelData, Is.EqualTo(_Bytes("rgba37x23.source.rgba")));
    });
  }

  [Test]
  [Category("Integration")]
  public void Rewriting_ABasisuFile_KeepsEveryImage() {
    foreach (var stem in new[] { "etc1s_video", "uastc_cube", "etc1s_mip", "hdr4x4" }) {
      var original = KtxReader.FromBytes(_Bytes(stem + ".ktx2"));
      var back = KtxReader.FromBytes(KtxWriter.ToBytes(original));
      Assert.That(KtxFile.ImageCount(back), Is.EqualTo(KtxFile.ImageCount(original)), stem);
      for (var i = 0; i < KtxFile.ImageCount(original); ++i)
        Assert.That(KtxFile.ToRawImage(back, i).PixelData, Is.EqualTo(KtxFile.ToRawImage(original, i).PixelData), $"{stem} image {i}");
    }
  }

  private static KtxFile _WithKeys(KtxFile file, params (string Key, string Value)[] entries)
    => file with { KeyValues = entries.Select(static e => new KtxKeyValue { Key = e.Key, Value = Encoding.UTF8.GetBytes(e.Value + "\0") }).ToList() };

  [Test]
  [Category("Integration")]
  public void KeyValueData_RoundTripsSortedByKey() {
    var file = _WithKeys(KtxFile.CreateUastc([_Picture(8, 8, false)]), ("zeta", "last"), ("KTXwriter", "probe"), ("KTXorientation", "rd"));
    var back = KtxReader.FromBytes(KtxWriter.ToBytes(file));
    Assert.That(back.KeyValues!.Select(static kv => kv.Key), Is.EqualTo(new[] { "KTXorientation", "KTXwriter", "zeta" }));
    Assert.That(back.KeyValues!.Single(static kv => kv.Key == "zeta").Value, Is.EqualTo("last\0"u8.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void KtxSwizzle_IsApplied() {
    var plain = KtxReader.FromBytes(_Bytes("rgba8_plain.ktx2"));
    var source = _Bytes("rgba37x23.source.rgba");
    var swizzled = KtxFile.ToRawImage(_WithKeys(plain, ("KTXswizzle", "bgr1"))).PixelData;
    for (var p = 0; p < source.Length; p += 4)
      Assert.That(swizzled[p..(p + 4)], Is.EqualTo(new[] { source[p + 2], source[p + 1], source[p], (byte)255 }), $"pixel {p / 4}");
  }

  [Test]
  [Category("Unit")]
  public void KtxOrientation_BottomUp_IsTurnedTopDown() {
    var plain = KtxReader.FromBytes(_Bytes("rgba8_plain.ktx2"));
    var source = _Bytes("rgba37x23.source.rgba");
    var turned = KtxFile.ToRawImage(_WithKeys(plain, ("KTXorientation", "ru"))).PixelData;
    var stride = 37 * 4;
    for (var y = 0; y < 23; ++y)
      Assert.That(turned.AsSpan(y * stride, stride).ToArray(), Is.EqualTo(source.AsSpan((22 - y) * stride, stride).ToArray()), $"row {y}");
    Assert.That(KtxFile.ToRawImage(_WithKeys(plain, ("KTXorientation", "rd"))).PixelData, Is.EqualTo(source));
  }

  [Test]
  [Category("Unit")]
  public void CreateUastc_RefusesBasisLz() =>
    Assert.That(() => KtxFile.CreateUastc([_Picture(4, 4, false)], Ktx2SupercompressionScheme.BasisLz), Throws.TypeOf<NotSupportedException>());

  [Test]
  [Category("Unit")]
  public void CreateUastc_RefusesABrokenMipChain() =>
    Assert.That(() => KtxFile.CreateUastc([_Picture(8, 8, false), _Picture(3, 4, false)]), Throws.ArgumentException);

  private static string _Run(string tool, string arguments, out int exitCode) {
    using var process = ExternalTool.StartOrIgnore(tool, arguments);
    var log = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
    process.WaitForExit();
    exitCode = process.ExitCode;
    return log;
  }

  [TestCase("uastc-none")]
  [TestCase("uastc-zstd")]
  [TestCase("uastc-zlib")]
  [TestCase("etc1s")]
  [Category("Integration")]
  public void KtxValidate_AcceptsWhatThisWriterWrote(string kind) {
    var chain = _Chain(37, 23, alpha: true);
    var file = kind switch {
      "uastc-none" => KtxFile.CreateUastc(chain, Ktx2SupercompressionScheme.None),
      "uastc-zstd" => KtxFile.CreateUastc(chain, Ktx2SupercompressionScheme.Zstandard),
      "uastc-zlib" => KtxFile.CreateUastc(chain, Ktx2SupercompressionScheme.Zlib),
      _ => KtxFile.CreateEtc1s(chain),
    };

    var directory = Path.Combine(Path.GetTempPath(), "ktx2-oracle-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var bytes = KtxWriter.ToBytes(_WithKeys(file, ("KTXwriter", "Hawkynt.FileFormats.Images")));
      var path = Path.Combine(directory, "probe.ktx2");
      File.WriteAllBytes(path, bytes);

      var log = _Run("ktx", $"validate \"{path}\"", out var exitCode);
      Assert.That(exitCode, Is.Zero, log);

      // basisu's transcoder stops at Zstandard, so KTX-Software inflates the zlib file and re-supercompresses it first.
      if (file.SupercompressionScheme == Ktx2SupercompressionScheme.Zlib) {
        var zstd = Path.Combine(directory, "probe-zstd.ktx2");
        log = _Run("ktx", $"deflate --zstd 5 \"{path}\" \"{zstd}\"", out exitCode);
        Assert.That(exitCode, Is.Zero, log);
        File.Move(zstd, path, overwrite: true);
      }

      // basisu decodes it too, level for level, to exactly what this reader decodes.
      log = _Run("basisu", $"-unpack -no_ktx -output_path \"{directory}\" \"{path}\"", out exitCode);
      Assert.That(exitCode, Is.Zero, log);
      var ours = KtxReader.FromBytes(bytes);
      for (var level = 0; level < chain.Length; ++level) {
        var png = Path.Combine(directory, $"probe_unpacked_rgba_RGBA32_level_{level}_face_0_layer0000.png");
        var theirs = FormatRegistry.GetEntry(ImageFormat.Png)!.LoadRawImageFromBytes(File.ReadAllBytes(png))!.ToRgba32();
        Assert.That(theirs, Is.EqualTo(KtxFile.ToRawImage(ours, level).PixelData), $"level {level}");
      }
    } finally {
      Directory.Delete(directory, recursive: true);
    }
  }
}
