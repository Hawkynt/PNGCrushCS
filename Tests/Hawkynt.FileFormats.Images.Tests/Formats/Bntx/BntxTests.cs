using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs.ConsoleTextures;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Bntx.Tests;

/// <summary>Nintendo Switch BNTX texture containers and the Tegra X1 block-linear layout.</summary>
/// <remarks>
/// The swizzle hashes were captured from BNTX-Editor's <c>swizzle.swizzle</c> (GPL, run locally as an
/// oracle) over the pattern <c>(i * 7 + i / 251) &amp; 0xFF</c>; the dictionary nodes from BntxLibrary's
/// <c>ResDict.UpdateNodes</c> (MIT), the code the dictionary builder was converted from.
/// </remarks>
[TestFixture]
public sealed class BntxTests {

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static byte[] _Pattern(int length) => Enumerable.Range(0, length).Select(i => (byte)((i * 7 + i / 251) & 0xFF)).ToArray();

  [TestCase(40, 20, 4, 2, 6144, "7e097efc3365f467a3325e62e98ef165e675ec9f97a07225d343176e4718b023")]
  [TestCase(100, 60, 4, 8, 28672, "c639e65c6adba911abd5e9d10d547d58850f15b40ff9df2dc304f11e56811170")]
  [TestCase(16, 16, 16, 4, 8192, "a641e7699804aa19110d6050f7cf9024d4e451e76146656904a90b97fabefffd")]
  [TestCase(37, 21, 4, 16, 24576, "afd8edfab69cd81be7ecb85c39ea95bd9383006a5a3dbde187e3db6f1fd1ff73")]
  [TestCase(300, 130, 8, 16, 622592, "8cc3afb4cf33828695f9fdb7dcac85769e70f502c4c8262897884915adc9f90a")]
  [Category("Unit")]
  public void TegraBlockLinear_MatchesBntxEditor(int width, int height, int bytes, int blockHeight, int size, string sha) {
    var rows = _Pattern(width * height * bytes);
    var stored = new byte[TextureSwizzle.TegraBlockLinearSize(width, height, bytes, blockHeight)];
    TextureSwizzle.FromRows(rows, stored, width, height, bytes, (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, width, bytes, blockHeight));
    var back = new byte[rows.Length];
    TextureSwizzle.ToRows(stored, back, width, height, bytes, (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, width, bytes, blockHeight));
    Assert.Multiple(() => {
      Assert.That(stored, Has.Length.EqualTo(size));
      Assert.That(_Sha(stored), Is.EqualTo(sha));
      Assert.That(back, Is.EqualTo(rows));
    });
  }

  [Test]
  [Category("Unit")]
  public void TegraBlockHeights_FollowTheHardwareRule() {
    Assert.Multiple(() => {
      Assert.That(TextureSwizzle.TegraBlockHeight(8), Is.EqualTo(1));
      Assert.That(TextureSwizzle.TegraBlockHeight(16), Is.EqualTo(2));
      Assert.That(TextureSwizzle.TegraBlockHeight(64), Is.EqualTo(8));
      Assert.That(TextureSwizzle.TegraBlockHeight(1024), Is.EqualTo(16));
      Assert.That(TextureSwizzle.TegraMipBlockHeight(32, 16), Is.EqualTo(4));
      Assert.That(TextureSwizzle.TegraMipBlockHeight(128, 16), Is.EqualTo(16));
    });
  }

  [TestCase(new[] { "t64x64" }, "(-1,1,0,)(2,0,1,t64x64)")]
  [TestCase(new[] { "a", "b" }, "(-1,1,0,)(0,2,1,a)(1,0,2,b)")]
  [TestCase(new[] { "tex1", "tex2", "tex10", "Body_alb", "Body_nrm" }, "(-1,1,0,)(0,2,5,tex1)(1,3,4,tex2)(4,0,3,tex10)(4,4,2,Body_alb)(2,1,5,Body_nrm)")]
  [Category("Unit")]
  public void Dictionary_MatchesBntxLibrary(string[] keys, string expected) {
    var nodes = BntxDictionary.Build(keys);
    Assert.That(string.Concat(nodes.Select(n => $"({n.Bit},{n.Left},{n.Right},{n.Key})")), Is.EqualTo(expected));
  }

  private static BntxTexture _Rgba(string name, int width, int height, byte[] rows, int arrayLength = 1) {
    var blockHeight = TextureSwizzle.TegraBlockHeight(height);
    var texture = new BntxTexture {
      Name = name, Format = BntxPixelFormat.R8G8B8A8Unorm, Width = width, Height = height,
      PackagedLayout = (ulong)TextureSwizzle.Log2(blockHeight),
    };
    var layer = BntxLayout.Tile(texture, rows.AsSpan(0, width * height * 4));
    var data = new byte[layer.Length * arrayLength];
    for (var i = 0; i < arrayLength; ++i)
      BntxLayout.Tile(texture, rows.AsSpan(i * width * height * 4, width * height * 4)).CopyTo(data, i * layer.Length);

    return texture with { Data = data, ArrayLength = arrayLength };
  }

