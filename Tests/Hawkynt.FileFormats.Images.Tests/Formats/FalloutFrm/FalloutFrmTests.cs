using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.FalloutFrm.Tests;

[TestFixture]
public sealed class FalloutFrmTests {

  // Two stored directions of two frames, rotation 0 alone and rotations 1-5 sharing the second,
  // laid out by hand from the fodev.net description (big-endian, offsets from 0x3E).
  private static readonly (int W, int H, short X, short Y)[][] _CaseFrames = [
    [(3, 2, 1, -2), (2, 3, -1, 4)],
    [(4, 1, 0, 0), (1, 2, 7, -7)],
  ];

  private static byte _CasePixel(int d, int f, int k) => (byte)((d * 61 + f * 37 + k * 11 + 1) % 229);

  private static byte[] _BuildCase() {
    using var area = new MemoryStream();
    var starts = new int[2];
    Span<byte> record = stackalloc byte[12];
    for (var d = 0; d < 2; ++d) {
      starts[d] = (int)area.Length;
      for (var f = 0; f < 2; ++f) {
        var (w, h, x, y) = _CaseFrames[d][f];
        BinaryPrimitives.WriteUInt16BigEndian(record, (ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(record[2..], (ushort)h);
        BinaryPrimitives.WriteUInt32BigEndian(record[4..], (uint)(w * h));
        BinaryPrimitives.WriteInt16BigEndian(record[8..], x);
        BinaryPrimitives.WriteInt16BigEndian(record[10..], y);
        area.Write(record);
        for (var k = 0; k < w * h; ++k)
          area.WriteByte(_CasePixel(d, f, k));
      }
    }

    var header = new byte[0x3E];
    BinaryPrimitives.WriteUInt32BigEndian(header, 4);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 12);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), 2);
    for (var r = 0; r < 6; ++r) {
      BinaryPrimitives.WriteInt16BigEndian(header.AsSpan(0x0A + 2 * r), (short)(r + 1));
      BinaryPrimitives.WriteInt16BigEndian(header.AsSpan(0x16 + 2 * r), (short)-(r + 1));
      BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x22 + 4 * r), (uint)starts[r == 0 ? 0 : 1]);
    }

    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x3A), (uint)area.Length);
    return [.. header, .. area.ToArray()];
  }

  [Test]
  [Category("Unit")]
  public void Header_IsParsedBigEndian() {
    var file = FalloutFrmReader.FromSpan(_BuildCase());
    Assert.Multiple(() => {
      Assert.That(file.Version, Is.EqualTo(4u));
      Assert.That(file.FramesPerSecond, Is.EqualTo(12));
      Assert.That(file.ActionFrame, Is.EqualTo(1));
      Assert.That(file.FramesPerDirection, Is.EqualTo(2));
      Assert.That(file.ShiftX, Is.EqualTo(new short[] { 1, 2, 3, 4, 5, 6 }));
      Assert.That(file.ShiftY, Is.EqualTo(new short[] { -1, -2, -3, -4, -5, -6 }));
      Assert.That(file.DirectionMap, Is.EqualTo(new[] { 0, 1, 1, 1, 1, 1 }));
      Assert.That(file.StoredDirections, Is.EqualTo(2));
      Assert.That(FalloutFrmFile.ImageCount(file), Is.EqualTo(4));
    });
  }

  /// <summary>Indices as frm2png 0.1.5r (rotators, MIT) drew this file, read back through a palette with one colour an index.</summary>
  [Test]
  [Category("Unit")]
  public void Frames_MatchFrm2PngOracle() {
    byte[][] oracle = [
      [1, 12, 23, 34, 45, 56],
      [38, 49, 60, 71, 82, 93],
      [62, 73, 84, 95],
      [99, 110],
    ];
    var file = FalloutFrmReader.FromSpan(_BuildCase());
    Assert.Multiple(() => {
      for (var i = 0; i < 4; ++i) {
        var (w, h, x, y) = _CaseFrames[i / 2][i % 2];
        var frame = file.Frames[i];
        Assert.That((frame.Width, frame.Height, frame.OffsetX, frame.OffsetY), Is.EqualTo((w, h, x, y)));
        Assert.That(frame.Pixels, Is.EqualTo(oracle[i]));
        var raw = FalloutFrmFile.ToRawImage(file, i);
        Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
        Assert.That((raw.Width, raw.Height), Is.EqualTo((w, h)));
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReportsFirstFrameAndCount() {
    var info = FalloutFrmFile.ReadImageInfo(_BuildCase());
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((3, 2, 4)));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesHandBuiltFile() {
    var bytes = _BuildCase();
    Assert.That(FalloutFrmWriter.ToBytes(FalloutFrmReader.FromSpan(bytes)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void IndexZero_IsTransparent() {
    var file = FalloutFrmReader.FromSpan(_BuildCase());
    var raw = FalloutFrmFile.ToRawImage(file, 0);
    Assert.That(raw.AlphaTable![0], Is.Zero);
    Assert.That(raw.AlphaTable.Skip(1), Is.All.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void Palette_ExpandsSixBitsAndBlacksOutUnmapped() {
    var pal = new byte[FalloutPalette.MinimalSize];
    pal[3] = 63; pal[4] = 32; pal[5] = 1;
    pal[6] = 64; pal[7] = 10; pal[8] = 10;
    var rgb = FalloutPalette.Read(pal)!;
    Assert.That(rgb[3..6], Is.EqualTo(new byte[] { 255, 130, 4 }));
    Assert.That(rgb[6..9], Is.EqualTo(new byte[] { 0, 0, 0 }));
    Assert.That(FalloutPalette.Read(new byte[768]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void PaletteWriter_BuildsNearestIndexTable() {
    var rgb = new byte[768];
    rgb[3] = 255; // index 1 red
    rgb[7] = 255; // index 2 green
    rgb[11] = 255; // index 3 blue
    for (var i = 4; i < 256; ++i)
      rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = 128;
    var file = FalloutPalette.ToBytes(rgb);
    Assert.That(file.Length, Is.EqualTo(0x8300));
    Assert.That(file[3], Is.EqualTo(63));
    Assert.That(file[768 + (31 << 10)], Is.EqualTo(1));
    Assert.That(file[768 + (31 << 5)], Is.EqualTo(2));
    Assert.That(file[768 + 31], Is.EqualTo(3));
    Assert.That(file[768], Is.Not.Zero, "index 0 is transparent and never the nearest colour");
  }

  [Test]
  [Category("Integration")]
  public void FromFile_FindsColorPalAboveTheArtFolder() {
    var root = Directory.CreateTempSubdirectory("frm");
    try {
      var art = root.CreateSubdirectory("art").CreateSubdirectory("critters");
      var path = Path.Combine(art.FullName, "case.frm");
      File.WriteAllBytes(path, _BuildCase());
      var pal = new byte[FalloutPalette.MinimalSize];
      pal[3] = 40;
      File.WriteAllBytes(Path.Combine(root.FullName, "color.pal"), pal);
      var file = FalloutFrmReader.FromFile(new FileInfo(path));
      Assert.That(file.Palette![3], Is.EqualTo(FalloutPalette.Expand(40)));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTripsThroughWriterAndCompanion() {
    var bgra = new byte[5 * 3 * 4];
    for (var i = 0; i < 15; ++i) {
      bgra[i * 4] = (byte)(i * 16);
      bgra[i * 4 + 1] = (byte)(255 - i * 16);
      bgra[i * 4 + 2] = (byte)(i * 4);
      bgra[i * 4 + 3] = i == 7 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Bgra32, PixelData = bgra };
    var root = Directory.CreateTempSubdirectory("frm");
    try {
      var target = new FileInfo(Path.Combine(root.FullName, "pic.frm"));
      FormatIO.WriteToFile<FalloutFrmFile>(image, target);
      Assert.That(File.Exists(Path.Combine(root.FullName, "pic.pal")), Is.True);
      var back = FalloutFrmReader.FromFile(target);
      var raw = FalloutFrmFile.ToRawImage(back).ToBgra32();
      Assert.That(back.Frames[0].Pixels[7], Is.Zero);
      for (var i = 0; i < 15; ++i) {
        if (i == 7) {
          Assert.That(raw[i * 4 + 3], Is.Zero);
          continue;
        }

        // Six bits a component survive.
        for (var c = 0; c < 3; ++c)
          Assert.That(raw[i * 4 + c] >> 2, Is.EqualTo(bgra[i * 4 + c] >> 2), $"pixel {i} channel {c}");
      }
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _BuildCase();
    for (var length = 0; length < bytes.Length; length += 7)
      Assert.Throws<InvalidDataException>(() => FalloutFrmReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void ForeignVersion_IsRefused() {
    var bytes = _BuildCase();
    bytes[3] = 3;
    Assert.Throws<InvalidDataException>(() => FalloutFrmReader.FromSpan(bytes));
    Assert.That(FalloutFrmReader.IsValid(bytes), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void SizeDisagreeingWithDimensions_IsRefused() {
    var bytes = _BuildCase();
    bytes[0x3E + 7] = 7;
    Assert.Throws<InvalidDataException>(() => FalloutFrmReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdFrame_IsRefusedBeforeAllocating() {
    var bytes = _BuildCase();
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x3E), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x40), 0xFFFF);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x42), 0xFFFE0001);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => FalloutFrmReader.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void DecreasingRotationOffsets_AreRefused() {
    var bytes = _BuildCase();
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x22 + 4 * 5), 0);
    Assert.Throws<InvalidDataException>(() => FalloutFrmReader.FromSpan(bytes));
  }

  [Test]
  [Category("Unit")]
  public void Signature_RulesOutOtherVersions() {
    Assert.That(FormatIO.MatchesSignature<FalloutFrmFile>(_BuildCase()), Is.Null);
    Assert.That(FormatIO.MatchesSignature<FalloutFrmFile>([0xFF, 0xD8, 0xFF, 0xE0]), Is.False);
  }
}
