using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.PicaTexture;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Ctpk.Tests;

[TestFixture]
public sealed class CtpkTests {

  private static byte[] _Unzip(string base64) {
    using var input = new GZipStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
    using var output = new MemoryStream();
    input.CopyTo(output);
    return output.ToArray();
  }

  private static byte[] _Noise(int length, uint seed) {
    var data = new byte[length];
    for (var i = 0; i < length; ++i) {
      seed = seed * 1103515245 + 12345;
      data[i] = (byte)(seed >> 16);
    }

    return data;
  }

  private static byte[] _Gradient(int width, int height) {
    var data = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 4;
        data[i] = (byte)(x * 15);
        data[i + 1] = (byte)(y * 15);
        data[i + 2] = (byte)(x * y + 30);
        data[i + 3] = (byte)(255 - 7 * (x + y));
      }

    return data;
  }

  private static readonly PicaTextureFormat[] _Formats = Enum.GetValues<PicaTextureFormat>();

  /// <summary>One 16x16 texture per PICA format, named after it; ETC1 textures hold arbitrary blocks.</summary>
  internal static CtpkFile Sample() => new() {
    Textures = [.. _Formats.Select((format, i) => new CtpkTexture {
      Name = $"tex_{format}",
      Format = format,
      Width = 16,
      Height = 16,
      Timestamp = 0x5F000000u + (uint)i,
      Data = PicaTextureCodec.CanEncode(format)
        ? PicaTextureCodec.Encode(_Gradient(16, 16), 16, 16, format)
        : _Etc1Blocks(format, _Noise((int)PicaTextureCodec.DataSize(16, 16, format), (uint)i + 1)),
    })],
  };

  /// <summary>
  /// Plain ETC1 blocks drawn at random may overflow in differential mode, which ETC1 leaves undefined
  /// and decoders disagree on (ctpktool did here), so they are put in individual mode.
  /// </summary>
  private static byte[] _Etc1Blocks(PicaTextureFormat format, byte[] data) {
    if (format == PicaTextureFormat.Etc1)
      for (var i = 4; i < data.Length; i += 8)
        data[i] &= unchecked((byte)~2);

    return data;
  }

  private static string _Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

  /// <summary>
  /// SHA-256 of the RGBA pixels of the PNGs ctpktool 1.1.2 (dnasdw) exports from <see cref="Sample"/>
  /// as written by <see cref="CtpkFile.ToBytes"/>: <c>ctpktool -evfd sample.ctpk dir</c>.
  /// </summary>
  private static readonly (PicaTextureFormat Format, string Sha256)[] _CtpktoolExport = [
    (PicaTextureFormat.Rgba8, "767e4f23e1a5d70882f52318375dca80fb1f22f758f08ec7600eb603d9149ad6"),
    (PicaTextureFormat.Rgb8, "d0390b74a90fd20c027130110830e2e118c648528174549b99fea2a2ae88e05f"),
    (PicaTextureFormat.Rgba5551, "aa1d6f7d8edfeb370327c1706078e932733b682947e7b6a5d8ec3b9b1e86c137"),
    (PicaTextureFormat.Rgb565, "0090b7328aa9531b09ef2551d7fd8743ae0961187deadf8fa27af56939c525b5"),
    (PicaTextureFormat.Rgba4, "14bea7bdf33dec1305d4f04d70a75f661d5092cfdb4b4571f51b9d207440e93b"),
    (PicaTextureFormat.La8, "1de79f7eecf4d3d5bed008da0312653f49bb5a6cffb3775a5d46a485c2e9e138"),
    (PicaTextureFormat.HiLo8, "d3512c4a210dd81a0df8968e293c4006fb14cd1d3ff7658d38cad5842c76f867"),
    (PicaTextureFormat.L8, "097fa136c5342860c768572e290a13d1e84d0d6de294ce09df052c3fa2bfc651"),
    (PicaTextureFormat.A8, "b09a039bc8dbfa9128e75598922196d7c04f1c7fc1439cb69566169e25146450"),
    (PicaTextureFormat.La4, "355cb3606715e2855837f860384090d7397175d8b93eea9e22d01a0e55655c1e"),
    (PicaTextureFormat.L4, "cb539a0197f5e328a8c9b3684239cacb9f39623cf321a0b9026f0947205cce4f"),
    (PicaTextureFormat.A4, "deb8acd4c540fc6ccd5f51ebd34ee4fd90b14568dc0dd0c814395da53c6b388e"),
    (PicaTextureFormat.Etc1, "8ea741d97342fdd8281a0e294041a51cf1b4860b99e73db0fda16da5e1f59f50"),
    (PicaTextureFormat.Etc1A4, "d8b2a0e21cf0466c1b0f476b448d19146b66f00282af78877c2ec3fcb86e231b"),
  ];

  private static PicaTextureFormat[] _ExportFormats => _CtpktoolExport.Select(e => e.Format).ToArray();

  [TestCaseSource(nameof(_ExportFormats))]
  public void WrittenSample_DecodesAsCtpktoolExportsIt(PicaTextureFormat format) {
    var file = CtpkFile.FromSpan(CtpkFile.ToBytes(Sample()));
    var index = Array.IndexOf(_Formats, format);
    Assert.That(_Sha(CtpkFile.ToRawImage(file, index).PixelData), Is.EqualTo(_CtpktoolExport.Single(e => e.Format == format).Sha256));
  }

  /// <summary>
  /// The sample after <c>ctpktool -ivfd sample.ctpk dir</c> re-encoded every texture from the gradient
  /// PNGs; ctpktool's own export of that file gave the SHA-256 values below.
  /// </summary>
  private static readonly (PicaTextureFormat Format, string Sha256)[] _CtpktoolImport = [
    (PicaTextureFormat.Rgba8, "897350236835a79d3606515c1d218bb4c6cc729ee20839efd832db9cdf5dfe10"),
    (PicaTextureFormat.Rgb8, "bd8d383c637141a43a41268acf5e55d8cf6227a2572189b5533040966b29e540"),
    (PicaTextureFormat.Rgba5551, "9801b13271fb7f3f640894106d3ea58d0899895b9e833a7c6a860395424da918"),
    (PicaTextureFormat.Rgb565, "849bb59628705a3c4f459c547f9b93f8eccef25f6b67c07afb731cc29eb2e267"),
    (PicaTextureFormat.Rgba4, "402cb57a03fca89989c0e53ebaf2d8cec24cacb6819d022512eadca2e8265bcd"),
    (PicaTextureFormat.La8, "005fcb0b7dc15d41e27bcd592422bbbb0c93491b25c7f85ba749166b94b09f15"),
    (PicaTextureFormat.HiLo8, "be2a7d153911d498ba99c86b41c1bd3009f0c70d9cb2877b2649cfb919d8e3ba"),
    (PicaTextureFormat.L8, "0006d216f715cd0f32ab965b95bf9525cb3ddbc8a5e679599615f0e242c65355"),
    (PicaTextureFormat.A8, "88941270c0a9fc8c9f268549664275ecd7fbe73576dd5fb939a284ae6ee32c08"),
    (PicaTextureFormat.La4, "b47e0ab824182cdf979750fcb151ade43d69748cdb37cd3cb89f0409d17d51de"),
    (PicaTextureFormat.L4, "9d379d72b813bbb40b0a189df1cc92aecba99faad6a5131a3c0d9abc54f49914"),
    (PicaTextureFormat.A4, "c7995df6c554d910144254c71894e404031934efae7435fc9c4ca8a5c9d87891"),
    (PicaTextureFormat.Etc1, "7c86a41b56c31b257fe6e2c58121d30d96c1b7f972a40257b3af844801c1a87f"),
    (PicaTextureFormat.Etc1A4, "4348f150e3cbad986fb157de37824b4716e2b59493b260c28635a17d9d3d4e81"),
  ];

  private static PicaTextureFormat[] _ImportFormats => _CtpktoolImport.Select(e => e.Format).ToArray();

  [TestCaseSource(nameof(_ImportFormats))]
  public void CtpktoolFile_DecodesAsCtpktoolExportsIt(PicaTextureFormat format) {
    var file = CtpkFile.FromSpan(_Unzip(CtpktoolFixtures.Imported));
    var index = file.Textures.ToList().FindIndex(t => t.Format == format);
    Assert.That(_Sha(CtpkFile.ToRawImage(file, index).PixelData), Is.EqualTo(_CtpktoolImport.Single(e => e.Format == format).Sha256));
  }

  [Test]
  public void CtpktoolFile_SurvivesReadAndWriteByteForByte() {
    var data = _Unzip(CtpktoolFixtures.Imported);
    Assert.That(CtpkFile.ToBytes(CtpkFile.FromSpan(data)), Is.EqualTo(data));
  }

  [Test]
  public void Sample_SurvivesWriteReadWrite() {
    var data = CtpkFile.ToBytes(Sample());
    var file = CtpkFile.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(CtpkFile.ToBytes(file), Is.EqualTo(data));
      Assert.That(file.Textures.Select(t => t.Name), Is.EqualTo(_Formats.Select(f => $"tex_{f}")));
      Assert.That(file.Textures.Select(t => t.Format), Is.EqualTo(_Formats));
      Assert.That(file.Textures[3].Timestamp, Is.EqualTo(0x5F000003u));
      Assert.That(file.Textures[0].NameHash, Is.EqualTo(CtpkFile.Crc32("tex_Rgba8"u8)));
    });
  }

  [Test]
  public void Header_IsParsed() {
    var data = CtpkFile.ToBytes(Sample());
    var info = CtpkFile.ReadImageInfo(data);
    Assert.Multiple(() => {
      Assert.That(data.AsSpan(0, 4).ToArray(), Is.EqualTo("CTPK"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6)), Is.EqualTo(_Formats.Length));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) % 0x80, Is.EqualTo(0));
      Assert.That(info, Is.Not.Null);
      Assert.That(info!.Value.Width, Is.EqualTo(16));
      Assert.That(info.Value.BitsPerPixel, Is.EqualTo(32));
    });
  }

  [TestCase(false)]
  [TestCase(true)]
  public void RoundTrip_IsLossless(bool alpha) {
    var pixels = _Gradient(24, 16);
    if (!alpha)
      for (var i = 3; i < pixels.Length; i += 4)
        pixels[i] = 255;
    var picture = new RawImage { Width = 24, Height = 16, Format = PixelFormat.Rgba32, PixelData = pixels };
    var file = CtpkFile.FromRawImage(picture);
    Assert.That(file.Textures[0].Format, Is.EqualTo(alpha ? PicaTextureFormat.Rgba8 : PicaTextureFormat.Rgb8));
    Assert.That(CtpkFile.ToRawImage(CtpkFile.FromSpan(CtpkFile.ToBytes(file))).PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void FromRawImage_RefusesSidesThatAreNotMultiplesOf8() {
    var picture = new RawImage { Width = 12, Height = 8, Format = PixelFormat.Rgba32, PixelData = new byte[12 * 8 * 4] };
    Assert.That(() => CtpkFile.FromRawImage(picture), Throws.ArgumentException);
  }

  [Test]
  public void Truncated_IsRefused() {
    var data = CtpkFile.ToBytes(Sample());
    foreach (var length in (int[])[0, 4, 0x20, 0x40, data.Length / 2, data.Length - 1])
      Assert.That(() => CtpkFile.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void AbsurdSizes_AreRefusedBeforeCopying() {
    var data = CtpkFile.ToBytes(Sample());
    var entry = data.AsSpan(0x20);
    BinaryPrimitives.WriteUInt16LittleEndian(entry[0x10..], 0xFFF8);
    Assert.That(() => CtpkFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());

    data = CtpkFile.ToBytes(Sample());
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x20 + 4), 0x7FFFFFFF);
    Assert.That(() => CtpkFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());

    data = CtpkFile.ToBytes(Sample());
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 0xFFFF);
    Assert.That(() => CtpkFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ForeignPicture_IsRefused() {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgba32, PixelData = _Gradient(8, 8) };
    foreach (var format in (ImageFormat[])[ImageFormat.Png, ImageFormat.Bmp])
      Assert.That(() => CtpkFile.FromSpan(FormatRegistry.Write(picture, format)!), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void Registry_DetectsReadsAndWrites() {
    var data = CtpkFile.ToBytes(Sample());
    var picture = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Rgba32, PixelData = _Gradient(16, 8) };
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Ctpk));
      Assert.That(FormatRegistry.DetectFromExtension(".ctpk"), Is.EqualTo(ImageFormat.Ctpk));
      Assert.That(FormatRegistry.Read(FormatRegistry.Write(picture, ImageFormat.Ctpk)!)!.PixelData, Is.EqualTo(picture.PixelData));
    });
  }
}