  [Test]
  [Category("Unit")]
  public void WriteAndRead_KeepsEveryTextureAndLayer() {
    var a = _Pattern(37 * 21 * 4);
    var b = _Pattern(16 * 16 * 4 * 2).Select(v => (byte)~v).ToArray();
    var file = new BntxFile { Name = "pack", Textures = [_Rgba("first", 37, 21, a), _Rgba("second", 16, 16, b, 2)] };
    var bytes = BntxWriter.ToBytes(file);
    var read = BntxReader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(read.Name, Is.EqualTo("pack"));
      Assert.That(read.Textures.Select(t => t.Name), Is.EqualTo(new[] { "first", "second" }));
      Assert.That(BntxFile.ImageCount(read), Is.EqualTo(3));
      Assert.That(BntxFile.ToRawImage(read, 0).PixelData, Is.EqualTo(a));
      Assert.That(BntxFile.ToRawImage(read, 1).PixelData, Is.EqualTo(b[..(16 * 16 * 4)]));
      Assert.That(BntxFile.ToRawImage(read, 2).PixelData, Is.EqualTo(b[(16 * 16 * 4)..]));
      Assert.That(BntxWriter.ToBytes(read), Is.EqualTo(bytes));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Bntx));
    });
  }

  [Test]
  [Category("Unit")]
  public void OversizedStoredBlockHeight_IsHalvedForAShortTexture() {
    // jam-bntx stores 16 GOBs for every texture; BNTX-Editor draws a 16-row texture with 8.
    var rows = _Pattern(32 * 16 * 4);
    var texture = new BntxTexture { Name = "t", Format = BntxPixelFormat.R8G8B8A8Unorm, Width = 32, Height = 16, PackagedLayout = 3 };
    var data = new byte[TextureSwizzle.TegraBlockLinearSize(32, 16, 4, 8)];
    TextureSwizzle.FromRows(rows, data, 32, 16, 4, (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, 32, 4, 8));
    var raw = BntxFile.DecodeLevel(texture with { PackagedLayout = 4, Data = data }, 0, 0);
    Assert.That(raw.PixelData, Is.EqualTo(rows));
  }

  [Test]
  [Category("Unit")]
  public void Bc1_IsDecodedFromBlockLinearBlocks() {
    // 8×4 pixels: two BC1 blocks, the first solid red (c0 = c1 = 0xF800), the second solid blue.
    byte[] blocks = [0x00, 0xF8, 0x00, 0xF8, 0, 0, 0, 0, 0x1F, 0x00, 0x1F, 0x00, 0, 0, 0, 0];
    var data = new byte[TextureSwizzle.TegraBlockLinearSize(2, 1, 8, 1)];
    TextureSwizzle.FromRows(blocks, data, 2, 1, 8, (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, 2, 8, 1));
    var texture = new BntxTexture { Name = "bc1", Format = 0x1A01, Width = 8, Height = 4, PackagedLayout = 0, Data = data };
    var raw = BntxFile.DecodeLevel(texture, 0, 0);
    Assert.Multiple(() => {
      Assert.That(raw.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0, 255 }));
      Assert.That(raw.PixelData.AsSpan(7 * 4, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 255, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 70, Height = 33, Format = PixelFormat.Rgba32, PixelData = _Pattern(70 * 33 * 4) };
    var back = BntxFile.ToRawImage(BntxReader.FromSpan(BntxWriter.ToBytes(BntxFile.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_BigEndian_AndForeign_AreRefused() {
    var bytes = BntxWriter.ToBytes(new BntxFile { Textures = [_Rgba("t", 8, 8, _Pattern(256))] });
    var big = (byte[])bytes.Clone();
    (big[0x0C], big[0x0D]) = (0xFE, 0xFF);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => BntxReader.FromSpan(bytes[..0x200]));
      Assert.Throws<InvalidDataException>(() => BntxReader.FromSpan(big));
      Assert.Throws<InvalidDataException>(() => BntxReader.FromSpan("DDS |\0\0\0\x07\x10\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"u8));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = BntxWriter.ToBytes(new BntxFile { Textures = [_Rgba("t", 8, 8, _Pattern(256))] });
    var info = (int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(0x28))));
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(info + 0x24), 16384);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(info + 0x28), 16384);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(info + 0x30), 2048);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => BntxReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
