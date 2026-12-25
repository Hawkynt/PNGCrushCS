using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Gx2;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Gtx.Tests;

[TestFixture]
public sealed class GtxTests {

  /// <summary>The 40x24 gradient the GTX-Extractor fixtures were made from (as a BGRA DDS).</summary>
  private static byte[] _Gradient40x24() {
    var data = new byte[40 * 24 * 4];
    for (var y = 0; y < 24; ++y)
      for (var x = 0; x < 40; ++x) {
        var i = (y * 40 + x) * 4;
        data[i] = (byte)(x * 6);
        data[i + 1] = (byte)(y * 10);
        data[i + 2] = (byte)(x * y * 3 + 17);
        data[i + 3] = (byte)(255 - 5 * (x + y));
      }

    return data;
  }

  /// <summary>The 64x32 gradient of the mip chain fixtures.</summary>
  private static byte[] _Gradient64x32() {
    var data = new byte[64 * 32 * 4];
    for (var y = 0; y < 32; ++y)
      for (var x = 0; x < 64; ++x) {
        var i = (y * 64 + x) * 4;
        data[i] = (byte)(x * 4);
        data[i + 1] = (byte)(y * 8);
        data[i + 2] = (byte)(x * y + 40);
        data[i + 3] = (byte)(255 - 3 * (x + y));
      }

    return data;
  }

  internal static byte[] Unzip(string base64) {
    using var input = new GZipStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
    using var output = new MemoryStream();
    input.CopyTo(output);
    return output.ToArray();
  }

  internal static string Fixture(string name) => (string)typeof(GtxExtractorFixtures).GetField(name)!.GetValue(null)!;

