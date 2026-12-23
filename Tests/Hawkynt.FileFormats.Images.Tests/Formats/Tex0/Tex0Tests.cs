using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Tex0.Tests;

/// <summary>Nintendo Wii TEX0 textures (BRRES subfiles, exported as .tex0/.brtex).</summary>
/// <remarks>
/// The embedded file is a synthetic 10×6 picture written by wimgt 2.42a (Wiimms SZS Tools, GPL — run
/// locally, its output is not its code) as IA8 with two smaller levels. The hashes are of the RGBA
/// pixels wimgt's own decoder produced for each level, which this package matches exactly.
/// </remarks>
[TestFixture]
public sealed class Tex0Tests {

  private const string _WIMGT_IA8_MM =
    "VEVYMAAAAWAAAAADAAAAAAAAAEAAAAFkAAAAAAAKAAYAAAADAAAAAwAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/xf/LgBF" +
    "/x3/IQ5L/0//Og5R/0H/WABX/1v/Xj9i/1z/cwCK/0z/eSN9/6f/VTiW/63/nWJf/7P/t366/2n/YwAkAAAAADgq/4MAAAAA" +
    "/0f/XgAAAAD/ZL1oAAAAAP90/4s4ov+5/zwjP/9q/20AAAAAAAAAAAAAAAAAAAAA/4OMmv+x/3KMSv9O/3j1JwAAAAAAAAAA" +
    "AAAAAAAAAADggf+YAAAAAP9J/00AAAAAAAAAAAAAAAAAAAAAAAAAAL8Vg0PIcb91g0/PVs2ruIjIX82Nxm39cTMwNS02MS1i" +
    "jk0AAAAAAADvXGR1dGVldPdsMzI5MjEwNTQzODgtMzS3Ws9xz3HPcbdaz3HPcc9xt1rPcc9xz3G3Ws9xz3HPcQAAAAx0X0lB" +
    "OF9tbS50ZXgAAAAA";

  private static string _Sha(byte[] rgba) => Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant();

  private static byte[] _Level(Tex0File file, int level) {
    int w = GxTextureCodec.LevelSide(file.Width, level), h = GxTextureCodec.LevelSide(file.Height, level);
    var rgba = new byte[w * h * 4];
    GxTextureCodec.Decode(file.Format, level == 0 ? file.TextureData : file.MipMaps[level - 1], w, h, rgba, []);
    return rgba;
  }

  [Test]
  [Category("Unit")]
  public void WimgtMipmapped_DecodesAsWimgt_AndRewritesIdentically() {
    var bytes = Convert.FromBase64String(_WIMGT_IA8_MM);
    var file = Tex0Reader.FromSpan(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(3));
      Assert.That(file.Name, Is.EqualTo("t_IA8_mm.tex"));
      Assert.That(file.Format, Is.EqualTo(GxTextureFormat.IA8));
      Assert.That(file.ImageCount, Is.EqualTo(3));
      Assert.That(file.MaxLod, Is.EqualTo(2f));
      Assert.That(_Sha(_Level(file, 0)), Is.EqualTo("36a97a3659e9e01a5b8adde3683ed2c4c64827496e0dbe24de171b0dcc1ad0e2"));
      Assert.That(_Sha(_Level(file, 1)), Is.EqualTo("3a1b2e5e5688e87939368773b92dab9d319a77e018a47dfa0fb64cb4a779f0e9"));
      Assert.That(_Sha(_Level(file, 2)), Is.EqualTo("44ccaf5d47a2b7109c4d4354f3fae02a3a727b0b82db08e1b5423b526e923231"));
      Assert.That(Tex0Writer.ToBytes(file), Is.EqualTo(bytes));
    });
  }

  private static void _Write<T>(T file, FileInfo target) where T : IImageFormatWriter<T> {
    File.WriteAllBytes(target.FullName, T.ToBytes(file));
    T.WriteCompanions(file, target);
  }

  [Test]
  [Category("Unit")]
  public void IndexedTexture_ReadsAndWritesItsPlt0Sidecar() {
    var directory = Directory.CreateTempSubdirectory("tex0");
    try {
      var file = new Tex0File {
        Version = 3, Name = "pal", Flags = Tex0File.IndexedFlag, Width = 8, Height = 8, Format = GxTextureFormat.C4,
        ImageCount = 1, TextureData = new byte[32], MipMaps = [],
        PaletteFormat = GxPaletteFormat.Rgb565, PaletteData = [0x07, 0xE0],
      };
      var target = new FileInfo(Path.Combine(directory.FullName, "pal.tex0"));
      _Write(file, target);
      var raw = Tex0File.ToRawImage(Tex0Reader.FromFile(target));
      Assert.Multiple(() => {
        Assert.That(File.Exists(Path.ChangeExtension(target.FullName, ".plt0")), Is.True);
        Assert.That(raw.PixelData.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0, 255 }));
      });
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_FromRawImage_IsLossless() {
    var image = new RawImage { Width = 6, Height = 3, Format = PixelFormat.Rgba32, PixelData = new byte[72] };
    for (var i = 0; i < 72; ++i)
      image.PixelData[i] = (byte)(i * 29);

    var back = Tex0File.ToRawImage(Tex0Reader.FromSpan(Tex0Writer.ToBytes(Tex0File.FromRawImage(image))));
    Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_WrongVersion_AndForeign_AreRefused() {
    var bytes = Convert.FromBase64String(_WIMGT_IA8_MM);
    var v2 = (byte[])bytes.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(v2.AsSpan(8), 2);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => Tex0Reader.FromSpan(bytes[..0x50]));
      Assert.Throws<InvalidDataException>(() => Tex0Reader.FromSpan(v2));
      Assert.Throws<InvalidDataException>(() => Tex0Reader.FromSpan("\xFF\xD8\xFF\xE0\0\x10JFIF\0\x01\x01\0\0\x01\0\x01\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"u8));
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = Convert.FromBase64String(_WIMGT_IA8_MM);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x1C), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x1E), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => Tex0Reader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsBySignature() {
    Assert.That(FormatRegistry.DetectFromBytes(Convert.FromBase64String(_WIMGT_IA8_MM)), Is.EqualTo(ImageFormat.Tex0));
  }
}
