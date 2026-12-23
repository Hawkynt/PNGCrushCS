using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.WestwoodShp.Tests;

[TestFixture]
public sealed class WestwoodShpTests {

  /// <summary>
  /// A 6x4 Tiberian Dawn SHP built by hand from the ModdingWiki descriptions: frame 0 LCW (literal,
  /// fill, short relative copy, absolute copy), frame 1 XOR delta against frame 0 (short skip, short
  /// XOR, XOR with value), frame 2 XOR chain on frame 1 (long skip, long XOR with value, long XOR).
  /// </summary>
  private const string _TD = "03000000000006000400000000003600008000000000470000403600008052000020010000486100000000000000000000000000000086010203040506fe0600110006c600008082031020300004ff800000800a008003c00f800280aabb800000";

  /// <summary>
  /// An 8x5 Tiberian Sun SHP built by hand: a 4x3 RLE-zero frame at (1,1) with radar colour
  /// (10,20,30), a raw 2x2 frame at (0,0) and an empty frame; data aligned to eight bytes.
  /// </summary>
  private const string _TS = "00000800050003000100010004000300030000000a141e00000000005000000000000000020002000000000001020300000000006800000000000000000000000000000000000000000000000000000006000002070806000900020a06000b0c0d0e00000000000015161718";

  // Frames as OpenRA's ShpTDLoader / ShpTSLoader (GPL-3.0, run locally with trimming and padding
  // removed) decoded the two files above.
  private static readonly string[] _TdOracle = [
    "010203040506111111111111111111010203040506111111",
    "0102132435f9eeeeee111111111111010203040506111111",
    "0102132435f9eeeeee111e1e1ebbaa010203040506111111",
  ];

  private const string _TS_FRAME0_ORACLE = "000007080900000a0b0c0d0e";
  private const string _TS_FRAME1_ORACLE = "15161718";

  private static byte[] _Hex(string hex) => Convert.FromHexString(hex);

