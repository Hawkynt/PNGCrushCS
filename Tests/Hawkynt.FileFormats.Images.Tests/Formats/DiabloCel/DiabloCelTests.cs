using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DiabloCel.Tests;

[TestFixture]
public sealed class DiabloCelTests {

  /// <summary>
  /// Two 4x3 frames without frame headers, built by hand. A: bottom line 2 opaque then 2 clear,
  /// then 1 clear and 3 opaque, then 4 opaque. B: a clear line, then 2 opaque and 2 clear, then 4 opaque.
  /// </summary>
  private const string _CEL = "02000000100000001e00000028000000020102feff030304050406070809fc020a0bfe040c0d0e0f";

  /// <summary>
  /// The same file through DevilutionX's cel2clx --width 4 and clx2png (Unlicense, run locally):
  /// frames stacked top to bottom, rows from the top, 0xFF where nothing is drawn.
  /// </summary>
  private const string _ORACLE = "06070809ff0304050102ffff0c0d0e0f0a0bffffffffffff";

  private static byte[] _Hex(string hex) => Convert.FromHexString(hex);

  private static byte[] _AsOracle(DiabloFrame frame)
    => frame.Pixels.Select((p, i) => frame.Opaque[i] ? p : (byte)0xFF).ToArray();

  [Test]
  [Category("Unit")]
  public void Table_IsParsedAndWidthsInferred() {
    var file = DiabloCelReader.FromBytes(_Hex(_CEL));
    Assert.Multiple(() => {
      Assert.That(file.Grouped, Is.False);
      Assert.That(DiabloCelFile.ImageCount(file), Is.EqualTo(2));
      Assert.That(file.Frames.Select(f => (f.Width, f.Height)), Is.EqualTo(new[] { (4, 3), (4, 3) }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Pixels_MatchDevilutionXTools() {
    var file = DiabloCelReader.FromBytes(_Hex(_CEL));
    var actual = _AsOracle(file.Frames[0]).Concat(_AsOracle(file.Frames[1])).ToArray();
    Assert.That(actual, Is.EqualTo(_Hex(_ORACLE)));
  }

  [Test]
  [Category("Unit")]
  public void FrameHeader_GivesTheWidthOfTallFrames() {
    // 2 wide, 33 lines of two opaque pixels: the second block starts after 32 lines.
    var body = Enumerable.Range(0, 33).SelectMany(i => new byte[] { 2, (byte)i, (byte)i }).ToArray();
    var frame = new byte[10 + body.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(frame, 10);
    BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), 10 + 32 * 3);
    body.CopyTo(frame, 10);
    var data = new byte[12 + frame.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 12);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)data.Length);
    frame.CopyTo(data, 12);
    var decoded = DiabloCelReader.FromBytes(data).Frames[0];
    Assert.That((decoded.Width, decoded.Height), Is.EqualTo((2, 33)));
    Assert.That(decoded.Pixels[^1], Is.Zero, "the bottom line comes first");
  }

  [Test]
  [Category("Unit")]
  public void Groups_AreRead() {
    var table = _Hex(_CEL);
    var data = new byte[8 + 2 * table.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 8);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(8 + table.Length));
    table.CopyTo(data, 8);
    table.CopyTo(data, 8 + table.Length);
    var file = DiabloCelReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(file.Grouped, Is.True);
      Assert.That(file.Groups.Select(g => g.Count), Is.EqualTo(new[] { 2, 2 }));
      Assert.That(DiabloCelWriter.ToBytes(file).Length, Is.GreaterThan(8));
      Assert.That(DiabloCelReader.FromBytes(DiabloCelWriter.ToBytes(file)).Groups, Has.Count.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void LevelTiles_UseTheTileEncodings() {
    // A level CEL: a square frame (0x400 bytes) and a left triangle (0x220 bytes).
    var square = Enumerable.Range(0, 0x400).Select(i => (byte)(i % 251 + 1)).ToArray();
    var triangle = new byte[0x220];
    var at = 0;
    for (var line = 0; line < 32; ++line) {
      var width = line < 16 ? 2 * (line + 1) : 32 - 2 * (line - 15);
      if (width % 4 == 2)
        at += 2;
      for (var x = 0; x < width; ++x)
        triangle[at++] = (byte)(line + 1);
    }

    var data = new byte[16 + 0x400 + 0x220];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 16 + 0x400);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), (uint)data.Length);
    square.CopyTo(data, 16);
    triangle.CopyTo(data, 16 + 0x400);
    var file = DiabloCelReader.FromBytes(data);
    var tri = file.Frames[1];
    Assert.Multiple(() => {
      Assert.That(file.Frames[0].LevelType, Is.EqualTo(DiabloLevelFrameType.Square));
      Assert.That(file.Frames[0].Pixels[31 * 32], Is.EqualTo(1), "the first stored line is the bottom one");
      Assert.That(tri.LevelType, Is.EqualTo(DiabloLevelFrameType.LeftTriangle));
      Assert.That(tri.Opaque[31 * 32 + 29], Is.False);
      Assert.That(tri.Opaque[31 * 32 + 30], Is.True);
      Assert.That(tri.Pixels[31 * 32 + 31], Is.EqualTo(1));
      Assert.That(tri.Opaque.Take(32), Is.All.False, "the top line is empty");
    });
  }