  private static string _Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm1))]
  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm2))]
  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm4S0))]
  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm4S5))]
  [TestCase(nameof(GtxExtractorFixtures.Bc1Tm4S0))]
  [TestCase(nameof(GtxExtractorFixtures.Bc3Tm4S3))]
  [TestCase(nameof(GtxExtractorFixtures.Bc3Tm16))]
  [TestCase(nameof(GtxExtractorFixtures.Bc3MipsTm4S2))]
  [TestCase(nameof(GtxExtractorFixtures.Rgba8Mips))]
  public void GivenExtractorTexture_WhenWrittenAsGtx_ThenTheBlocksMatch(string name) {
    var expected = Unzip(Fixture(name));
    Assert.That(GtxFile.ToBytes(GtxFile.FromSpan(expected)), Is.EqualTo(expected));
  }

  [TestCase(6u, 0u, 0xAu, false)]
  [TestCase(6u, 1u, 0xBu, true)]
  [TestCase(7u, 1u, 0xBu, true)]
  public void GivenTwoSurfaces_WhenWrittenInTheRequestedDialect_ThenBothAreReadable(uint major, uint minor, uint type, bool align) {
    var first = GtxFile.FromSpan(Unzip(GtxExtractorFixtures.Rgba8Tm2)).Surfaces[0];
    var second = GtxFile.FromSpan(Unzip(GtxExtractorFixtures.Bc3MipsTm4S2)).Surfaces[0];
    var expected = new GtxFile { MajorVersion = major, MinorVersion = minor, AlignBlocks = align, Surfaces = [first, second] };
    var bytes = GtxFile.ToBytes(expected);
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0x30)), Is.EqualTo(type));
    var decoded = GtxFile.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(decoded.MajorVersion, Is.EqualTo(major));
      Assert.That(decoded.MinorVersion, Is.EqualTo(minor));
      Assert.That(decoded.AlignBlocks, Is.EqualTo(align));
      Assert.That(decoded.Surfaces, Has.Count.EqualTo(2));
      Assert.That(decoded.Surfaces[0].ImageData, Is.EqualTo(first.ImageData));
      Assert.That(decoded.Surfaces[1].MipData, Is.EqualTo(second.MipData));
    });
  }

  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm1))]
  [TestCase(nameof(GtxExtractorFixtures.Rgba8Tm4S5))]
  [TestCase(nameof(GtxExtractorFixtures.Bc3MipsTm4S2))]
  public void GivenExtractorLevels_WhenTiled_ThenTheStoredElementsMatch(string name) {
    var original = GtxFile.FromSpan(Unzip(Fixture(name))).Surfaces[0];
    var levels = new byte[original.MipCount][];
    for (var level = 0; level < levels.Length; ++level)
      levels[level] = GtxFile.UntileLevel(original, level);

    var surface = GtxFile.FromLinearLevels(original, levels);
    Assert.Multiple(() => {
      Assert.That(surface.Alignment, Is.EqualTo(original.Alignment));
      Assert.That(surface.Pitch, Is.EqualTo(original.Pitch));
      Assert.That(surface.Swizzle, Is.EqualTo(original.Swizzle));
      Assert.That(surface.ImageData, Is.EqualTo(original.ImageData));
      for (var level = 1; level < levels.Length; ++level)
        Assert.That(GtxFile.UntileLevel(surface, level), Is.EqualTo(levels[level]), $"level {level}");
    });
  }

  private static object[] _Rgba8Files => [
    new object[] { nameof(GtxExtractorFixtures.Rgba8Tm4S0), Gx2TileMode.Tiled2DThin1, 0u },
    new object[] { nameof(GtxExtractorFixtures.Rgba8Tm1), Gx2TileMode.LinearAligned, 0u },
    new object[] { nameof(GtxExtractorFixtures.Rgba8Tm2), Gx2TileMode.Tiled1DThin1, 0u },
    new object[] { nameof(GtxExtractorFixtures.Rgba8Tm4S5), Gx2TileMode.Tiled2DThin1, 5u },
  ];

  [TestCaseSource(nameof(_Rgba8Files))]
  public void GtxExtractorRgba8_DecodesToTheSourcePicture(string name, Gx2TileMode tileMode, uint swizzle) {
    var file = GtxFile.FromSpan(Unzip(Fixture(name)));
    var surface = file.Surfaces[0];
    Assert.Multiple(() => {
      Assert.That(surface.TileMode, Is.EqualTo(tileMode), name);
      Assert.That((surface.Swizzle >> 8) & 7, Is.EqualTo(swizzle), name);
      Assert.That(surface.Format, Is.EqualTo(0x1Au));
    });

    var image = GtxFile.ToRawImage(file);
    Assert.That(image.Width, Is.EqualTo(40));
    Assert.That(image.Height, Is.EqualTo(24));
    Assert.That(image.PixelData, Is.EqualTo(_Gradient40x24()), name);
  }

  /// <summary>SHA-256 of the block data in the DDS files GTX-Extractor was given (ImageMagick's DXT encoder).</summary>
  private static object[] _BlockFiles => [
    new object[] { nameof(GtxExtractorFixtures.Bc3Tm4S3), 0x33u, "5843a22dce767a7d0f8971c38df55198bc7064a16f552ae38ecd04f9217b3fa1" },
    new object[] { nameof(GtxExtractorFixtures.Bc1Tm4S0), 0x31u, "6d0e0ed074fc992d7e62aff77ba19f6d62f1d7baadaa8f0bebe5380ad0765ed5" },
    new object[] { nameof(GtxExtractorFixtures.Bc3Tm16), 0x33u, "5843a22dce767a7d0f8971c38df55198bc7064a16f552ae38ecd04f9217b3fa1" },
  ];

  [TestCaseSource(nameof(_BlockFiles))]
  public void GtxExtractorBlocks_UntileToTheDdsBlocks(string name, uint format, string expected) {
    var surface = GtxFile.FromSpan(Unzip(Fixture(name))).Surfaces[0];
    Assert.That(surface.Format, Is.EqualTo(format));
    Assert.That(_Sha(GtxFile.UntileLevel(surface, 0)), Is.EqualTo(expected));
  }

  [Test]
  public void GtxExtractorBc3MipChain_UntilesEveryLevel() {
    string[] expected = [
      "36a0a6a14f65fb0821a26e02b12c82ff39fa38d30166e2c6a57376d423dfdb78",
      "d7a4a766a0c154761966ff1fbe429949ca7b2bc96817bfca28641f383f20ee1b",
      "9bf3110f3e2dd9a680a8914869dbdfe0b9e8a913e402236330f5f4989e69df7b",
      "c01aa148eb51d9c9e4454f8cbe77690a39e0fe6efc59c4b0fe5736cd33beecc1",
      "89035f94dd6133a7a421454189371795e4c8a6f4fbd3d2a54aa92ceb548307ff",
      "a0dd2fa0f49948d342b0b07138e5d4eded6df167df7ccf24d5332ac2f00abc20",
      "d642faa04df070026099a88a8307fc08704f1ad0e0af9aea3473d131decc95f9",
    ];
    var surface = GtxFile.FromSpan(Unzip(GtxExtractorFixtures.Bc3MipsTm4S2)).Surfaces[0];
    Assert.That(surface.MipCount, Is.EqualTo(7));
    for (var level = 0; level < 7; ++level)
      Assert.That(_Sha(GtxFile.UntileLevel(surface, level)), Is.EqualTo(expected[level]), $"level {level}");
  }

  [Test]
  public void GtxExtractorRgba8MipChain_DecodesEveryLevel() {
    // SHA-256 of ImageMagick's mip levels, red and blue swapped from the DDS's BGRA as GTX-Extractor does.
    string[] expected = [
      "2f8515781c5d8c3090d189e2a99143ba7c9dc8a5de39267abc288f4f4173dcc8",
      "12a7da0e25d76d33c3e6ceb11d73156ef88c1f354e25e134427dd6272ed860d2",
      "26e04da2bb7d2d1644db80921e05eed5537331e01d22b745b446b94b11507420",
      "9857a5afa4554e238862a71107f686a9e8b337acf294e935de09c4356b304ff1",
      "25112e6d95e5d00128c3352002d527c03a7541287e94630be7f279280cbed480",
      "23c7e421f09a95389cb051f572e744a9dda622176f7e1245765944b206547cbf",
      "0aede26c94b32133cfc94a7bfbafdea6c1dd5c3487f2d9feee713ce2de093e08",
    ];
    var surface = GtxFile.FromSpan(Unzip(GtxExtractorFixtures.Rgba8Mips)).Surfaces[0];
    Assert.That(GtxFile.DecodeLevel(surface, 0).PixelData, Is.EqualTo(_Gradient64x32()));
    for (var level = 0; level < 7; ++level) {
      var image = GtxFile.DecodeLevel(surface, level);
      Assert.That(image.Width, Is.EqualTo(Math.Max(1, 64 >> level)));
      Assert.That(_Sha(image.PixelData), Is.EqualTo(expected[level]), $"level {level}");
    }
  }

  [Test]
  public void Header_IsParsed() {
    var data = Unzip(GtxExtractorFixtures.Bc3MipsTm4S2);
    var file = GtxFile.FromSpan(data);
    var info = GtxFile.ReadImageInfo(data);
    Assert.Multiple(() => {
      Assert.That(file.MajorVersion, Is.EqualTo(7));
      Assert.That(file.Surfaces, Has.Count.EqualTo(1));
      Assert.That(file.Surfaces[0].Width, Is.EqualTo(64));
      Assert.That(file.Surfaces[0].Height, Is.EqualTo(32));
      Assert.That(file.Surfaces[0].Pitch, Is.EqualTo(32));
      Assert.That(GtxFile.ImageCount(file), Is.EqualTo(1));
      Assert.That(info, Is.Not.Null);
      Assert.That(info!.Value.Width, Is.EqualTo(64));
      Assert.That(info.Value.BitsPerPixel, Is.EqualTo(8));
    });
  }

  [Test]
  public void Truncated_IsRefused() {
    var data = Unzip(GtxExtractorFixtures.Rgba8Tm4S0);
    foreach (var length in (int[])[0, 16, 0x20, 0x40, data.Length / 2, data.Length - 1])
      Assert.That(() => GtxFile.ToRawImage(GtxFile.FromSpan(data.AsSpan(0, length))), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void AbsurdDimensions_AreRefusedBeforeDecoding() {
    var data = Unzip(GtxExtractorFixtures.Rgba8Tm4S0);
    var surfaceAt = _SurfacePayload(data);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(surfaceAt + 4), 0xFFFFFFFF);
    Assert.That(() => GtxFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());

    data = Unzip(GtxExtractorFixtures.Rgba8Tm4S0);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(surfaceAt + 4), 8192);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(surfaceAt + 8), 8192);
    var file = GtxFile.FromSpan(data);
    Assert.That(() => GtxFile.ToRawImage(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void UnsupportedFormat_IsRefusedByName() {
    var data = Unzip(GtxExtractorFixtures.Bc3Tm4S3);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(_SurfacePayload(data) + 0x14), 0x235);
    var file = GtxFile.FromSpan(data);
    Assert.That(() => GtxFile.ToRawImage(file), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("BC5 signed"));
  }

  [Test]
  public void ForeignPicture_IsRefused() {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgba32, PixelData = new byte[256] };
    foreach (var format in (ImageFormat[])[ImageFormat.Png, ImageFormat.Bmp])
      Assert.That(() => GtxFile.FromSpan(FormatRegistry.Write(picture, format)!), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Registry_DetectsAndReads() {
    var data = Unzip(GtxExtractorFixtures.Rgba8Tm2);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Gtx));
    Assert.That(FormatRegistry.Read(data)!.PixelData, Is.EqualTo(_Gradient40x24()));
  }

  [Test]
  public void GivenRgbaImage_WhenWrittenThroughRegistry_ThenPixelValuesSurvive() {
    var pixels = _Gradient40x24();
    var image = new RawImage { Width = 40, Height = 24, Format = PixelFormat.Rgba32, PixelData = pixels };
    var bytes = FormatRegistry.Write(image, ImageFormat.Gtx);
    Assert.That(bytes, Is.Not.Null);
    Assert.That(FormatRegistry.DetectFromBytes(bytes!), Is.EqualTo(ImageFormat.Gtx));
    Assert.That(FormatRegistry.Read(bytes!)!.PixelData, Is.EqualTo(pixels));
  }

  private static int _SurfacePayload(byte[] data) {
    var position = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
    while (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 0x10)) != 0x0B)
      position += (int)(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 4)) + BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 0x14)));

    return position + (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 4));
  }
}
