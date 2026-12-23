using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.HalfLifeSpr.Tests;

[TestFixture]
public sealed class HalfLifeSprTests {

  /// <summary>
  /// Written by sprgen from the Half-Life SDK (utils/sprgen, built locally) from a 16x16 8-bit BMP
  /// whose pixel (x, y) is (16y + x) * 9 mod 256 and whose palette entry i is (3i, 255 - i, 11i):
  /// $type oriented, $texture alphatest, an 8x8 frame at (0,0), a 16x8 frame at (0,8) with origin
  /// 3 1, and a group of an 8x8 frame at (8,0) (0.25 s) and one at (0,8) (0.5 s). sprgen clears
  /// what it grabs, so the last frame is all zero.
  /// </summary>
  private const string _SPRGEN_CASE = "SURTUAIAAAADAAAAAwAAAL0bD0EQAAAACAAAAAMAAAAAAAAAAQAAAAABAP8AA/4LBv0WCfwhDPssD/o3EvlCFfhNGPdYG/ZjHvVuIfR5JPOEJ/KPKvGaLfClMO+wM+67Nu3GOezRPOvcP+rnQunyRej9SOcIS+YTTuUeUeQpVOM0V+I/WuFKXeBVYN9gY95rZt12adyBbNuMb9qXctmidditeNe4e9bDftXOgdTZhNPkh9LvitH6jdAFkM8Qk84bls0mmcwxnMs8n8pHoslSpchdqMdoq8ZzrsV+scSJtMOUt8KfusGqvcC1wL/Aw77Lxr3WybzhzLvsz7r30rkC1bgN2LcY27Yj3rUu4bQ55LNE57JP6rFa7bBl8K9w86579q2G+ayR/Kuc/6qnAqmyBai9CKfIC6bTDqXeEaTpFKP0F6L/GqEKHaAVIJ8gI54rJp02KZxBLJtML5pXMpliNZhtOJd4O5aDPpWOQZSZRJOkR5KvSpG6TZDFUI/QU47bVo3mWYzxXIv8X4oHYokSZYgdaIcoa4YzboU+cYRJdINUd4JfeoFqfYB1gH+Ag36Lhn2WiXyhjHusj3q3knnClXjNmHfYm3bjnnXuoXT5pHMEp3IPqnEarXAlsG8ws247tm1GuWxRvGtcv2pnwmlyxWh9yGeIy2aTzmWe0WSp1GO012K/2mHK3WDV4F/g417r5l326VwB7FsM71oX8lki9Vgt+Fc4+1ZD/lVOAVRZBFNkB1JvClF6DVCFEE+QE06bFk2mGUyxHEu8H0rHIknSJUjdKEfoK0bzLkX+MUQJNEMUN0IfOkEqPUA1QD9AQz5LRj1WSTxhTDtsTzp3UjmCVTiNWDeYWzajXjWuYTS5ZDPEZzLPajHabTDlcC/wcy77di0GeSwRfCscfyongikyhSg9iCdIiyZTjiVekSRplCN0lyJ/miGKnSCVoB+gox6rph22qRzBrBvMrxrXshnitRjtuBf4uxYDvhUOwRQZxBMkxxIvyhE6zRBF0A9Q0w5b1g1m2Qxx3At83wqH4gmS5Qid6Aeo6waz7gW+8QTJ9APU9wLf+gHq/QD1AAAAAPz///8EAAAACAAAAAgAAAAACRIbJC02P5CZoqu0vcbPICkyO0RNVl+wucLL1N3m70BJUltkbXZ/0Nni6/T9Bg9gaXJ7hI2Wn/D5AgsUHSYvAAAAAP3///8BAAAAEAAAAAgAAACAiZKbpK22v8jR2uPs9f4HEBkiKzQ9Rk9YYWpzfIWOl6CpsrvEzdbf6PH6AwwVHicwOUJLVF1mb3iBipOcpa63wMnS2+Tt9v8IERojLDU+R1BZYmt0fYaPmKGqs7zFztfg6fL7BA0WHygxOkNMVV5ncHmCi5Sdpq+4wcrT3OXu9wEAAAACAAAAAACAPgAAQD/8////BAAAAAgAAAAIAAAASFFaY2x1fofY4erz/AUOF2hxeoOMlZ6n+AEKExwlLjeIkZqjrLW+xxghKjM8RU5XqLG6w8zV3uc4QUpTXGVud/z///8EAAAACAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

  private static byte[] _Case() => Convert.FromBase64String(_SPRGEN_CASE);

  private static byte _BmpPixel(int x, int y) => (byte)((16 * y + x) * 9 % 256);