  [Test]
  [Category("Unit")]
  public void TiberianDawn_HeaderIsParsed() {
    var file = WestwoodShpReader.FromSpan(_Hex(_TD));
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(WestwoodShpVariant.TiberianDawn));
      Assert.That((file.Width, file.Height), Is.EqualTo((6, 4)));
      Assert.That(WestwoodShpFile.ImageCount(file), Is.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void TiberianDawn_LcwAndXorFramesMatchOpenRa() {
    var file = WestwoodShpReader.FromSpan(_Hex(_TD));
    Assert.Multiple(() => {
      for (var i = 0; i < 3; ++i)
        Assert.That(file.Frames[i].Pixels, Is.EqualTo(_Hex(_TdOracle[i])), $"frame {i}");
    });
  }

  [Test]
  [Category("Unit")]
  public void TiberianSun_CroppedFramesMatchOpenRa() {
    var file = WestwoodShpReader.FromSpan(_Hex(_TS));
    Assert.Multiple(() => {
      Assert.That(file.Variant, Is.EqualTo(WestwoodShpVariant.TiberianSun));
      Assert.That((file.Width, file.Height, file.Frames.Count), Is.EqualTo((8, 5, 3)));
      Assert.That((file.Frames[0].X, file.Frames[0].Y, file.Frames[0].Width, file.Frames[0].Height), Is.EqualTo((1, 1, 4, 3)));
      Assert.That(file.Frames[0].Pixels, Is.EqualTo(_Hex(_TS_FRAME0_ORACLE)));
      Assert.That(file.Frames[0].RadarColor, Is.EqualTo(0x001E140Au));
      Assert.That(file.Frames[1].Pixels, Is.EqualTo(_Hex(_TS_FRAME1_ORACLE)));
      Assert.That(file.Frames[2].Pixels, Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void TiberianSun_FramesArePlacedOnTheCanvas() {
    var raw = WestwoodShpFile.ToRawImage(WestwoodShpReader.FromSpan(_Hex(_TS)), 0);
    Assert.Multiple(() => {
      Assert.That((raw.Width, raw.Height), Is.EqualTo((8, 5)));
      Assert.That(raw.PixelData[1 * 8 + 3], Is.EqualTo(7));
      Assert.That(raw.PixelData[3 * 8 + 4], Is.EqualTo(14));
      Assert.That(raw.PixelData.Count(b => b != 0), Is.EqualTo(8));
      Assert.That(raw.AlphaTable![0], Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReadsBothHeaders() {
    var td = WestwoodShpFile.ReadImageInfo(_Hex(_TD))!.Value;
    var ts = WestwoodShpFile.ReadImageInfo(_Hex(_TS))!.Value;
    Assert.That((td.Width, td.Height, td.FrameCount, ts.Width, ts.Height, ts.FrameCount), Is.EqualTo((6, 4, 3, 8, 5, 3)));
  }

  [Test]
  [Category("Unit")]
  public void TiberianDawnWriter_RoundTripsEveryFrame() {
    var file = WestwoodShpReader.FromSpan(_Hex(_TD));
    var back = WestwoodShpReader.FromSpan(WestwoodShpWriter.ToBytes(file));
    Assert.Multiple(() => {
      for (var i = 0; i < 3; ++i)
        Assert.That(back.Frames[i].Pixels, Is.EqualTo(file.Frames[i].Pixels), $"frame {i}");
    });
  }

  [Test]
  [Category("Unit")]
  public void TiberianSunWriter_RoundTripsAndPicksTheSmallerEncoding() {
    var file = WestwoodShpReader.FromSpan(_Hex(_TS));
    var bytes = WestwoodShpWriter.ToBytes(file);
    var back = WestwoodShpReader.FromSpan(bytes);
    var sparse = new byte[40];
    sparse[3] = 5;
    var rle = WestwoodShpWriter.ToBytes(file with { Width = 20, Height = 2, Frames = [new(0, 0, 20, 2, sparse)] });
    Assert.Multiple(() => {
      for (var i = 0; i < 3; ++i)
        Assert.That(back.Frames[i], Is.EqualTo(file.Frames[i]).Using<WestwoodShpFrame>((a, b) => a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height && a.RadarColor == b.RadarColor && a.Pixels.AsSpan().SequenceEqual(b.Pixels)), $"frame {i}");
      // Frame 0 has gaps, but its RLE (18 bytes) is longer than the raw 12: transparent, not RLE.
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8 + 8)), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8 + 24 + 8)), Is.Zero, "an opaque frame");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(rle.AsSpan(8 + 8)), Is.EqualTo(3));
      Assert.That(WestwoodShpReader.FromSpan(rle).Frames[0].Pixels, Is.EqualTo(sparse));
    });
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTripsWithCompanionPalette() {
    var bgra = new byte[7 * 5 * 4];
    for (var i = 0; i < 35; ++i) {
      bgra[i * 4] = (byte)(i * 7);
      bgra[i * 4 + 1] = (byte)(255 - i * 5);
      bgra[i * 4 + 2] = (byte)(i * 3);
      bgra[i * 4 + 3] = i % 6 == 0 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 7, Height = 5, Format = PixelFormat.Bgra32, PixelData = bgra };
    var root = Directory.CreateTempSubdirectory("shp");
    try {
      var target = new FileInfo(Path.Combine(root.FullName, "unit.shp"));
      FormatIO.WriteToFile<WestwoodShpFile>(image, target);
      Assert.That(File.Exists(Path.Combine(root.FullName, "unit.pal")), Is.True);
      var back = WestwoodShpFile.ToRawImage(WestwoodShpReader.FromFile(target)).ToBgra32();
      for (var i = 0; i < 35; ++i) {
        if (i % 6 == 0) {
          Assert.That(back[i * 4 + 3], Is.Zero, $"pixel {i}");
          continue;
        }

        for (var c = 0; c < 3; ++c)
          Assert.That(back[i * 4 + c] >> 2, Is.EqualTo(bgra[i * 4 + c] >> 2), $"pixel {i} channel {c}");
      }
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Palette_ExpandsSixBits() {
    var data = new byte[768];
    data[3] = 63;
    data[4] = 32;
    var rgb = WestwoodShpPalette.Read(data)!;
    Assert.That(rgb[3..5], Is.EqualTo(new byte[] { 255, 130 }));
    Assert.That(WestwoodShpPalette.Read(new byte[767]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Structure_IsRecognisedOnlyWhenTheTableIsConsistent() {
    Assert.Multiple(() => {
      Assert.That(WestwoodShpReader.IsValid(_Hex(_TD)), Is.True);
      Assert.That(WestwoodShpReader.IsValid(_Hex(_TS)), Is.True);
      var shortened = _Hex(_TD)[..^1];
      Assert.That(WestwoodShpReader.IsValid(shortened), Is.False, "the end entry no longer matches the length");
      Assert.That(WestwoodShpReader.IsValid("SHAPEFILE-ESRI-0123456789"u8), Is.False);
    });
  }

  [Test]
  [Category("Integration")]
  public void Detection_ByContentUnderTheShpName() {
    var root = Directory.CreateTempSubdirectory("shp");
    try {
      var path = Path.Combine(root.FullName, "a.shp");
      File.WriteAllBytes(path, _Hex(_TD));
      Assert.That(FormatRegistry.DetectFromFile(new FileInfo(path)), Is.EqualTo(ImageFormat.WestwoodShp));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    foreach (var hex in new[] { _TD, _TS }) {
      var bytes = _Hex(hex);
      for (var length = 0; length < bytes.Length; length += 5)
        Assert.Throws<InvalidDataException>(() => WestwoodShpReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void BadReferencesAndFormats_AreRefused() {
    var bytes = _Hex(_TD);
    bytes[14 + 8 + 4] = 0x99; // XOR base refers to no LCW frame
    Assert.Throws<InvalidDataException>(() => WestwoodShpReader.FromSpan(bytes));
    bytes = _Hex(_TD);
    bytes[14 + 3] = 0x10;
    Assert.Throws<InvalidDataException>(() => WestwoodShpReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizes_AreRefusedBeforeAllocating() {
    var td = _Hex(_TD);
    BinaryPrimitives.WriteUInt16LittleEndian(td.AsSpan(6), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(td.AsSpan(8), 0xFFFF);
    var ts = _Hex(_TS);
    BinaryPrimitives.WriteUInt16LittleEndian(ts.AsSpan(2), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(ts.AsSpan(4), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(ts.AsSpan(8 + 4), 0xFFFF);
    BinaryPrimitives.WriteUInt16LittleEndian(ts.AsSpan(8 + 6), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => WestwoodShpReader.FromSpan(td));
    Assert.Throws<InvalidDataException>(() => WestwoodShpReader.FromSpan(ts));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