  /// <summary>A level CEL of a square frame (0x400 bytes) and a left triangle (0x220 bytes).</summary>
  private static byte[] _LevelCel() {
    var square = Enumerable.Range(0, 0x400).Select(i => (byte)(i % 251 + 1)).ToArray();
    var triangle = new byte[0x220];
    var at = 0;
    for (var line = 0; line < 32; ++line) {
      var width = line < 16 ? 2 * (line + 1) : 32 - 2 * (line - 15);
      if (width % 4 == 2)
        at += 2;
      for (var x = 0; x < width; ++x)
        triangle[at++] = (byte)(line + 1);
    }

    var data = new byte[16 + 0x400 + 0x220];
    BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 16 + 0x400);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), (uint)data.Length);
    square.CopyTo(data, 16);
    triangle.CopyTo(data, 16 + 0x400);
    return data;
  }

  private static byte[] _Words(params ushort[] words) {
    var bytes = new byte[words.Length * 2];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), words[i]);
    return bytes;
  }

  private static void _Companions<T>(T file, FileInfo target) where T : IImageFormatWriter<T> => T.WriteCompanions(file, target);

  [Test]
  [Category("Integration")]
  public void LevelTiles_WithMinAndTil_DrawSubTilesAndTiles_AndWriteBack() {
    var cel = _LevelCel();
    // Sub-tile 0: the square top left, the triangle (type 2) top right. Sub-tile 1: the square bottom right.
    var min = _Words([0x0001, 0x2002, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x0001]);
    var til = _Words(0, 1, 0, 1);
    var root = Directory.CreateTempSubdirectory("cel");
    try {
      var path = Path.Combine(root.FullName, "l1.cel");
      File.WriteAllBytes(path, cel);
      File.WriteAllBytes(Path.ChangeExtension(path, ".min"), min);
      File.WriteAllBytes(Path.ChangeExtension(path, ".til"), til);
      var file = DiabloCelReader.FromFile(new(path));
      var level = file.Level!;
      var square = file.Frames[0];
      var sub0 = level.DrawSubTile(0, file.Frames);
      var sub1 = level.DrawSubTile(1, file.Frames);
      var tile = level.DrawTile(0, file.Frames);
      Assert.Multiple(() => {
        Assert.That(level.FramesPerSubTile, Is.EqualTo(DiabloLevel.ShortSubTile));
        Assert.That(DiabloCelFile.ImageCount(file), Is.EqualTo(5));
        Assert.That(file.Frames[1].LevelType, Is.EqualTo(DiabloLevelFrameType.LeftTriangle));
        Assert.That((sub0.Width, sub0.Height), Is.EqualTo((64, 160)));
        Assert.That(sub0.Pixels[5 * 64 + 7], Is.EqualTo(square.Pixels[5 * 32 + 7]));
        Assert.That(sub0.Opaque[31 * 64 + 62], Is.True, "the triangle's bottom line");
        Assert.That(sub0.Opaque[31 * 64 + 61], Is.False);
        Assert.That(sub1.Pixels[(128 + 3) * 64 + 32 + 4], Is.EqualTo(square.Pixels[3 * 32 + 4]));
        Assert.That(sub1.Opaque[0], Is.False);
        Assert.That((tile.Width, tile.Height), Is.EqualTo((128, 192)));
        Assert.That(tile.Pixels[5 * 128 + 40], Is.EqualTo(square.Pixels[5 * 32 + 8]), "sub-tile 0 at (32, 0)");
        Assert.That(tile.Pixels[(16 + 2) * 128 + 3], Is.EqualTo(square.Pixels[2 * 32 + 3]), "sub-tile 0 again at (0, 16)");
        Assert.That(DiabloCelFile.ToRawImage(file, 4).Width, Is.EqualTo(128));
        Assert.That(DiabloCelWriter.ToBytes(file), Is.EqualTo(cel), "level frames are written headerless in their types");
      });

      var target = new FileInfo(Path.Combine(root.FullName, "copy.cel"));
      File.WriteAllBytes(target.FullName, DiabloCelWriter.ToBytes(file));
      _Companions(file, target);
      Assert.That(File.ReadAllBytes(Path.ChangeExtension(target.FullName, ".min")), Is.EqualTo(min));
      Assert.That(File.ReadAllBytes(Path.ChangeExtension(target.FullName, ".til")), Is.EqualTo(til));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void LevelFrame_NotOfItsTypesShape_IsWrittenAsType1_AndTheMinFollows() {
    var file = DiabloCelReader.FromBytes(_LevelCel());
    var square = file.Frames[0];
    var opaque = (bool[])square.Opaque.Clone();
    opaque[0] = false;
    var holed = square with { Opaque = opaque };
    var (_, type) = DiabloSpriteCodec.EncodeLevel(holed);
    var level = DiabloLevel.Read(_Words(0x0001, 0x2002, 0, 0, 0, 0, 0, 0, 0, 0), [], 2, "l1.cel")!;
    Assert.Multiple(() => {
      Assert.That(type, Is.EqualTo(DiabloLevelFrameType.Transparent));
      Assert.That(level.ToMin([holed, file.Frames[1]]), Is.EqualTo(_Words(0x1001, 0x2002, 0, 0, 0, 0, 0, 0, 0, 0)));
    });
  }

  [Test]
  [Category("Unit")]
  public void LevelMin_SubTileSize_FollowsTheFileAndName() {
    var twenty = new byte[160 * 2];
    BinaryPrimitives.WriteUInt16LittleEndian(twenty, 0x0001);
    Assert.Multiple(() => {
      Assert.That(DiabloLevel.Read(twenty, [], 1, "l1.cel")!.FramesPerSubTile, Is.EqualTo(10));
      Assert.That(DiabloLevel.Read(twenty, [], 1, "town.cel")!.FramesPerSubTile, Is.EqualTo(16));
      Assert.That(DiabloLevel.Read(new byte[32 * 3], [], 1, "l1.cel")!.FramesPerSubTile, Is.EqualTo(16));
      Assert.That(DiabloLevel.Read(_Words(0x0003, 0, 0, 0, 0, 0, 0, 0, 0, 0), [], 2, "l1.cel"), Is.Null, "names a frame the CEL lacks");
      Assert.That(DiabloLevel.Read(_Words(0x7001, 0, 0, 0, 0, 0, 0, 0, 0, 0), [], 2, "l1.cel"), Is.Null, "type 7");
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_RoundTrips() {
    var file = DiabloCelReader.FromBytes(_Hex(_CEL));
    var back = DiabloCelReader.FromBytes(DiabloCelWriter.ToBytes(file));
    Assert.That(back.Frames.Select(_AsOracle), Is.EqualTo(file.Frames.Select(_AsOracle)));
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTripsWithCompanionPalette() {
    // 40x40: more than 32 lines, so the frame header carries the width.
    var rgba = new byte[40 * 40 * 4];
    for (var i = 0; i < 1600; ++i) {
      rgba[i * 4] = (byte)(i % 4 * 60);
      rgba[i * 4 + 1] = (byte)(i / 40 % 4 * 80);
      rgba[i * 4 + 2] = 40;
      rgba[i * 4 + 3] = i % 5 == 0 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 40, Height = 40, Format = PixelFormat.Rgba32, PixelData = rgba };
    var root = Directory.CreateTempSubdirectory("cel");
    try {
      var target = new FileInfo(Path.Combine(root.FullName, "sprite.cel"));
      FormatIO.WriteToFile<DiabloCelFile>(image, target);
      var back = DiabloCelFile.ToRawImage(DiabloCelReader.FromFile(target)).ToRgba32();
      Assert.That(back, Is.EqualTo(rgba.Select((b, i) => rgba[i / 4 * 4 + 3] == 0 ? (byte)0 : b).ToArray()));
      Assert.That(FormatRegistry.DetectFromFile(target), Is.EqualTo(ImageFormat.DiabloCel));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Hex(_CEL);
    for (var length = 0; length < bytes.Length; ++length)
      Assert.That(DiabloCelReader.IsValid(bytes.AsSpan(0, length)), Is.False, $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void ForeignCel_IsRefused() {
    Assert.Multiple(() => {
      Assert.That(DiabloCelReader.IsValid("KiSS\x20\x00\x00\x00 not a diablo sprite"u8), Is.False);
      Assert.That(DiabloCelReader.IsValid(new byte[] { 0x19, 0x91, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0 }), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdFrameCount_IsRefusedBeforeAllocating() {
    var bytes = _Hex(_CEL);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x7FFFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => DiabloCelReader.FromBytes(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
