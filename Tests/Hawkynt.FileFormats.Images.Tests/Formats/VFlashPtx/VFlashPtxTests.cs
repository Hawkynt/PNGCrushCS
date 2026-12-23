using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.VFlashPtx.Tests;

/// <summary>What a V.Flash PTX picture is and how its texels decode.</summary>
/// <remarks>
/// The vectors are worked out by hand from the MultimediaWiki header layout and FFmpeg's ptx decoder
/// (BGR555, red in the low bits); the transparency bit follows the game's own files, where every
/// background texel and nothing else has bit 15 set.
/// </remarks>
[TestFixture]
public sealed class VFlashPtxTests {

  /// <summary>Names the folder of the game's PTX files to compare against <see cref="_FfmpegRgb24"/>.</summary>
  private const string _CORPUS_VARIABLE = "VFLASH_PTX_CORPUS";

  private static byte[] _Ptx(int width, int height, params ushort[] texels) {
    var data = new byte[44 + width * height * 2];
    BinaryPrimitives.WriteUInt16LittleEndian(data, 0x2C);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 0x01E0);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x20), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x22), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x26), 0x0400);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x28), 0x06860008);
    for (var i = 0; i < texels.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(44 + i * 2), texels[i]);

    return data;
  }

  [Test]
  [Category("Unit")]
  public void Header_IsParsed() {
    var file = VFlashPtxReader.FromBytes(_Ptx(3, 2, 1, 2, 3, 4, 5, 6));
    Assert.Multiple(() => {
      Assert.That(file.Width, Is.EqualTo(3));
      Assert.That(file.Height, Is.EqualTo(2));
      Assert.That(file.Field06, Is.EqualTo(0x01E0));
      Assert.That(file.Field26, Is.EqualTo(0x0400));
      Assert.That(file.Field28, Is.EqualTo(0x06860008u));
      Assert.That(file.Texels, Is.EqualTo(new ushort[] { 1, 2, 3, 4, 5, 6 }));
    });
  }

  [TestCase((ushort)0x001F, 255, 0, 0, 255)]
  [TestCase((ushort)0x03E0, 0, 255, 0, 255)]
  [TestCase((ushort)0x7C00, 0, 0, 255, 255)]
  [TestCase((ushort)0x0421, 8, 8, 8, 255)]
  [TestCase((ushort)0x1084, 33, 33, 33, 255)]
  [TestCase((ushort)0x7FFF, 255, 255, 255, 255)]
  [TestCase((ushort)0xFFFF, 255, 255, 255, 0)]
  [TestCase((ushort)0x8000, 0, 0, 0, 0)]
  [Category("Unit")]
  public void Texel_DecodesToRgba(ushort texel, int r, int g, int b, int a) {
    var image = VFlashPtxFile.ToRawImage(VFlashPtxReader.FromBytes(_Ptx(1, 1, texel)));
    Assert.That(image.PixelData, Is.EqualTo(new[] { (byte)r, (byte)g, (byte)b, (byte)a }));
  }

  [Test]
  [Category("Unit")]
  public void Rows_RunFromTheTop() {
    var image = VFlashPtxFile.ToRawImage(VFlashPtxReader.FromBytes(_Ptx(1, 2, 0x001F, 0x7C00)));
    Assert.Multiple(() => {
      Assert.That(image.PixelData[0], Is.EqualTo(255));
      Assert.That(image.PixelData[6], Is.EqualTo(255));
    });
  }

  [Test]
  [Category("Unit")]
  public void ReadThenWrite_IsByteIdentical() {
    var original = _Ptx(2, 2, 0x1234, 0x8765, 0x7FFF, 0x0001);
    Assert.That(VFlashPtxWriter.ToBytes(VFlashPtxReader.FromBytes(original)), Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void RawImage_RoundTripsAtFiveBitsWithBinaryAlpha() {
    var rgba = new byte[] { 0xFF, 0x00, 0x84, 0xFF, 0x10, 0x20, 0x30, 0x00, 0x08, 0xF8, 0x40, 0x80, 0x00, 0x00, 0x00, 0x7F };
    var image = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = rgba };
    var bytes = VFlashPtxWriter.ToBytes(VFlashPtxFile.FromRawImage(image));
    var back = VFlashPtxFile.ToRawImage(VFlashPtxReader.FromBytes(bytes));
    var expected = new byte[16];
    for (var i = 0; i < 16; ++i)
      expected[i] = i % 4 == 3
        ? (rgba[i] >= 0x80 ? (byte)0xFF : (byte)0)
        : (byte)((rgba[i] >> 3) << 3 | rgba[i] >> 5);

    Assert.Multiple(() => {
      Assert.That(back.Width, Is.EqualTo(2));
      Assert.That(back.Height, Is.EqualTo(2));
      Assert.That(back.PixelData, Is.EqualTo(expected));
    });
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var data = _Ptx(4, 4, new ushort[16]);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => VFlashPtxReader.FromBytes(data[..^1]));
      Assert.Throws<InvalidDataException>(() => VFlashPtxReader.FromBytes(data[..43]));
    });
  }

  [TestCase(0, 0x0D)]
  [TestCase(0, 0x0400)]
  [TestCase(12, 8)]
  [TestCase(0x20, 5)]
  [TestCase(0x22, 5)]
  [TestCase(8, 0)]
  [TestCase(10, 0)]
  [Category("Unit")]
  public void ForeignHeader_IsRefused(int offset, int value) {
    var data = _Ptx(4, 4, new ushort[16]);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => VFlashPtxReader.FromBytes(data));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.VFlashPtx));
    });
  }

  [TestCase(2)]
  [TestCase(0x10)]
  [TestCase(0x1E)]
  [Category("Unit")]
  public void ReservedWordSet_IsReadButNotDetected(int offset) {
    var data = _Ptx(2, 1, 0x001F, 0x03E0);
    data[offset] = 1;
    Assert.Multiple(() => {
      Assert.That(VFlashPtxReader.FromBytes(data).Texels, Is.EqualTo(new ushort[] { 0x001F, 0x03E0 }));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.VFlashPtx));
    });
  }

  [Test]
  [Category("Unit")]
  public void LongerHeader_IsHonouredAndKept() {
    var plain = _Ptx(2, 1, 0x001F, 0x7C00);
    var data = new byte[plain.Length + 4];
    plain.AsSpan(0, 44).CopyTo(data);
    data[44] = 0xAA;
    data[47] = 0x55;
    plain.AsSpan(44).CopyTo(data.AsSpan(48));
    BinaryPrimitives.WriteUInt16LittleEndian(data, 48);
    var file = VFlashPtxReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(file.Texels, Is.EqualTo(new ushort[] { 0x001F, 0x7C00 }));
      Assert.That(file.HeaderPadding, Is.EqualTo(new byte[] { 0xAA, 0, 0, 0x55 }));
      Assert.That(VFlashPtxWriter.ToBytes(file), Is.EqualTo(data));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.VFlashPtx));
    });
  }

  [Test]
  [Category("Unit")]
  public void ShorterHeader_IsHonoured() {
    var data = new byte[14 + 4];
    BinaryPrimitives.WriteUInt16LittleEndian(data, 14);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 0x03E0);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 0x8000);
    var file = VFlashPtxReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(file.Texels, Is.EqualTo(new ushort[] { 0x03E0, 0x8000 }));
      Assert.That(VFlashPtxFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0, 255, 0, 255, 0, 0, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _Ptx(4, 4, new ushort[16]);
    foreach (var offset in new[] { 8, 10, 0x20, 0x22 })
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), 0xFFFF);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => VFlashPtxReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsByHeaderAndLeavesPentaxPtxAlone() {
    var ptx = _Ptx(2, 1, 0, 0);
    var tiff = new byte[64];
    "II*\0"u8.CopyTo(tiff);
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(ptx), Is.EqualTo(ImageFormat.VFlashPtx));
      Assert.That(FormatRegistry.DetectFromBytes(tiff), Is.Not.EqualTo(ImageFormat.VFlashPtx));
      Assert.That(FormatRegistry.DetectFromExtension(".ptx"), Is.EqualTo(ImageFormat.CameraRaw));
      Assert.That(FormatRegistry.DetectCandidatesFromExtension(".ptx"), Does.Contain(ImageFormat.CameraRaw).And.Contain(ImageFormat.VFlashPtx));
      Assert.That(VFlashPtxFile.ReadImageInfo(ptx), Is.EqualTo(new ImageInfo(2, 1, 16, "BGR555 with 1-bit transparency")));
    });
  }

  /// <summary>
  /// SHA-256 of FFmpeg n9.1's decode (<c>ffmpeg -c:v ptx -i X -f rawvideo -pix_fmt rgb24 -</c>) of each
  /// PTX file of "The Amazing Spider-Man: Countdown To Doom", from samples.ffmpeg.org/game-formats/vdisc.
  /// The game's files are not ours to redistribute, so only the hashes are kept here; set
  /// <c>VFLASH_PTX_CORPUS</c> to the folder holding them to run the comparison. FFmpeg drops the
  /// transparency bit, so only red, green and blue are compared.
  /// </summary>
  private static readonly Dictionary<string, string> _FfmpegRgb24 = new(StringComparer.OrdinalIgnoreCase) {
    ["_113KW_PIC.PTX"] = "ee6c724d93d38f2f2f5141aa80d1d39962ac26435c7d5ff0b2bb60f939e5acc6",
    ["_114KW_PIC.PTX"] = "b5d0ea3a82a130e97a974d50b3fdf09b575f02f4dd6df3bacafb8b6883fd8660",
    ["_115KW_PIC.PTX"] = "a8fd28b94fad3b533ecb0289139ae0872a9f9824d91543036f0e3003925bf276",
    ["_116KW_PIC.PTX"] = "d6791c8d2003fdb427fe11fa8e338a7aeb2c8be79f18fa53f48e108eb958ee5e",
    ["_117KW_PIC.PTX"] = "343abebfef98bf6bd8fdfab76fe67bd8b1db766bbb8e576d2f55e791c51257e2",
    ["_118KW_PIC.PTX"] = "bda3ca66145f9668af34cc83a053040ace924ea2cb86b4452cb760c3677bb90d",
    ["_119KW_PIC.PTX"] = "bc98683b4099dc7ee21e09d364bb161e617a2caa7a2f73ac9c188d1b3a11a938",
    ["_120KW_PIC.PTX"] = "53695fa53809b3590c5e81e242ec9f830a46711aa939bbb79e11d8b108f94fca",
    ["_121KW_PIC.PTX"] = "2a8a089526d87efef3b4f251a13e784593654ec4c43e7ee304b5d0f77a4de5dc",
    ["_122KW_PIC.PTX"] = "f53409ec00ffe790e315de66047678d77c9a0f849d58e439230aa4d33c57285f",
    ["_123KW_PIC.PTX"] = "f44b26ae5b87bb78f3aaccda0626cd23d3e7b69a41fc5a83cd437fdcdb8567c7",
    ["_124KW_PIC.PTX"] = "3683978fddad7105673924ee84ebf04196ffbf73999b2e88009fdf29b07dced2",
    ["_125KW_PIC.PTX"] = "7d89409d78ca3c52eda50761ea15219981f07812d0f80284f0226de30a4392a7",
    ["_126KW_PIC.PTX"] = "7696d135efbbb4ceb1c3bc8eac173df4cb868cf4fc7af0126cbb80badf1dd44c",
    ["_216KW_PIC.PTX"] = "b41254f32f7f064ef5ace9fbc208f7feee351efd98e3c1b014f3d9322ae694ab",
    ["_217KW_PIC.PTX"] = "c2e9ca8c86193dbdb4cbfc9fad82fd5e00e129ea1029b77bf6bc90feb7f62972",
    ["_218KW_PIC.PTX"] = "1b0f3c723657e97d917e116926bb090b52b57a39aea130e33bfdcbcfdd7d556d",
    ["_219KW_PIC.PTX"] = "0961fe7d56c53a1eb266fdfd4ea6c112dc647c81dac68ee13600c030e3883fb3",
    ["_220KW_PIC.PTX"] = "86a044752d80fac249261a17f2a4dc4d6a0acb6c3643857371be137b85eaa9f2",
    ["_221KW_PIC.PTX"] = "936b360b69d0478dc2f96ab7b23953b5b99794709fdcb54fa07cc9b96db20518",
    ["_222KW_PIC.PTX"] = "8ad1b823008ed0c8cbb9f0aa1cefd7b2240a66ed26283559c2ffbc7e2ed81398",
    ["_223KW_PIC.PTX"] = "d0cceb838b576315d9b874abfbf0ad5ed2e4f867974cb58cdc98580cac2c278e",
    ["_224KW_PIC.PTX"] = "e6cfce6283e302c3520297e29709cea038124c47b0b9d823b133f49178fe9154",
    ["_225KW_PIC.PTX"] = "c48229ab0f577b5ea52612b74d4d6e243df22e8010e674a2fab98f1b268291d7",
    ["_226KW_PIC.PTX"] = "95b0bc90aa08c5b0e147351f508e0cc151924af497ec97473275897268798bca",
    ["_227KW_PIC.PTX"] = "c9f7e7b5d6e6e2d478844e27b02698c5e131ca45f89426d1f6b7e91194add147",
    ["_228KW_PIC.PTX"] = "89fd919c58c5d5ae62a09501426a373ab7463886381c4085dffce6a6691e2e1b",
    ["_229KW_PIC.PTX"] = "dcbfddbd28c13c44ed5e5280e26a07536c1fe0bf7807db7ab2f57dd69fadc0b7",
    ["_311KW_PIC.PTX"] = "83e856c9945786c96c8200ffcaeae73ed7e808a8a07e3fe0d8904df32e0d76a0",
    ["_312KW_PIC.PTX"] = "a9e82f9497aba2905b4500f54cd72d1697e19b3fab7d8c04ca07474936f6b204",
    ["_313KW_PIC.PTX"] = "873df73aaa42c57cf216ee2573f3374cdb811fe03137620b9ee6a3bb3e2b3962",
    ["_314KW_PIC.PTX"] = "1f3236f4212dcac4816d9c177432dd2cbad04d4a3440a85dd44f200fd90a4e87",
    ["_315KW_PIC.PTX"] = "9952189a8886404c03fb735d1fd21ac0b4087bb9ea89ca497a57d3cf79cb3dca",
    ["_316KW_PIC.PTX"] = "929d524519fe9edd788adfa04530ee23f2a6609d1c09f62ca7905ab987ec440c",
    ["_317KW_PIC.PTX"] = "f9e6e4791584f2acd0e7d75fbdd68e71b4df3cd51261c865a84cd4d38f8fcaa4",
    ["_318KW_PIC.PTX"] = "11297db2047fab7105045a688d8caf657c9096acd4d18f472c5fc36af688d4b4",
    ["_319KW_PIC.PTX"] = "0e84b0b6f06dc4792fee68263c4fd0304cb0e0f72c341469b161d08309fb670b",
    ["_320KW_PIC.PTX"] = "4eb737f39c817c7d33609fa108d9d3e8dd391360d5ba23798fb44b223a923c71",
    ["_321KW_PIC.PTX"] = "38f0c2a66f77b060aa809b141a2a60410b9bab6e120ad654d147b1931534eeb3",
    ["_322KW_PIC.PTX"] = "4569d9075dc4e87d34c853da14f55efa7085a324bf159725cf6dbc4788ec96a0",
    ["_323KW_PIC.PTX"] = "7c31dd98be16d8ce5add790b03b92593bbdebc9e572c590b45512973b141379e",
    ["_324KW_PIC.PTX"] = "73a400aade1564dacc19d6ff88a378ad5d288f0d3ad98b9ae9554553782c4717",
  };

  private static IEnumerable<string> _CorpusFiles() {
    var root = Environment.GetEnvironmentVariable(_CORPUS_VARIABLE);
    return string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)
      ? []
      : Directory.EnumerateFiles(root).Where(path => _FfmpegRgb24.ContainsKey(Path.GetFileName(path))).Order(StringComparer.Ordinal);
  }

  [Test]
  [Category("Unit")]
  public void GameFiles_MatchFfmpeg() {
    var files = _CorpusFiles().ToList();
    if (files.Count == 0)
      Assert.Ignore($"Set {_CORPUS_VARIABLE} to the folder of the game's PTX files to compare them with FFmpeg.");

    foreach (var path in files) {
      var data = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.VFlashPtx), path);
      var image = VFlashPtxFile.ToRawImage(VFlashPtxReader.FromBytes(data));
      var rgb = new byte[image.Width * image.Height * 3];
      for (var i = 0; i < image.Width * image.Height; ++i)
        image.PixelData.AsSpan(i * 4, 3).CopyTo(rgb.AsSpan(i * 3));

      Assert.That(Convert.ToHexStringLower(SHA256.HashData(rgb)), Is.EqualTo(_FfmpegRgb24[Path.GetFileName(path)]), path);
      Assert.That(VFlashPtxWriter.ToBytes(VFlashPtxReader.FromBytes(data)), Is.EqualTo(data), path);
    }
  }
}
