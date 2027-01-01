using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.DatumShiftGrid.Tests;

/// <summary>NADCON (.los, .las, .geo, .94) and NADCON 5 (.b) grids.</summary>
[TestFixture]
[Category("Unit")]
public sealed class NoaaGridTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "DatumShiftGridFixtures", name));

  private static bool _IsB(string name) => name.EndsWith(".b", StringComparison.Ordinal);

  private static byte[] _Again(string name, byte[] data) => _IsB(name) ? NoaaBGridFile.ToBytes(NoaaBGridFile.FromBytes(data)) : NadconGridFile.ToBytes(NadconGridFile.FromBytes(data));

  private static RawImage _Draw(string name, byte[] data) => _IsB(name) ? NoaaBGridFile.ToRawImage(NoaaBGridFile.FromBytes(data)) : NadconGridFile.ToRawImage(NadconGridFile.FromBytes(data));

  private static ImageInfo? _Info(string name, ReadOnlySpan<byte> data) => _IsB(name) ? NoaaBGridFile.ReadImageInfo(data) : NadconGridFile.ReadImageInfo(data);

  private static byte[] _Write(string name, RawImage picture) => _IsB(name) ? NoaaBGridFile.ToBytes(NoaaBGridFile.FromRawImage(picture)) : NadconGridFile.ToBytes(NadconGridFile.FromRawImage(picture));

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  private static float[] _Floats(int count) => Enumerable.Range(0, count).Select(static i => (i * 37 % 101 - 50) / 7f).ToArray();

  // ------------------------------------------------------------------------------------------
  // Against GDAL
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<(string Name, Func<byte[]> Make)> _Written() {
    foreach (var name in new[] { "los", "b" }) {
      yield return ($"written-noaa-gray8.{name}", () => _Write("." + name, _Picture(25, 5, PixelFormat.Gray8, 1, static i => (byte)(i * 2))));
      yield return ($"written-noaa-gray16.{name}", () => _Write("." + name, _Picture(24, 4, PixelFormat.Gray16, 2, static i => (byte)(i * 37))));
    }

    yield return ("written-narrowest.las", static () => NadconGridFile.ToBytes(new() {
      Title = "ÉTOILE", Width = 23, Height = 3, West = -161.25f, LongitudeStep = 0.25f, South = 18.5f, LatitudeStep = 0.125f, Values = _Floats(69),
    }));
    yield return ("written-vertcon.94", static () => NadconGridFile.ToBytes(new() {
      Program = "vertc2.0", Width = 24, Height = 2, West = -89, LongitudeStep = 0.05f, South = 24, LatitudeStep = 0.05f, Values = [.. _Floats(47), 9999],
    }));
    foreach (var isBigEndian in new[] { false, true })
      foreach (var (kind, values) in new (NoaaBGridKind, double[])[] {
        (NoaaBGridKind.Heights, [2999.9, -86, 6194, 0, 0.1, 3000]), (NoaaBGridKind.Int32, [int.MinValue, int.MaxValue, 0, -1, 70000, 5]),
        (NoaaBGridKind.Single, [-0.5, 0.1f, 1e20, 0, 1, 2]), (NoaaBGridKind.Int16, [short.MinValue, short.MaxValue, 0, -1, 300, 5]),
      })
        yield return ($"written-{kind}-{(isBigEndian ? "big" : "little")}.b", () => NoaaBGridFile.ToBytes(new() {
          Width = 3, Height = 2, South = -14.625, West = 189.25, LatitudeStep = 0.05, LongitudeStep = 0.025, IsBigEndian = isBigEndian, Kind = kind, Values = values,
        }));
  }

  private static IEnumerable<string[]> _Expected()
    => Encoding.UTF8.GetString(_Fixture("expected-noaa.tsv")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(static l => l.Split('\t'));

  private static IEnumerable<string> Names() => _Expected().Select(static e => e[0]);

  private static IEnumerable<TestCaseData> Grids() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Grids))]
  public void EveryValueAndThePlace_AgreeWithGdal(string[] expected) {
    var data = _Fixture(expected[0]);
    double Number(int column) => double.Parse(expected[column], CultureInfo.InvariantCulture);

    double[] values;
    (int, int) size;
    double[] place;
    if (_IsB(expected[0])) {
      var grid = NoaaBGridFile.FromBytes(data);
      // GDAL was given heights as the whole numbers they are stored as.
      values = grid.Kind == NoaaBGridKind.Heights ? Array.ConvertAll(grid.Values, static v => Math.Round((v - 3000) * 10)) : grid.Values;
      size = (grid.Width, grid.Height);
      place = [grid.West > 180 ? grid.West - 360 : grid.West, grid.LongitudeStep, grid.South + (grid.Height - 1) * grid.LatitudeStep, grid.LatitudeStep];
      Assert.That(grid.Kind switch { NoaaBGridKind.Int32 => "int32", NoaaBGridKind.Single => "float32", _ => "int16" }, Is.EqualTo(expected[4]));
    } else {
      var grid = NadconGridFile.FromBytes(data);
      values = Array.ConvertAll(grid.Values, static v => (double)v);
      size = (grid.Width, grid.Height);
      place = [grid.West, grid.LongitudeStep, grid.South + (grid.Height - 1) * (double)grid.LatitudeStep, grid.LatitudeStep];
    }

    Assert.That(size, Is.EqualTo(((int)Number(2), (int)Number(3))));
    Assert.That(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<double>(values))), Is.EqualTo(expected[9]).IgnoreCase);
    // GDAL gives the outer edge of the outermost cells, in single precision for NADCON, and the files the nodes in their middle.
    Assert.That(place, Is.EqualTo(new[] { Number(5) + Number(6) / 2, Number(6), Number(7) - Number(8) / 2, Number(8) }).Within(_IsB(expected[0]) ? 1e-9 : 2e-5));
  }

  [Test]
  public void TheWriters_StillWriteWhatGdalRead() {
    // Set to the fixture folder after a change to a writer; then run capture_noaa_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_SHIFT_GRID_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, make) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name), make());

    Assert.That(Names().Where(static n => n.StartsWith("written-", StringComparison.Ordinal)), Is.EquivalentTo(_Written().Select(static w => w.Name)));
    foreach (var (name, make) in _Written())
      Assert.That(make(), Is.EqualTo(_Fixture(name)), name);
  }

  [TestCaseSource(nameof(Names))]
  public void AFileWrittenAgain_IsTheSameFile(string name) {
    var data = _Fixture(name);
    if (!name.StartsWith("test", StringComparison.Ordinal)) {
      Assert.That(_Again(name, data), Is.EqualTo(data));
      return;
    }

    // GDAL's own two files leave the lengths around the records 0, which FORTRAN programs refuse.
    var again = _Again(name, data);
    var isBigEndian = NoaaBGridFile.FromBytes(data).IsBigEndian;
    Assert.That(new[] { 0, 48, 52, 64 }.Select(at => isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(again.AsSpan(at)) : BinaryPrimitives.ReadInt32LittleEndian(again.AsSpan(at))), Is.EqualTo(new[] { 44, 44, 8, 8 }));
    foreach (var at in new[] { 0, 48, 52, 64 })
      again.AsSpan(at, 4).Clear();
    Assert.That(again, Is.EqualTo(data));
  }

  // ------------------------------------------------------------------------------------------
  // What the files say
  // ------------------------------------------------------------------------------------------

  [TestCase("pvhpgn.los", "NADCON EXTRACTED REGION", "NADGRD")]
  [TestCase("pvhpgn.las", "NADCON EXTRACTED REGION", "NADGRD")]
  [TestCase("haw93-excerpt.geo", "GEOID EXTRACTED REGION", "GEOGRD")]
  [TestCase("vertcone-excerpt.94", "vertCONe.94", "vertc2.0")]
  public void TheHeadersOfRealGrids_AreRead(string name, string title, string program) {
    var grid = NadconGridFile.FromBytes(_Fixture(name));
    Assert.That((grid.Title, grid.Program, grid.Angle), Is.EqualTo((title, program, 0f)));
  }

  [TestCase("nadcon5.nad83_2007.nad83_2011.prvi.lat.trn.20160901.b", true)]
  [TestCase("guvd63.guvd04.guam.trn.b", false)]
  public void BothByteOrdersOfRealGrids_AreTold(string name, bool isBigEndian) {
    var grid = NoaaBGridFile.FromBytes(_Fixture(name));
    Assert.That((grid.IsBigEndian, grid.Kind), Is.EqualTo((isBigEndian, NoaaBGridKind.Single)));
  }

  [Test]
  public void Heights_AreTenthsAroundThreeThousandMetres() {
    foreach (var name in new[] { "written-Heights-big.b", "written-Heights-little.b" })
      Assert.That(NoaaBGridFile.FromBytes(_Fixture(name)).Values, Is.EqualTo(new[] { 2999.9, -86, 6194, 0, 0.1, 3000 }));
  }

  [Test]
  public void TheFirstValueOfAFile_IsTheSouthWest() {
    var nadcon = NadconGridFile.ToBytes(new() { Width = 23, Height = 2, Values = Enumerable.Range(0, 46).Select(static i => (float)i).ToArray() });
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(nadcon.AsSpan(96 + 4)), Is.EqualTo(23));
    var b = NoaaBGridFile.ToBytes(new() { Width = 2, Height = 2, Values = [3, 4, 1, 2] });
    Assert.That(BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(56)), Is.EqualTo(1));
  }

  // ------------------------------------------------------------------------------------------
  // Values as a picture
  // ------------------------------------------------------------------------------------------

  [Test]
  public void NodesWithoutDataOfVertcon_AreTransparent_AndStaySo() {
    var file = NadconGridFile.FromBytes(_Fixture("vertcone-excerpt.94"));
    var blanks = file.Values.Count(static v => v == 9999);
    Assert.That(blanks, Is.GreaterThan(0).And.LessThan(file.Values.Length));

    var image = NadconGridFile.ToRawImage(file);
    Assert.That(image.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(Enumerable.Range(0, file.Values.Length).Count(i => image.PixelData[i * 4 + 2] == 0), Is.EqualTo(blanks));
    Assert.That(NadconGridFile.FromRawImage(image).Values.Count(static v => v == 9999), Is.EqualTo(blanks));
  }

  [Test]
  public void NineThousandsInOtherPrograms_AreValues() {
    var grid = new NadconGridFile { Width = 23, Height = 1, Values = [.. new float[22], 9999] };
    Assert.That(NadconGridFile.ToRawImage(grid).HasAlpha, Is.False);
  }

  [Test]
  public void GreyPictures_ComeBackAsTheyWere([Values(".los", ".b")] string name) {
    foreach (var (width, height) in new[] { (1, 1), (1, 9), (7, 3), (23, 1), (64, 33) })
      foreach (var (format, bytes) in new[] { (PixelFormat.Gray8, 1), (PixelFormat.Gray16, 2) }) {
        var picture = _Picture(width, height, format, bytes, static i => (byte)(i * 73 + 5));
        if (!_IsB(name) && width < 23) {
          Assert.That(() => _Write(name, picture), Throws.ArgumentException.With.Message.Contains("23"));
          continue;
        }

        var back = _Draw(name, _Write(name, picture));
        Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, format)));
        Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      }

    var all = _Picture(256, 256, PixelFormat.Gray16, 2, static i => (byte)(i % 2 == 0 ? i >> 9 : i >> 1));
    Assert.That(_Draw(name, _Write(name, all)).PixelData, Is.EqualTo(all.PixelData));
  }

  [Test]
  public void TransparentPixels_AreZero([Values(".los", ".b")] string name) {
    var back = _Draw(name, _Write(name, _Picture(24, 2, PixelFormat.GrayAlpha16, 2, static i => (byte)(i < 4 ? i % 2 == 0 ? 77 : 0 : 255))));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Gray8));
    Assert.That(back.PixelData.Take(3), Is.EqualTo(new byte[] { 0, 0, 255 }));
  }

  [Test]
  public void ThePlaceOfAGrid_SurvivesBeingAPicture() {
    foreach (var name in new[] { "pvhpgn.los", "haw93-excerpt.geo", "vertcone-excerpt.94" }) {
      var grid = NadconGridFile.FromBytes(_Fixture(name));
      var again = NadconGridFile.FromRawImage(NadconGridFile.ToRawImage(grid));
      Assert.That((again.Title, again.Program, again.South, again.West, again.LatitudeStep, again.LongitudeStep), Is.EqualTo((grid.Title, grid.Program, grid.South, grid.West, grid.LatitudeStep, grid.LongitudeStep)));
    }

    var b = NoaaBGridFile.FromBytes(_Fixture("guvd63.guvd04.guam.trn.b"));
    var other = NoaaBGridFile.FromRawImage(NoaaBGridFile.ToRawImage(b));
    Assert.That((other.South, other.West, other.LatitudeStep, other.LongitudeStep, other.IsBigEndian), Is.EqualTo((b.South, b.West, b.LatitudeStep, b.LongitudeStep, b.IsBigEndian)));
  }

  [Test]
  public void TheKindOfValues_ComesBackWhereItHoldsTheSamples() {
    NoaaBGridKind Kind(NoaaBGridKind kind, params double[] values)
      => NoaaBGridFile.FromRawImage(NoaaBGridFile.ToRawImage(new() { Width = values.Length, Height = 1, Kind = kind, Values = values })).Kind;

    Assert.That(Kind(NoaaBGridKind.Int16, 3, 4), Is.EqualTo(NoaaBGridKind.Int16));
    Assert.That(Kind(NoaaBGridKind.Int32, 3, 4), Is.EqualTo(NoaaBGridKind.Int32));
    Assert.That(Kind(NoaaBGridKind.Heights, 3, 4), Is.EqualTo(NoaaBGridKind.Heights));
    // These become samples of 16 bits, which are fractions.
    Assert.That(Kind(NoaaBGridKind.Int16, -300, 5, 300), Is.EqualTo(NoaaBGridKind.Single));
  }

  [TestCase("pvhpgn.los")]
  [TestCase("guvd63.guvd04.guam.trn.b")]
  public void APlaceThatDoesNotFitThePicture_IsReplaced(string name) {
    var image = _Draw(name, _Fixture(name));
    var tall = new RawImage { Width = image.Width, Height = 5000, Format = PixelFormat.Gray8, PixelData = new byte[image.Width * 5000], Metadata = image.Metadata };
    Assert.That(_Draw(name, _Write(name, tall)).Height, Is.EqualTo(5000));
  }

  [TestCase(23, 1)]
  [TestCase(20000, 1)]
  [TestCase(23, 20001)]
  public void PicturesOfAnyShape_LieOnTheGlobe(int width, int height) {
    var picture = _Picture(width, height, PixelFormat.Gray8, 1, static i => (byte)i);
    Assert.That(NoaaBGridFile.MatchesSignature(_Write(".b", picture)), Is.True);
    foreach (var name in new[] { ".los", ".b" })
      Assert.That(_Draw(name, _Write(name, picture)).PixelData, Is.EqualTo(picture.PixelData), name);
  }

  // ------------------------------------------------------------------------------------------
  // Broken files and headers
  // ------------------------------------------------------------------------------------------

  [TestCase("pvhpgn.los")]
  [TestCase("written-narrowest.las")]
  [TestCase("written-Int16-little.b")]
  [TestCase("nadcon5.nad83_2007.nad83_2011.prvi.lat.trn.20160901.b")]
  public void FilesCutAnywhereOrTooLong_AreRefused(string name) {
    var data = _Fixture(name);
    for (var length = 0; length < data.Length; ++length)
      Assert.That(() => _Again(name, data[..length]), Throws.TypeOf<InvalidDataException>(), $"{length} bytes");
    Assert.That(() => _Again(name, [.. data, 0]), Throws.TypeOf<InvalidDataException>());
  }

  [TestCase("pvhpgn.los", 56, 0x58)]
  [TestCase("pvhpgn.los", 67, 0x7F)]
  [TestCase("pvhpgn.los", 64, 22)]
  [TestCase("pvhpgn.los", 64, 0)]
  [TestCase("pvhpgn.los", 71, 0xFF)]
  [TestCase("pvhpgn.los", 72, 2)]
  [TestCase("pvhpgn.los", 78, 0xFF, 0xFF)]
  [TestCase("pvhpgn.los", 83, 0xBE)]
  [TestCase("pvhpgn.los", 90, 0, 0)]
  [TestCase("written-Single-big.b", 4, 0x7F, 0xFF)]
  [TestCase("written-Single-big.b", 20, 0xBF)]
  [TestCase("written-Single-big.b", 36, 0xFF)]
  [TestCase("written-Single-big.b", 36, 0x7F)]
  [TestCase("written-Single-big.b", 43, 0)]
  [TestCase("written-Single-big.b", 47, 3)]
  [TestCase("written-Single-big.b", 47, 2)]
  public void WrongBytesInAHeader_AreRefused(string name, int at, params int[] values) {
    var data = _Fixture(name);
    for (var i = 0; i < values.Length; ++i)
      data[at + i] = (byte)values[i];

    Assert.That(() => _Again(name, data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
  }

  [Test]
  public void GridsTheFilesCannotHold_AreRefused() {
    var cells = new float[23];
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 2, Values = cells }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 22, Height = 1, Values = cells[..22] }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 1, Values = cells, Title = new('x', 57) }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 1, Values = cells, Title = "日本" }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 1, Values = cells, Program = "OTHER" }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 1, Values = cells, LatitudeStep = 0 }), Throws.ArgumentException);
    Assert.That(() => NadconGridFile.ToBytes(new() { Width = 23, Height = 1, Values = cells, Padding = [1] }), Throws.ArgumentException);

    foreach (var (kind, value) in new[] { (NoaaBGridKind.Int16, 40000d), (NoaaBGridKind.Int16, 0.5), (NoaaBGridKind.Int32, 3e9), (NoaaBGridKind.Int32, double.NaN), (NoaaBGridKind.Heights, 9000), (NoaaBGridKind.Heights, 0.05), (NoaaBGridKind.Single, 1e300), ((NoaaBGridKind)7, 1) })
      Assert.That(() => NoaaBGridFile.ToBytes(new() { Width = 1, Height = 1, Kind = kind, Values = [value] }), Throws.ArgumentException, $"{kind} {value}");
    Assert.That(() => NoaaBGridFile.ToBytes(new() { Width = 2, Height = 1, Values = [1] }), Throws.ArgumentException);
    Assert.That(() => NoaaBGridFile.ToBytes(new() { Width = 1, Height = 1, Values = [1], South = 91 }), Throws.ArgumentException);
  }

  [TestCaseSource(nameof(Names))]
  public void TheHeaderReader_AgreesWithThePicture(string name) {
    var data = _Fixture(name);
    var image = _Draw(name, data);
    var info = _Info(name, data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, 1)));
    Assert.That(info.BitsPerPixel, Is.EqualTo(image.PixelData.Length * 8 / (image.Width * image.Height)));
    Assert.That(info.ColorMode, Is.EqualTo(image.HasAlpha ? "GrayscaleAlpha" : "Grayscale"));
  }

  [Test]
  public void TheHeaderReader_NeedsOnlyTheStartOfAFile() {
    foreach (var (name, header, first) in new[] { ("pvhpgn.los", 96, 110), ("guvd63.guvd04.guam.trn.b", 52, 64) }) {
      var data = _Fixture(name);
      var image = _Draw(name, data);
      Assert.That((_Info(name, data.AsSpan(0, header))!.Value.Width, _Info(name, data.AsSpan(0, first))!.Value.Height), Is.EqualTo((image.Width, image.Height)), name);
      Assert.That(_Info(name, data.AsSpan(0, data.Length / 2))!.Value.BitsPerPixel, Is.EqualTo(16), name);
      Assert.That(_Info(name, data.AsSpan(0, header - 1)), Is.Null, name);
    }
  }

  [Test]
  public void OnlyTheirOwnFiles_AreRecognised() {
    foreach (var name in Names()) {
      var data = _Fixture(name);
      Assert.That(NoaaBGridFile.MatchesSignature(data), Is.EqualTo(_IsB(name)), name);
      Assert.That(NadconGridFile.MatchesSignature(data), _IsB(name) ? Is.Not.True : Is.True, name);
    }

    Assert.That(NadconGridFile.MatchesSignature(new byte[63]), Is.Null);
    Assert.That(NoaaBGridFile.MatchesSignature(new byte[51]), Is.Null);
    Assert.That(NoaaBGridFile.MatchesSignature(new byte[64]), Is.False);

    // Lengths nobody writes around the header leave the decision to the extension.
    var odd = _Fixture("written-Single-big.b");
    odd[0] = 1;
    Assert.That(NoaaBGridFile.MatchesSignature(odd), Is.Null);
    Assert.That(NoaaBGridFile.FromBytes(odd).Width, Is.EqualTo(3));
  }
}