  [Test]
  [Category("Unit")]
  public void SprgenOutput_HeaderIsParsed() {
    var file = HalfLifeSprReader.FromSpan(_Case());
    Assert.Multiple(() => {
      Assert.That(file.SpriteType, Is.EqualTo(3));
      Assert.That(file.TextureFormat, Is.EqualTo(HalfLifeSprTextureFormat.AlphaTest));
      Assert.That(file.BoundingRadius, Is.EqualTo(HalfLifeSprFile.BoundingRadiusFor(16, 8)));
      Assert.That((file.MaxWidth, file.MaxHeight), Is.EqualTo((16, 8)));
      Assert.That(file.SyncType, Is.EqualTo(1));
      Assert.That(file.Palette, Has.Length.EqualTo(768));
      Assert.That(file.Palette[..6], Is.EqualTo(new byte[] { 0, 255, 0, 3, 254, 11 }));
      Assert.That(file.Frames.Select(f => f.Type), Is.EqualTo(new[] { HalfLifeSprFrameType.Single, HalfLifeSprFrameType.Single, HalfLifeSprFrameType.Group }));
      Assert.That(file.Frames[2].Intervals, Is.EqualTo(new[] { 0.25f, 0.75f }));
      Assert.That(HalfLifeSprFile.ImageCount(file), Is.EqualTo(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void SprgenOutput_PicturesAreTheGrabbedRectangles() {
    var pictures = HalfLifeSprReader.FromSpan(_Case()).Pictures.ToArray();
    (int X, int Y, int W, int H, int Ox, int Oy)[] rects = [(0, 0, 8, 8, -4, 4), (0, 8, 16, 8, -3, 1), (8, 0, 8, 8, -4, 4)];
    Assert.Multiple(() => {
      for (var i = 0; i < rects.Length; ++i) {
        var (x0, y0, w, h, ox, oy) = rects[i];
        var p = pictures[i];
        Assert.That((p.OriginX, p.OriginY, p.Width, p.Height), Is.EqualTo((ox, oy, w, h)), $"picture {i}");
        for (var y = 0; y < h; ++y)
        for (var x = 0; x < w; ++x)
          Assert.That(p.Pixels[y * w + x], Is.EqualTo(_BmpPixel(x0 + x, y0 + y)), $"picture {i} at {x},{y}");
      }

      Assert.That(pictures[3].Pixels, Is.All.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesSprgenByteForByte() {
    var bytes = _Case();
    Assert.That(HalfLifeSprWriter.ToBytes(HalfLifeSprReader.FromSpan(bytes)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AlphaTest_ClearsIndex255() {
    var raw = HalfLifeSprFile.ToRawImage(HalfLifeSprReader.FromSpan(_Case()), 0);
    Assert.Multiple(() => {
      Assert.That(raw.AlphaTable![255], Is.Zero);
      Assert.That(raw.AlphaTable.Take(255), Is.All.EqualTo(255));
      Assert.That(raw.Palette![765..768], Is.All.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void IndexAlpha_UsesTheLastColourAndTheIndexAsOpacity() {
    var file = HalfLifeSprReader.FromSpan(_Case()) with { TextureFormat = HalfLifeSprTextureFormat.IndexAlpha };
    var rgba = HalfLifeSprFile.ToRawImage(file, 0).ToRgba32();
    // Entry 255 of the case palette is (3*255 mod 256, 0, 11*255 mod 256).
    var pixel = _BmpPixel(1, 0);
    Assert.That(rgba[4..8], Is.EqualTo(new byte[] { 253, 0, 245, pixel }));
  }

  [Test]
  [Category("Unit")]
  public void NormalAndAdditive_AreOpaque() {
    foreach (var format in new[] { HalfLifeSprTextureFormat.Normal, HalfLifeSprTextureFormat.Additive }) {
      var file = HalfLifeSprReader.FromSpan(_Case()) with { TextureFormat = format };
      Assert.That(HalfLifeSprFile.ToRawImage(file, 1).AlphaTable, Is.Null);
    }
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReportsHeader() {
    var info = HalfLifeSprFile.ReadImageInfo(_Case());
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((16, 8, 3)));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_RawImageWithTransparency() {
    var rgba = new byte[5 * 3 * 4];
    for (var i = 0; i < 15; ++i) {
      rgba[i * 4] = (byte)(i * 17);
      rgba[i * 4 + 1] = (byte)(200 - i * 9);
      rgba[i * 4 + 2] = (byte)(i * 3);
      rgba[i * 4 + 3] = i % 4 == 0 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgba32, PixelData = rgba };
    var file = HalfLifeSprFile.FromRawImage(image);
    Assert.That(file.TextureFormat, Is.EqualTo(HalfLifeSprTextureFormat.AlphaTest));
    var back = HalfLifeSprFile.ToRawImage(HalfLifeSprReader.FromSpan(HalfLifeSprWriter.ToBytes(file))).ToRgba32();
    for (var i = 0; i < 15; ++i)
      if (i % 4 == 0)
        Assert.That(back[i * 4 + 3], Is.Zero, $"pixel {i}");
      else
        Assert.That(back.AsSpan(i * 4, 4).ToArray(), Is.EqualTo(rgba.AsSpan(i * 4, 4).ToArray()), $"pixel {i}");
  }

  [Test]
  [Category("Unit")]
  public void Detection_TakesVersion2AndLeavesQuakeSprites() {
    Assert.That(FormatRegistry.DetectFromBytes(_Case()), Is.EqualTo(ImageFormat.HalfLifeSpr));
    var quake = _Case();
    quake[4] = 1;
    Assert.That(FormatRegistry.DetectFromBytes(quake), Is.EqualTo(ImageFormat.QuakeSpr));
    Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(quake));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Case();
    for (var length = 0; length < bytes.Length; length += 37)
      Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void BadPaletteAndFrameType_AreRefused() {
    var bytes = _Case();
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(40), 257);
    Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(bytes));
    bytes = _Case();
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(810), 7);
    Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var bytes = _Case();
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), int.MaxValue);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(822), 0x7FFF);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(826), 0x7FFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(bytes));
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 3);
    Assert.Throws<InvalidDataException>(() => HalfLifeSprReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
