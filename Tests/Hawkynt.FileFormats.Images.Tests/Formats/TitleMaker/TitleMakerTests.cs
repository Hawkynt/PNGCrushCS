using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TitleMaker.Tests;

[TestFixture]
[Category("Unit")]
public sealed class TitleMakerTests {

  private static readonly string[] _Names = ["vga", "ega", "cga", "egam"];

  private static byte[] _Gif(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "TitleMakerFixtures", name + ".gif"));

  /// <summary>An MZ-shaped prefix that is not a program: the letters, then zeros.</summary>
  private static byte[] _Prefix(int length = 512) {
    var prefix = new byte[length];
    prefix[0] = (byte)'M';
    prefix[1] = (byte)'Z';
    return prefix;
  }

  /// <summary>Concatenates a prefix, four streams and the index of their absolute offsets, independently of the writer.</summary>
  private static byte[] _File(byte[] prefix, IReadOnlyList<byte[]> gifs, Func<uint[], uint[]>? index = null) {
    var offsets = new uint[gifs.Count];
    var stream = new MemoryStream();
    stream.Write(prefix);
    for (var i = 0; i < gifs.Count; ++i) {
      offsets[i] = (uint)stream.Length;
      stream.Write(gifs[i]);
    }

    var word = new byte[4];
    foreach (var offset in index?.Invoke(offsets) ?? offsets) {
      BinaryPrimitives.WriteUInt32LittleEndian(word, offset);
      stream.Write(word);
    }

    return stream.ToArray();
  }

  private static byte[][] _Displays(string vga = "vga") => [_Gif(vga), _Gif("ega"), _Gif("cga"), _Gif("egam")];

  private static byte[] _Valid() => _File(_Prefix(), _Displays());

  [Test]
  public void Read_GivesTheFourDisplaysInOrder_WithEveryPixelOfTheirPattern() {
    var file = TitleMakerReader.FromBytes(_Valid());

    Assert.That(TitleMakerFile.ImageCount(file), Is.EqualTo(4));
    for (var page = 0; page < 4; ++page) {
      var display = (TitleMakerDisplay)page;
      var image = TitleMakerFile.ToRawImage(file, page);
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((display.Width(), display.Height(), PixelFormat.Indexed8)), display.ToString());
      Assert.That(image.PaletteCount, Is.EqualTo(display.MaximumColors()), display.ToString());
      for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x)
        if (image.PixelData[y * image.Width + x] != ((x / 40) + (y / 25)) % display.MaximumColors())
          Assert.Fail($"{display} pixel ({x}, {y}) is {image.PixelData[y * image.Width + x]}");
    }
  }

  [Test]
  public void ReadAndWrite_GiveTheSameBytes_MetadataIncluded() {
    var data = _File(_Prefix(777), _Displays("vga-comment"));

    var file = TitleMakerReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That(file.Stub, Is.EqualTo(_Prefix(777)));
      Assert.That(file.Displays[0], Is.EqualTo(_Gif("vga-comment")));
      Assert.That(TitleMakerWriter.ToBytes(file), Is.EqualTo(data));
    });
  }

  [Test]
  public void Create_FromStubAndRasters_EncodesGif87aThatReadsBack() {
    var source = TitleMakerReader.FromBytes(_Valid());
    var rasters = Enumerable.Range(0, 4).Select(i => TitleMakerFile.ToRawImage(source, i)).ToArray();

    var data = TitleMakerWriter.Create(_Prefix(), rasters);
    var back = TitleMakerReader.FromBytes(data);

    for (var i = 0; i < 4; ++i) {
      Assert.That(back.Displays[i].AsSpan(0, 6).ToArray(), Is.EqualTo("GIF87a"u8.ToArray()), $"display {i}");
      var image = TitleMakerFile.ToRawImage(back, i);
      Assert.That(image.PixelData, Is.EqualTo(rasters[i].PixelData), $"display {i}");
      Assert.That(image.Palette!.AsSpan(0, rasters[i].PaletteCount * 3).ToArray(), Is.EqualTo(rasters[i].Palette!.AsSpan(0, rasters[i].PaletteCount * 3).ToArray()), $"display {i}");
    }
  }

  [Test]
  public void Create_FromIndependentGifs_IsTheConcatenationMakeTitlBuilds() {
    Assert.That(TitleMakerWriter.Create(_Prefix(), _Displays()), Is.EqualTo(_Valid()));
  }

  private static RawImage _Indexed(TitleMakerDisplay display, int colors, byte fill = 0, int? width = null, byte[]? alpha = null)
    => new() {
      Width = width ?? display.Width(), Height = display.Height(), Format = PixelFormat.Indexed8,
      PixelData = Enumerable.Repeat(fill, (width ?? display.Width()) * display.Height()).ToArray(),
      Palette = new byte[colors * 3], PaletteCount = colors, AlphaTable = alpha,
    };

  private static IEnumerable<TestCaseData> Unauthorable() {
    RawImage[] Good() => [_Indexed(TitleMakerDisplay.Vga, 16), _Indexed(TitleMakerDisplay.Ega, 16), _Indexed(TitleMakerDisplay.Cga, 2), _Indexed(TitleMakerDisplay.EgaMonochrome, 2)];
    var rasters = Good(); rasters[2] = _Indexed(TitleMakerDisplay.Cga, 4);
    yield return new TestCaseData((object)rasters).SetName("Create_Refuses_CgaWithFourColours");
    rasters = Good(); rasters[0] = _Indexed(TitleMakerDisplay.Vga, 16, width: 320);
    yield return new TestCaseData((object)rasters).SetName("Create_Refuses_WrongGeometry");
    rasters = Good(); rasters[1] = _Indexed(TitleMakerDisplay.Ega, 16, fill: 16);
    yield return new TestCaseData((object)rasters).SetName("Create_Refuses_IndexOutsideThePalette");
    rasters = Good(); rasters[0] = _Indexed(TitleMakerDisplay.Vga, 16, alpha: [0, .. Enumerable.Repeat((byte)255, 15)]);
    yield return new TestCaseData((object)rasters).SetName("Create_Refuses_Transparency");
    rasters = Good(); rasters[3] = new RawImage { Width = 640, Height = 350, Format = PixelFormat.Rgb24, PixelData = new byte[640 * 350 * 3] };
    yield return new TestCaseData((object)rasters).SetName("Create_Refuses_FullColourInsteadOfQuantising");
    yield return new TestCaseData((object)Good()[..3]).SetName("Create_Refuses_ThreeDisplays");
  }

  [TestCaseSource(nameof(Unauthorable))]
  public void Create_Refuses(RawImage[] rasters) {
    Assert.Throws<InvalidDataException>(() => TitleMakerWriter.Create(_Prefix(), rasters));
  }

  [Test]
  public void Create_RefusesAStubThatIsNotMz() {
    Assert.Throws<InvalidDataException>(() => TitleMakerWriter.Create(new byte[16], _Displays()));
  }

  [Test]
  public void Info_ComesFromTheWholeFile_NotAShortHeader() {
    var data = _Valid();

    Assert.Multiple(() => {
      Assert.That(TitleMakerFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(640, 480, 4, "Indexed", "GIF LZW", 4)));
      Assert.That(TitleMakerFile.ReadImageInfo(data.AsSpan(0, 64)), Is.Null);
    });
  }

  private static IEnumerable<TestCaseData> Malformed() {
    TestCaseData Case(string name, byte[] data) => new TestCaseData(data).SetName("Read_Refuses_" + name);
    var d = _Displays();
    yield return Case("MzAlone", _Prefix(4096));
    yield return Case("OneAppendedGif", [.. _Prefix(), .. _Gif("vga")]);
    yield return Case("RenamedGif", _Gif("vga"));
    yield return Case("SwappedDisplays", _File(_Prefix(), [d[1], d[0], d[2], d[3]]));
    yield return Case("OffsetIntoTheStub", _File(_Prefix(), d, o => [o[0] - 100, o[1], o[2], o[3]]));
    yield return Case("OffsetPastTheEnd", _File(_Prefix(), d, o => [o[0], o[1], o[2], uint.MaxValue]));
    yield return Case("DescendingOffsets", _File(_Prefix(), d, o => [o[1], o[0], o[2], o[3]]));
    yield return Case("OffsetThatWrapsTheEndCheck", _File(_Prefix(), d, o => [0xFFFFFFF8, o[1], o[2], o[3]]));
    var truncated = d.Select(g => g.ToArray()).ToArray();
    truncated[2] = [.. truncated[2][..^40], 0x3B];
    yield return Case("TruncatedLzwData", _File(_Prefix(), truncated));
    var animated = d.Select(g => g.ToArray()).ToArray();
    var frame = d[2][(13 + 6)..^1];
    animated[2] = [.. d[2][..^1], .. frame, 0x3B];
    yield return Case("TwoFrames", _File(_Prefix(), animated));
    var shifted = d.Select(g => g.ToArray()).ToArray();
    shifted[0][13 + 48 + 1] = 8; // the image descriptor's left edge
    yield return Case("ImageNotFullScreen", _File(_Prefix(), shifted));
  }

  [TestCaseSource(nameof(Malformed))]
  public void Read_Refuses(byte[] data) {
    Assert.Throws<InvalidDataException>(() => TitleMakerReader.FromBytes(data));
  }

  [Test]
  public void Registry_TakesTheExecutable_OnlyWhenItIsATitleMakerFile() {
    using var scratch = new Scratch();
    var title = scratch.Write("title.exe", _Valid());
    var program = scratch.Write("other.exe", _Prefix(4096));

    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(_Valid()), Is.EqualTo(ImageFormat.TitleMaker));
      Assert.That(FormatRegistry.DetectFromFile(title), Is.EqualTo(ImageFormat.TitleMaker));
      Assert.That(FormatRegistry.DetectFromFile(program), Is.Not.EqualTo(ImageFormat.TitleMaker));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Not.Contain(ImageFormat.TitleMaker));
      Assert.That(FormatRegistry.Read(title)!.Width, Is.EqualTo(640));
    });
  }

  private sealed class Scratch : IDisposable {
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("titlemaker-");

    public FileInfo Write(string name, byte[] data) {
      var file = new FileInfo(Path.Combine(this._directory.FullName, name));
      File.WriteAllBytes(file.FullName, data);
      return file;
    }

    public void Dispose() => this._directory.Delete(true);
  }
}
