using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.BRenderPix.Tests;

[TestFixture]
public sealed class BRenderPixTests {

  // Hand-built files, laid out from BRender 1.3.2's datafile.c / pmfile.c. The expected pixels are
  // what FFmpeg 7's brender_pix decoder produced for exactly these bytes (rawvideo rgb24 / rgba).

  private static byte[] _Hex(string hex) => Convert.FromHexString(hex);

  private const string _RGB555 = "000000120000000800000002000000020000003d0000000f040004000200020000000000006100000000210000001000000004000000027c0003e0001f52940000000000000000";
  private const string _RGB565 = "000000120000000800000002000000020000003d0000000f05000400020002000000000000620000000021000000100000000400000002f80007e0001f84100000000000000000";
  private const string _RGB888 = "000000120000000800000002000000020000003d0000000f060006000200010000000000006300000000210000000e00000002000000030a141ec896640000000000000000";
  private const string _RGBX888 = "000000120000000800000002000000020000003d0000000f07000800020001000000000000640000000021000000100000000200000004000a141e00c896640000000000000000";
  private const string _RGBA8888 = "000000120000000800000002000000020000003d0000000f08000800020001000000000000650000000021000000100000000200000004800a141effc896640000000000000000";
  private const string _INDEX_STD = "000000120000000800000002000000020000003d000000110300030003000100000000000073746400000000210000000b00000003000000010046c80000000000000000";

