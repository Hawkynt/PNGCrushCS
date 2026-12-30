using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Artworx;
using FileFormat.BinaryText;
using FileFormat.Core;
using FileFormat.IceDraw;
using FileFormat.PcBoard;
using FileFormat.TextMode;
using FileFormat.Tundra;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TextScreens.Tests;

/// <summary>Artworx (.adf), iCE Draw (.idf), Binary Text (.bin), PCBoard (.pcb) and TUNDRA Draw (.tnd): what they show is a text screen.</summary>
[TestFixture]
public sealed class TextScreenFileTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name));

  private static RawImage _Read(string name) => FormatRegistry.Read(new FileInfo(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name)))!;

  /// <summary>Cells of the character A in changing colours.</summary>
  private static byte[] _Cells(int count, byte character = (byte)'A')
    => [.. Enumerable.Range(0, count).SelectMany(i => new[] { character, (byte)(i / 7 % 8 << 4 | 15 - i / 5 % 4) })];

  /// <summary>Data with a SAUCE record behind it.</summary>
  private static byte[] _WithSauce(byte[] data, SauceRecord sauce) {
    using MemoryStream target = new();
    target.Write(data);
    target.WriteByte(0x1A);
    var record = new byte[128];
    record.AsSpan().Fill((byte)' ');
    Encoding.ASCII.GetBytes("SAUCE00").CopyTo(record, 0);
    BitConverter.GetBytes(sauce.FileSize).CopyTo(record, 90);
    record[94] = sauce.DataType;
    record[95] = sauce.FileType;
    BitConverter.GetBytes(sauce.TInfo1).CopyTo(record, 96);
    record.AsSpan(98, 6).Clear();
    record[104] = 0;
    record[105] = (byte)sauce.Flags;
    record.AsSpan(106).Clear();
    Encoding.ASCII.GetBytes(sauce.FontName).CopyTo(record, 106);
    target.Write(record);
    return target.ToArray();
  }

  /// <summary>A picture that a text screen can hold: 16 colours of six bits a channel, two a cell, at most 256 patterns.</summary>
  private static RawImage _Screen(int columns, int rows, int patterns, int seed = 5) {
    Random random = new(seed);
    var palette = Enumerable.Range(0, 48).Select(_ => random.Next(64)).Select(v => (byte)(v << 2 | v >> 4)).ToArray();
    var shapes = Enumerable.Range(0, patterns).Select(_ => { var shape = new byte[16]; random.NextBytes(shape); return shape; }).ToArray();
    var pixels = new byte[columns * 8 * rows * 16];
    for (var cell = 0; cell < columns * rows; ++cell) {
      var (shape, ground, letter) = (shapes[random.Next(patterns)], (byte)random.Next(16), (byte)random.Next(16));
      for (var dot = 0; dot < 128; ++dot)
        pixels[(cell / columns * 16 + dot / 8) * columns * 8 + cell % columns * 8 + dot % 8] = (shape[dot / 8] & (0x80 >> (dot % 8))) != 0 ? letter : ground;
    }

    return new() { Width = columns * 8, Height = rows * 16, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 16 };
  }

  // Given files made from the specification, when they are read, then the picture is the one another program draws.

  [TestCase("colours.adf", "colours.adf.ansilove.png", ImageFormat.Artworx)]
  [TestCase("runs.idf", "runs.idf.ansilove.png", ImageFormat.IceDraw)]
  [TestCase("nine-dots.bin", "nine-dots.bin.ansilove.png", ImageFormat.BinaryText)]
  [TestCase("plain.bin", "plain.bin.ffmpeg.png", ImageFormat.BinaryText)]
  [TestCase("codes.pcb", "codes.pcb.ansilove.png", ImageFormat.PcBoard)]
  [TestCase("colours.tnd", "colours.tnd.ansilove.png", ImageFormat.Tundra)]
  [Category("Integration")]
  public void Read_IsThePictureOfTheOtherProgram(string name, string expected, ImageFormat format) {
    var picture = _Read(name);
    var other = _Read(expected);

    Assert.That(FormatRegistry.DetectFromFile(new FileInfo(Path.Combine(AppContext.BaseDirectory, "TextScreenFixtures", name))), Is.EqualTo(format));
    Assert.That((picture.Width, picture.Height), Is.EqualTo((other.Width, other.Height)));
    if (name != "plain.bin")
      Assert.That(picture.ToRgb24(), Is.EqualTo(other.ToRgb24()));
    else // FFmpeg takes the bit of blinking for a bright ground.
      Assert.That(BinaryTextFile.ToRawImage(BinaryTextReader.FromBytes(_Fixture(name)) with { Sauce = new() { Flags = SauceFlags.NonBlink } }).ToRgb24(), Is.EqualTo(other.ToRgb24()));

    var info = FormatRegistry.GetEntry(format)!.ReadImageInfo!(_Fixture(name))!.Value;
    Assert.That((info.Width, info.Height), Is.EqualTo((picture.Width, picture.Height)));
  }

  [TestCase("colours.adf", ImageFormat.Artworx)]
  [TestCase("runs.idf", ImageFormat.IceDraw)]
  [TestCase("colours.tnd", ImageFormat.Tundra)]
  [Category("Unit")]
  public void DetectFromBytes_KnowsTheFormat(string name, ImageFormat format)
    => Assert.That(FormatRegistry.DetectFromBytes(_Fixture(name)), Is.EqualTo(format));

  [Test]
  [Category("Unit")]
  public void Artworx_Colour6_IsEntry20() {
    var file = ArtworxReader.FromBytes(_Fixture("colours.adf"));

    Assert.That(ArtworxFile.ToRawImage(file).Palette![18..21], Is.EqualTo(new byte[] { 63 << 2 | 3, 40 << 2 | 2, 9 << 2 }));
    Assert.That(file.Palette[18..21], Is.EqualTo(new byte[] { 42, 42, 0 }));
  }

  [TestCase("colours.adf")]
  [TestCase("nine-dots.bin")]
  [TestCase("plain.bin")]
  [Category("Integration")]
  public void Write_OfAFileThatWasRead_IsTheSameFile(string name) {
    var data = _Fixture(name);
    var written = name.EndsWith(".adf", StringComparison.Ordinal) ? ArtworxWriter.ToBytes(ArtworxReader.FromBytes(data)) : BinaryTextWriter.ToBytes(BinaryTextReader.FromBytes(data));
    Assert.That(written, Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void Sauce_BecomesTextOfThePicture_AndIsWrittenFromIt() {
    var entries = _Read("nine-dots.bin").Metadata!.TextEntries;
    Assert.That(entries.Select(e => (e.Keyword, e.Text)), Is.EqualTo(new[] {
      ("Title", "Blocks & Büchsen"), ("Author", "Somebody"), ("Group", "Nobody"), ("Creation Time", "20261230"),
      ("Comment", "First line\n\nThird line, code page 437: ░▒▓"),
    }));

    var picture = _Screen(80, 2, 9);
    foreach (var format in new[] { ImageFormat.Artworx, ImageFormat.IceDraw, ImageFormat.BinaryText, ImageFormat.PcBoard, ImageFormat.Tundra }) {
      var written = FormatRegistry.Write(new RawImage {
        Width = picture.Width, Height = picture.Height, Format = picture.Format, PixelData = picture.PixelData,
        Palette = picture.Palette, PaletteCount = 16, Metadata = new() { TextEntries = entries },
      }, format)!;
      Assert.That(FormatRegistry.GetEntry(format)!.LoadRawImageFromBytes!(written)!.Metadata!.TextEntries, Is.EqualTo(entries), format.ToString());
    }
  }

  // Given a picture a text screen can hold, when it is written and read again, then nothing is lost.

  [TestCase(ImageFormat.Artworx, 1, 1)]
  [TestCase(ImageFormat.Artworx, 25, 256)]
  [TestCase(ImageFormat.IceDraw, 1, 1)]
  [TestCase(ImageFormat.IceDraw, 25, 256)]
  [Category("Integration")]
  public void WriteAndRead_KeepsAPictureThatFits(ImageFormat format, int rows, int patterns) {
    var picture = _Screen(80, rows, patterns);
    var written = FormatRegistry.Write(picture, format)!;

    Assert.That(FormatRegistry.DetectFromBytes(written), Is.EqualTo(format));
    Assert.That(FormatRegistry.GetEntry(format)!.LoadRawImageFromBytes!(written)!.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [TestCase(2)]
  [TestCase(80)]
  [TestCase(160)]
  [TestCase(510)]
  [Category("Integration")]
  public void WriteAndRead_KeepsWhatBinaryTextDrew(int columns) {
    var cells = new byte[columns * 6];
    new Random(columns).NextBytes(cells);
    var picture = BinaryTextFile.ToRawImage(new() { ColumnCount = columns, Cells = cells, Sauce = new() { Flags = SauceFlags.NonBlink } });
    var written = BinaryTextWriter.ToBytes(BinaryTextFile.FromRawImage(picture));

    Assert.That(BinaryTextFile.ToRawImage(BinaryTextReader.FromBytes(written)).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Integration")]
  public void Write_WithMorePatternsThanGlyphs_StaysNear() {
    // 400 patterns of which each is one of 100 with a single dot changed.
    var picture = _Screen(80, 25, 100);
    var pixels = (byte[])picture.PixelData.Clone();
    for (var cell = 0; cell < 80 * 25; cell += 5) {
      var at = cell / 80 * 16 * 640 + cell % 80 * 8;
      pixels[at + cell / 5 % 8 + cell / 40 % 16 * 640] = pixels[at + 7 + 15 * 640];
    }

    RawImage changed = new() { Width = 640, Height = 400, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = picture.Palette, PaletteCount = 16 };
    var back = ArtworxFile.ToRawImage(ArtworxFile.FromRawImage(changed)).ToRgb24();
    var source = changed.ToRgb24();
    var different = Enumerable.Range(0, pixels.Length).Count(i => !back.AsSpan(i * 3, 3).SequenceEqual(source.AsSpan(i * 3, 3)));
    Assert.That(different, Is.LessThan(400));
  }

  [TestCase(ImageFormat.Artworx, 320, 200)]
  [TestCase(ImageFormat.Artworx, 640, 200)]
  [TestCase(ImageFormat.IceDraw, 648, 16)]
  [TestCase(ImageFormat.BinaryText, 24, 16)]
  [TestCase(ImageFormat.PcBoard, 640, 200)]
  [TestCase(ImageFormat.PcBoard, 644, 16)]
  [TestCase(ImageFormat.Tundra, 640, 8)]
  [TestCase(ImageFormat.Tundra, 641, 16)]
  [TestCase(ImageFormat.Tundra, 32776, 16)]
  [TestCase(ImageFormat.BinaryText, 4096, 16)]
  [Category("Unit")]
  public void Write_OfASizeThatIsNotWholeCells_IsRefused(ImageFormat format, int width, int height) {
    RawImage picture = new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = new byte[width * height * 3] };
    Assert.That(() => FormatRegistry.Write(picture, format), Throws.ArgumentException);
  }

  // iCE Draw

  [Test]
  [Category("Unit")]
  public void IceDraw_Write_PacksRunsAndCharacterOne() {
    byte[] cells = [
      .. Enumerable.Repeat(new byte[] { 65, 7 }, 300).SelectMany(static c => c),
      1, 0, 1, 9, 66, 7, 66, 7,
      .. Enumerable.Range(0, 16).SelectMany(static i => new byte[] { (byte)(70 + i), 7 }),
    ];
    IceDrawFile file = new() { Window = (0, 0, 79, 21), Cells = cells, Font = new byte[4096], Palette = new byte[48] };
    var packed = IceDrawWriter.ToBytes(file)[12..^4144];

    Assert.That(packed[..12], Is.EqualTo(new byte[] { 1, 0, 255, 0, 65, 7, 1, 0, 45, 0, 65, 7 }));
    Assert.That(packed[12..28], Is.EqualTo(new byte[] { 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 9, 66, 7, 66, 7 }));
    Assert.That(packed[^6..], Is.EqualTo(new byte[] { 1, 0, 1, 0, 85, 7 }));
    Assert.That(IceDrawReader.FromBytes(IceDrawWriter.ToBytes(file)).Cells, Is.EqualTo(cells));
  }

  [Test]
  [Category("Unit")]
  public void IceDraw_LastRow_IsLeftOutOnlyIfItIsFiller() {
    byte[] File(byte[] cells) => [4, (byte)'1', (byte)'.', (byte)'4', 0, 0, 0, 0, 79, 0, 21, 0, .. cells, .. new byte[4096 + 48]];

    Assert.That(IceDrawReader.FromBytes(File([.. _Cells(80), .. new byte[96]])).RowCount, Is.EqualTo(1));
    Assert.That(() => IceDrawReader.FromBytes(File(_Cells(81))), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => IceDrawReader.FromBytes(File([])), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => IceDrawReader.FromBytes(File([.. _Cells(80), 1, 0, 9, 0])), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void IceDraw_WithMoreCellsThanAreDrawn_IsRefusedWithoutUnpackingThem() {
    byte[] file = [4, (byte)'1', (byte)'.', (byte)'4', 0, 0, 0, 0, 79, 0, 21, 0, .. Enumerable.Repeat(new byte[] { 1, 0, 255, 0, 65, 7 }, 200_000).SelectMany(r => r), .. new byte[4096 + 48]];
    Assert.That(() => IceDrawReader.FromBytes(file), Throws.InstanceOf<InvalidDataException>());
  }

  // Binary Text

  [TestCase(5, 40, 0, 1600, 80, Description = "half the columns are the file type")]
  [TestCase(5, 1, 80, 1600, 160, Description = "file type 1 with a width beside it")]
  [TestCase(1, 1, 80, 1600, 160, Description = "a record for ANSI files does not know the width")]
  [TestCase(1, 1, 80, 240, 80, Description = "not whole rows of 160, but of 80")]
  [TestCase(5, 0, 640, 1600, 160, Description = "binary text without a width")]
  [Category("Unit")]
  public void BinaryText_Width(int dataType, int fileType, int width, int cells, int columns) {
    var data = _WithSauce(_Cells(cells), new() { DataType = (byte)dataType, FileType = (byte)fileType, TInfo1 = (ushort)width });
    Assert.That(BinaryTextReader.FromBytes(data).ColumnCount, Is.EqualTo(columns));
  }

  [Test]
  [Category("Unit")]
  public void BinaryText_WithBytesBehindTheCells_GoesByTheLengthThatIsStated() {
    byte[] data = [.. _Cells(320), 0x1A, 0, 0];
    Assert.That(BinaryTextReader.FromBytes(_WithSauce(data, new() { DataType = 5, FileType = 80, FileSize = 640 })).RowCount, Is.EqualTo(2));
    Assert.That(() => BinaryTextReader.FromBytes(_WithSauce(data, new() { DataType = 5, FileType = 80, FileSize = 639 })), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void BinaryText_HighestBit_IsBlinkingUnlessSauceSaysGround() {
    byte[] cells = [.. Enumerable.Repeat(new byte[] { 0x20, 0x90 }, 160).SelectMany(c => c)];
    byte First(SauceFlags flags) => BinaryTextFile.ToRawImage(BinaryTextReader.FromBytes(_WithSauce(cells, new() { DataType = 5, FileType = 80, Flags = flags }))).PixelData[0];

    Assert.That(First(SauceFlags.None), Is.EqualTo(1));
    Assert.That(First(SauceFlags.NonBlink), Is.EqualTo(9));
  }

  [TestCase("IBM VGA", 16)]
  [TestCase("IBM VGA 437", 16)]
  [TestCase("IBM VGA50", 8)]
  [TestCase("IBM EGA43 437", 8)]
  [TestCase("IBM EGA", 14)]
  [TestCase("\x02\x10", 16, Description = "old records have anything there")]
  [Category("Unit")]
  public void BinaryText_Font_IsTheOneSauceNames(string name, int height) {
    var file = BinaryTextReader.FromBytes(_WithSauce(_Cells(160), new() { DataType = 5, FileType = 80, FontName = name }));
    Assert.That(BinaryTextFile.ToRawImage(file).Height, Is.EqualTo(height));
  }

  [Test]
  [Category("Unit")]
  public void BinaryText_FontThatIsNotHere_IsRefusedByName() {
    var file = BinaryTextReader.FromBytes(_WithSauce(_Cells(160), new() { DataType = 5, FileType = 80, FontName = "Amiga Topaz 1+" }));
    Assert.That(() => BinaryTextFile.ToRawImage(file), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("Amiga Topaz 1+"));
  }

  // Given a file that is something else, when it goes by one of the names, then it is refused.

  private static IEnumerable<TestCaseData> _OtherFiles() {
    var pixels = new byte[640 * 400 * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 7 / 640 ^ i % 251);

    RawImage noisy = new() { Width = 640, Height = 400, Format = PixelFormat.Rgb24, PixelData = pixels };
    RawImage flat = new() { Width = 640, Height = 400, Format = PixelFormat.Rgb24, PixelData = new byte[640 * 400 * 3] };
    foreach (var (what, picture) in new[] { ("noisy", noisy), ("flat", flat) })
      foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp }) {
        var data = FormatRegistry.Write(picture, format)!;
        // Cut or filled up to whole rows, or the length alone would tell.
        Array.Resize(ref data, (data.Length + 319) / 320 * 320);
        yield return new TestCaseData(data).SetArgDisplayNames($"{what} {format}");
      }

    var random = new byte[3200];
    new Random(3).NextBytes(random);
    yield return new TestCaseData(random).SetArgDisplayNames("random");
    yield return new TestCaseData(new byte[3200]).SetArgDisplayNames("zeros");
    yield return new TestCaseData(Enumerable.Repeat((byte)0xFF, 3200).ToArray()).SetArgDisplayNames("erased flash");
    yield return new TestCaseData(Array.Empty<byte>()).SetArgDisplayNames("nothing");
  }

  [TestCaseSource(nameof(_OtherFiles))]
  [Category("Unit")]
  public void Read_OfAnotherFile_IsRefused(byte[] data) {
    Assert.That(() => ArtworxReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => IceDrawReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => BinaryTextReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => PcBoardReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => TundraReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void Read_OfAFileThatEndsEarly_IsRefusedOrHasFewerRows() {
    foreach (var name in new[] { "colours.adf", "runs.idf", "nine-dots.bin", "plain.bin", "codes.pcb", "colours.tnd" }) {
      var data = _Fixture(name);
      for (var length = 0; length < data.Length; length += 1 + length / 40)
        try {
          var part = data[..length];
          var picture = Path.GetExtension(name) switch {
            ".adf" => ArtworxFile.ToRawImage(ArtworxReader.FromBytes(part)),
            ".idf" => IceDrawFile.ToRawImage(IceDrawReader.FromBytes(part)),
            ".pcb" => PcBoardFile.ToRawImage(PcBoardReader.FromBytes(part)),
            ".tnd" => TundraFile.ToRawImage(TundraReader.FromBytes(part)),
            _ => BinaryTextFile.ToRawImage(BinaryTextReader.FromBytes(part)),
          };
          Assert.That(picture.Height, Is.LessThanOrEqualTo(_Read(name).Height), $"{name} {length}");
        } catch (InvalidDataException) {
          // Refused.
        }
    }
  }

  [Test]
  [Category("Unit")]
  public void Read_OfAColourAbove63_IsRefused() {
    var artworx = _Fixture("colours.adf");
    artworx[100] = 64;
    Assert.That(() => ArtworxReader.FromBytes(artworx), Throws.InstanceOf<InvalidDataException>());

    var iceDraw = _Fixture("runs.idf");
    iceDraw[^1] = 64;
    Assert.That(() => IceDrawReader.FromBytes(iceDraw), Throws.InstanceOf<InvalidDataException>());
  }
}