  /// <summary>A 4x2 indexed pixelmap with an old-style header and a 256-entry RGBX colour map attached by ADD_MAP.</summary>
  private static byte[] _IndexedWithMap() {
    using var s = new MemoryStream();
    void Chunk(uint id, byte[] body) {
      Span<byte> h = stackalloc byte[8];
      BinaryPrimitives.WriteUInt32BigEndian(h, id);
      BinaryPrimitives.WriteUInt32BigEndian(h[4..], (uint)body.Length);
      s.Write(h);
      s.Write(body);
    }

    byte[] Header(byte type, int w, int h, int bpp, string name) {
      var b = new byte[11 + name.Length + 1];
      b[0] = type;
      BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(1), (ushort)(w * bpp));
      BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(3), (ushort)w);
      BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(5), (ushort)h);
      for (var i = 0; i < name.Length; ++i)
        b[11 + i] = (byte)name[i];
      return b;
    }

    byte[] Pixels(byte[] data, int n, int size) {
      var b = new byte[8 + data.Length];
      BinaryPrimitives.WriteUInt32BigEndian(b, (uint)n);
      BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), (uint)size);
      data.CopyTo(b, 8);
      return b;
    }

    Chunk(0x12, [0, 0, 0, 2, 0, 0, 0, 2]);
    Chunk(0x03, Header(3, 4, 2, 1, "idx"));
    Chunk(0x03, Header(7, 1, 256, 4, "palette"));
    var pal = new byte[1024];
    for (var i = 0; i < 256; ++i) {
      pal[i * 4 + 1] = (byte)i;
      pal[i * 4 + 2] = (byte)(255 - i);
      pal[i * 4 + 3] = (byte)(i * 7);
    }

    Chunk(0x21, Pixels(pal, 256, 4));
    Chunk(0x22, []);
    Chunk(0x21, Pixels([0, 1, 2, 3, 250, 251, 252, 255], 8, 1));
    Chunk(0x00, []);
    return s.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void OldHeader_WithColourMap_IsParsed() {
    var file = BRenderPixReader.FromSpan(_IndexedWithMap());
    var map = file.Pixelmaps.Single();
    Assert.Multiple(() => {
      Assert.That(map.Identifier, Is.EqualTo("idx"));
      Assert.That(map.Type, Is.EqualTo(BRenderPixelType.Index8));
      Assert.That((map.Width, map.Height), Is.EqualTo((4, 2)));
      Assert.That(map.Palette, Has.Length.EqualTo(768));
      Assert.That(map.Pixels, Is.EqualTo(new byte[] { 0, 1, 2, 3, 250, 251, 252, 255 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexedWithMap_MatchesFfmpeg() {
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(_IndexedWithMap()));
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(raw.ToRgb24(), Is.EqualTo(_Hex("00ff0001fe0702fd0e03fc15fa05d6fb04ddfc03e4ff00f9")));
  }

  [Test]
  [Category("Unit")]
  public void IndexedWithoutMap_UsesStdPal_MatchingFfmpeg() {
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(_Hex(_INDEX_STD)));
    Assert.That(raw.ToRgb24(), Is.EqualTo(_Hex("0000000f0f3b4f144f")));
  }

  [TestCase(_RGB555, "ff000000ff000000ffa5a5a5")]
  [TestCase(_RGB565, "ff000000ff000000ff848284")]
  [TestCase(_RGB888, "0a141ec89664")]
  [TestCase(_RGBX888, "0a141ec89664")]
  [Category("Unit")]
  public void TrueColourTypes_MatchFfmpeg(string file, string rgb) {
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(_Hex(file)));
    Assert.That(raw.ToRgb24(), Is.EqualTo(_Hex(rgb)));
  }

  [Test]
  [Category("Unit")]
  public void Rgba8888_MatchesFfmpeg() {
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(_Hex(_RGBA8888)));
    Assert.That(raw.ToRgba32(), Is.EqualTo(_Hex("0a141e80c89664ff")));
  }

  [Test]
  [Category("Unit")]
  public void Rgba4444_ReadsAlphaFromTheTopNibble() {
    var bytes = _Hex(_RGB555);
    bytes[24] = 18; // BR_PMT_RGBA_4444, same element size
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(55), 0xF2D0);
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(bytes));
    Assert.That(raw.ToRgba32()[..4], Is.EqualTo(new byte[] { 0x22, 0xDD, 0x00, 0xFF }));
  }

  [Test]
  [Category("Unit")]
  public void Bgr555_SwapsTheOuterFields() {
    var bytes = _Hex(_RGB555);
    bytes[24] = 17;
    var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(bytes));
    Assert.That(raw.ToRgb24()[..6], Is.EqualTo(new byte[] { 0, 0, 255, 0, 255, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReportsFirstPixelmap() {
    var info = BRenderPixFile.ReadImageInfo(_IndexedWithMap());
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((4, 2, 8)));
  }

  [Test]
  [Category("Unit")]
  public void SeveralPixelmaps_AreSeparateImages() {
    var a = BRenderPixReader.FromSpan(_Hex(_RGB888)).Pixelmaps[0];
    var b = BRenderPixReader.FromSpan(_Hex(_RGB565)).Pixelmaps[0];
    var both = BRenderPixReader.FromSpan(BRenderPixWriter.ToBytes(new() { Pixelmaps = [a, b] }));
    Assert.That(BRenderPixFile.ImageCount(both), Is.EqualTo(2));
    Assert.That(BRenderPixFile.ToRawImage(both, 1).ToRgb24(), Is.EqualTo(_Hex("ff000000ff000000ff848284")));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesBRenderLayout() {
    var file = BRenderPixReader.FromSpan(_Hex(_RGB565));
    Assert.That(BRenderPixWriter.ToBytes(file), Is.EqualTo(_Hex(_RGB565)));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_IndexedKeepsIndicesAndPalette() {
    var original = BRenderPixReader.FromSpan(_IndexedWithMap());
    var back = BRenderPixReader.FromSpan(BRenderPixWriter.ToBytes(original));
    Assert.Multiple(() => {
      Assert.That(back.Pixelmaps[0].Pixels, Is.EqualTo(original.Pixelmaps[0].Pixels));
      Assert.That(back.Pixelmaps[0].Palette, Is.EqualTo(original.Pixelmaps[0].Palette));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_RawImageRgbAndRgba() {
    var rgb = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgb24, PixelData = [.. Enumerable.Range(0, 18).Select(i => (byte)(i * 13))] };
    var back = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(BRenderPixWriter.ToBytes(BRenderPixFile.FromRawImage(rgb))));
    Assert.That(back.ToRgb24(), Is.EqualTo(rgb.PixelData));

    var rgba = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 0, 4, 5, 6, 77, 7, 8, 9, 200, 10, 11, 12, 255] };
    var back2 = BRenderPixFile.ToRawImage(BRenderPixReader.FromSpan(BRenderPixWriter.ToBytes(BRenderPixFile.FromRawImage(rgba))));
    Assert.That(back2.ToRgba32(), Is.EqualTo(rgba.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsTheMagicOnly() {
    Assert.That(FormatRegistry.DetectFromBytes(_IndexedWithMap()), Is.EqualTo(ImageFormat.BRenderPix));
    Assert.That(FormatRegistry.DetectFromBytes(new byte[64]), Is.Not.EqualTo(ImageFormat.BRenderPix));
  }

  [Test]
  [Category("Integration")]
  public void FromFile_TakesStdPalBeside() {
    var dir = Directory.CreateTempSubdirectory("brpix");
    try {
      var palette = new BRenderPixelmap("palette", BRenderPixelType.Rgbx888, 1, 256, 0, 0, new byte[1024], null);
      palette.Pixels[70 * 4 + 1] = 9;
      File.WriteAllBytes(Path.Combine(dir.FullName, "std.pal"), BRenderPixWriter.ToBytes(new() { Pixelmaps = [palette] }));
      var path = Path.Combine(dir.FullName, "a.pix");
      File.WriteAllBytes(path, _Hex(_INDEX_STD));
      var raw = BRenderPixFile.ToRawImage(BRenderPixReader.FromFile(new FileInfo(path)));
      Assert.That(raw.ToRgb24()[3..6], Is.EqualTo(new byte[] { 9, 0, 0 }));
    } finally {
      dir.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _IndexedWithMap();
    foreach (var length in new[] { 0, 8, 15, 20, 40, 100, 1000, bytes.Length - 9 })
      Assert.Throws<InvalidDataException>(() => BRenderPixReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndUnsupported_AreRefused() {
    Assert.Throws<InvalidDataException>(() => BRenderPixReader.FromSpan("FORM\0\0\0\0ILBMBMHD"u8));
    var depth = _Hex(_RGB565);
    depth[24] = 11; // BR_PMT_DEPTH_16
    Assert.That(() => BRenderPixReader.FromSpan(depth), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("DEPTH_16"));
    var model = _Hex(_RGB565);
    model[11] = 1; // FILE_TYPE_ACTORS
    Assert.Throws<InvalidDataException>(() => BRenderPixReader.FromSpan(model));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSize_IsRefusedBeforeAllocating() {
    var bytes = _Hex(_RGB565);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(27), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(29), 0xFFFF);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(47), 0xFFFFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => BRenderPixReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
