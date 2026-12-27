using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Spider.Tests;

[TestFixture]
public sealed class SpiderTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "SpiderFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static SpiderFile _Read(string name) => SpiderReader.FromFile(new(_Fixture(name)));

  private static SpiderFile _Again(SpiderFile file) => SpiderReader.FromBytes(SpiderWriter.ToBytes(file));

  /// <summary>Every number of every image, little-endian.</summary>
  private static byte[] _Numbers(SpiderFile file) => file.Images.SelectMany(i => {
    var copy = i.Voxels.ToArray();
    if (file.IsBigEndian)
      for (var at = 0; at < copy.Length; at += 4)
        Array.Reverse(copy, at, 4);
    return copy;
  }).ToArray();

  private static string _Digest(SpiderFile file) => Convert.ToHexString(SHA256.HashData(_Numbers(file))).ToLowerInvariant();

  private static byte[] _Floats(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray(),
  };

  // ------------------------------------------------------------------------------------------
  // Against Pillow and Bio-Formats
  // ------------------------------------------------------------------------------------------

  /// <summary>One line of expected.tsv.</summary>
  public sealed record Expected(string Name, int Width, int Height, int Depth, int Images, int Form, bool IsBigEndian, string Digest, string Readers) {

    public override string ToString() => this.Name;
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], int.Parse(e[1]), int.Parse(e[2]), int.Parse(e[3]), int.Parse(e[4]), int.Parse(e[5]), e[6] == "big", e[7], e[8]);
  });

  /// <summary>Files this package writes; the readers named in expected.tsv have read each.</summary>
  private static readonly Dictionary<string, Func<SpiderFile>> _written = new() {
    ["written-gray8.spi"] = static () => SpiderFile.FromRawImage(_Picture(13, 9, PixelFormat.Gray8, 1, static i => (byte)(i * 7))),
    ["written-gray16.spi"] = static () => SpiderFile.FromRawImage(_Picture(5, 6, PixelFormat.Gray16, 2, static i => (byte)(i * 37))),
    ["written-floats.spi"] = static () => SpiderFile.FromRawImage(_Picture(6, 5, PixelFormat.GrayF32, 4, static i => (byte)(i % 4 == 3 ? 0x40 + i % 3 : i * 13))),
    ["written-stack-be.spi"] = static () => new() {
      Width = 4, Height = 3, Layout = SpiderLayout.Stack, IsBigEndian = true,
      Images = Enumerable.Range(0, 3).Select(static k => new SpiderImage(null, _BigEndian(Enumerable.Range(0, 12).Select(i => k * 100.5f - i * 0.25f)))).ToArray(),
    },
    ["written-volume.spi"] = static () => new() {
      Width = 5, Height = 4, Depth = 3, Form = SpiderForm.Volume,
      Images = [new(null, _Floats(Enumerable.Range(0, 60).Select(static i => (float)Math.Sin(i) * 1000).ToArray()))],
    },
  };

  private static byte[] _BigEndian(IEnumerable<float> values) => values.SelectMany(static v => {
    var b = new byte[4];
    BinaryPrimitives.WriteSingleBigEndian(b, v);
    return b;
  }).ToArray();

  private static IEnumerable<TestCaseData> Files() => _Expected().Where(static e => !_written.ContainsKey(e.Name)).Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name})"));

  private static IEnumerable<TestCaseData> WrittenFiles() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  private static void _Compare(SpiderFile file, Expected expected) {
    Assert.That((file.Width, file.Height, file.Depth, file.Images.Count, (int)file.Form, file.IsBigEndian),
      Is.EqualTo((expected.Width, expected.Height, expected.Depth, expected.Images, expected.Form, expected.IsBigEndian)));
    Assert.That(_Digest(file), Is.EqualTo(expected.Digest));
    if (!expected.Name.Contains("volumes"))
      Assert.That(expected.Readers, Is.Not.EqualTo("none"), "every file but the stack of volumes was read by Pillow or Bio-Formats");
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryNumber_AgreesWithWhatWasPutInAndWhatTheReadersRead(Expected expected) {
    var file = _Read(expected.Name);
    _Compare(file, expected);
    var data = _Bytes(expected.Name);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Spider));
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(expected.Name))), Is.EqualTo(ImageFormat.Spider));

    // Written again, the numbers and every header word but IREC are the same.
    var again = SpiderWriter.ToBytes(file);
    _Compare(SpiderReader.FromBytes(again), expected);
    Assert.That(again.Length, Is.EqualTo(data.Length));
    var headerBytes = file.Header!.Bytes.Length;
    var irec = new HashSet<int> { 8 };
    for (var k = 0; k < file.Images.Count && file.Layout != SpiderLayout.Simple; ++k)
      irec.Add(headerBytes + file.IndexRecords.Length + k * (headerBytes + file.Images[0].Voxels.Length) + 8);
    for (var at = 0; at < data.Length; at += 4)
      if (!irec.Contains(at))
        Assert.That(again.AsSpan(at, 4).SequenceEqual(data.AsSpan(at, 4)), Is.True, $"byte {at}");
  }

  [TestCaseSource(nameof(WrittenFiles))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatTheReadersRead(string name) {
    var bytes = SpiderWriter.ToBytes(_written[name]());
    if (Environment.GetEnvironmentVariable("UPDATE_SPIDER_FILES") is { Length: > 0 } folder) {
      File.WriteAllBytes(Path.Combine(folder, name), bytes);
      Assert.Ignore("Written for capture_oracle.py.");
    }

    _Compare(SpiderReader.FromBytes(bytes), _Expected().Single(e => e.Name == name));
  }

  // ------------------------------------------------------------------------------------------
  // The model
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void TheHeaderWords_AreRead() {
    var volume = _Read("volume-be.spi");
    var header = volume.Header!;
    Assert.That((header.Title, header.Date, header.Time), Is.EqualTo(("made-up volume", "27-DEC-2026", "12:34:56")));
    Assert.That((header.HasAngles, header.Phi, header.Theta, header.Gamma), Is.EqualTo((true, 10.5f, -20.25f, 30f)));
    Assert.That((header.PixelSize, header.Voltage), Is.EqualTo((1.5f, 300f)));
    Assert.That(volume.Layout, Is.EqualTo(SpiderLayout.Simple));

    var stack = _Read("stack-of-5.spi");
    Assert.That(stack.Layout, Is.EqualTo(SpiderLayout.Stack));
    Assert.That(stack.Images.Select(static i => i.Header!.ImageNumber), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
    Assert.That(stack.Images.Select(static i => i.Header!.Phi), Is.EqualTo(new[] { 0f, 5, 10, 15, 20 }));

    // The words survive being written in the other byte order.
    var turned = _Again(new() {
      Width = volume.Width, Height = volume.Height, Depth = volume.Depth, Form = volume.Form, Header = header,
      Images = [new(null, _Numbers(volume))],
    });
    Assert.That(turned.IsBigEndian, Is.False);
    Assert.That((turned.Header!.Title, turned.Header.Phi, turned.Header.PixelSize), Is.EqualTo(("made-up volume", 10.5f, 1.5f)));
    Assert.That(_Numbers(turned), Is.EqualTo(_Numbers(volume)));
  }

  [Test]
  [Category("Unit")]
  public void EverySliceOfEveryImage_IsAPage() {
    Assert.That(SpiderFile.ImageCount(_Read("stack-of-5.spi")), Is.EqualTo(5));
    Assert.That(SpiderFile.ImageCount(_Read("volume-be.spi")), Is.EqualTo(3));

    var volumes = _Read("stack-of-volumes-be.spi");
    Assert.That(SpiderFile.ImageCount(volumes), Is.EqualTo(4));
    var pages = Enumerable.Range(0, 4).Select(i => SpiderFile.ToRawImage(volumes, i)).ToArray();
    Assert.That(pages.Select(static p => (p.Width, p.Height, p.Format)), Is.All.EqualTo((4, 3, PixelFormat.Gray16)));
    Assert.That(pages.Select(static p => p.PixelData).Distinct(new _Bytewise()).Count(), Is.EqualTo(4));
    Assert.That(() => SpiderFile.ToRawImage(volumes, 4), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  private sealed class _Bytewise : IEqualityComparer<byte[]> {
    public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);
    public int GetHashCode(byte[] obj) => obj.Length;
  }

  [Test]
  [Category("Unit")]
  public void AFourierSlice_IsShownByItsMagnitudes() {
    var odd = _Read("fourier-2d-odd.spi");
    Assert.That((odd.Form, odd.IsFourier, odd.PictureWidth), Is.EqualTo((SpiderForm.Fourier2DOdd, true, 4)));
    var picture = SpiderFile.ToRawImage(odd);
    Assert.That((picture.Width, picture.Height), Is.EqualTo((4, 5)));

    // The brightest pixel is the largest magnitude.
    var numbers = _Numbers(odd);
    var magnitudes = Enumerable.Range(0, 20).Select(i => Math.Sqrt(Math.Pow(BitConverter.ToSingle(numbers, i * 8), 2) + Math.Pow(BitConverter.ToSingle(numbers, i * 8 + 4), 2))).ToArray();
    var words = picture.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]).ToArray();
    Assert.That(Array.IndexOf(words, words.Max()), Is.EqualTo(Array.IndexOf(magnitudes, magnitudes.Max())));
    Assert.That(SpiderFile.ImageCount(_Read("fourier-3d-even.spi")), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void WholeNumbers_AreShownAsTheyAre_OthersSpread() {
    var hopper = SpiderFile.ToRawImage(_Read("hopper.spider"));
    Assert.That(hopper.Format, Is.EqualTo(PixelFormat.Gray16), "Pillow's hopper holds fractions from 0.587 to 255");
    var wide = SpiderFile.ToRawImage(_Read("wide.spi"));
    Assert.That(wide.Format, Is.EqualTo(PixelFormat.Gray8));
    Assert.That(wide.PixelData[..3], Is.EqualTo(new byte[] { 0, 1, 2 }));

    var spread = SpiderFile.ToRawImage(_Read("pillow-written.spi"));
    Assert.That(spread.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(spread.PixelData[..2], Is.EqualTo(new byte[] { 0, 0 }));
    Assert.That(spread.PixelData[^2..], Is.EqualTo(new byte[] { 255, 255 }));
    Assert.That(spread.Metadata!.TextEntries!.Select(static e => e.Keyword), Is.EquivalentTo(new[] { "SPIDER.DataType", "SPIDER.Lowest", "SPIDER.Highest" }));
  }

  [TestCase(PixelFormat.Gray8, 1, 1)]
  [TestCase(PixelFormat.Gray8, 1, 17)]
  [TestCase(PixelFormat.Gray16, 2, 1)]
  [TestCase(PixelFormat.Gray16, 2, 17)]
  [Category("Unit")]
  public void Pictures_ComeBackAsTheyWere(PixelFormat format, int bytes, int size) {
    var picture = _Picture(size, size + 2, format, bytes, static i => (byte)(i * 7 + 1));
    var back = SpiderFile.ToRawImage(SpiderReader.FromBytes(SpiderWriter.ToBytes(SpiderFile.FromRawImage(picture))));
    Assert.That((back.Width, back.Height), Is.EqualTo((picture.Width, picture.Height)));
    Assert.That(back.EnsureFormat(format).PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Fractions_SurviveBeingAPng() {
    var file = _Read("pillow-written.spi");
    var png = FormatRegistry.Write(SpiderFile.ToRawImage(file), ImageFormat.Png)!;
    var back = SpiderFile.FromRawImage(FormatRegistry.Read(png)!);
    var expected = _Numbers(file).Chunk(4).Select(static b => BitConverter.ToSingle(b)).ToArray();
    var actual = _Numbers(back).Chunk(4).Select(static b => BitConverter.ToSingle(b)).ToArray();
    Assert.That(actual, Is.EqualTo(expected).Within(12.75 / 65535 + 1e-5));

    // Colours become grey; floating-point samples are the numbers.
    var colour = SpiderFile.FromRawImage(_Picture(3, 2, PixelFormat.Rgb24, 3, static i => (byte)(i * 10)));
    Assert.That(colour.Images[0].Voxels.Length, Is.EqualTo(3 * 2 * 4));
    var floats = SpiderFile.FromRawImage(new() { Width = 2, Height = 1, Format = PixelFormat.GrayF32, PixelData = _Floats(-1.5f, 1e6f) });
    Assert.That(floats.Images[0].Voxels, Is.EqualTo(_Floats(-1.5f, 1e6f)));
  }

  [Test]
  [Category("Unit")]
  public void AnIndexedStack_KeepsItsIndex() {
    var stack = _Read("stack-of-5.spi");
    var indexed = new SpiderFile {
      Width = stack.Width, Height = stack.Height, Layout = SpiderLayout.IndexedStack, IndexRecords = _Floats(Enumerable.Range(1, 12).Select(static i => (float)i).ToArray()),
      Images = stack.Images,
    };
    var bytes = SpiderWriter.ToBytes(indexed);
    var again = SpiderReader.FromBytes(bytes);
    Assert.That(again.Layout, Is.EqualTo(SpiderLayout.IndexedStack));
    Assert.That(again.Header![SpiderHeader.ISTACK], Is.EqualTo(-12));
    Assert.That(again.IndexRecords, Is.EqualTo(indexed.IndexRecords));
    Assert.That(_Numbers(again), Is.EqualTo(_Numbers(stack)));
  }

  // ------------------------------------------------------------------------------------------
  // Refusals, header and detection
  // ------------------------------------------------------------------------------------------

  private static byte[] _Changed(string name, Action<byte[]> change) {
    var data = _Bytes(name);
    change(data);
    return data;
  }

  private static void _Word(byte[] data, int word, float value) => BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan((word - 1) * 4), value);

  private static IEnumerable<TestCaseData> Broken() {
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("pillow-written.spi")[..1000])).SetName("{m}(cut in the header)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("pillow-written.spi")[..^1])).SetName("{m}(cut in the numbers)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Bytes("stack-of-5.spi")[..^24])).SetName("{m}(stack cut short)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("stack-of-5.spi", static d => _Word(d, SpiderHeader.MAXIM, 1e9f)))).SetName("{m}(a billion images)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("pillow-written.spi", static d => _Word(d, SpiderHeader.NY, 1e9f)))).SetName("{m}(a billion rows)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("stack-of-5.spi", static d => _Word(d, (int)BitConverter.ToSingle(d, (SpiderHeader.LABBYT - 1) * 4) / 4 + SpiderHeader.NX, 7)))).SetName("{m}(image header of another width)");
    yield return new TestCaseData(new Func<byte[]>(static () => _Changed("pillow-written.spi", static d => _Word(d, SpiderHeader.IFORM, 2)))).SetName("{m}(no such form)");
    yield return new TestCaseData(new Func<byte[]>(static () => new byte[2000])).SetName("{m}(zeros)");
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(Func<byte[]> data)
    => Assert.That(() => SpiderReader.FromBytes(data()), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);

  [Test]
  [Category("Unit")]
  public void WhatCannotBeWritten_IsRefused() {
    static void Refuses(SpiderFile file) => Assert.That(() => SpiderWriter.ToBytes(file), Throws.TypeOf<InvalidDataException>());

    Refuses(new() { Width = 2, Height = 2, Images = [new(null, [1, 2, 3, 4])] });
    Refuses(new() { Width = 0, Height = 2, Images = [new(null, [])] });
    Refuses(new() { Width = 1, Height = 1 });
    Refuses(new() { Width = 1, Height = 1, Form = (SpiderForm)2, Images = [new(null, _Floats(1))] });
    Refuses(new() { Width = 3, Height = 1, Form = SpiderForm.Fourier2DOdd, Images = [new(null, _Floats(1, 2, 3))] });
    Refuses(new() { Width = 1, Height = 1, Images = [new(null, _Floats(1)), new(null, _Floats(2))] });
  }

  [TestCase("pillow-written.spi", 13, 7, 1)]
  [TestCase("stack-of-volumes-be.spi", 4, 3, 4)]
  [TestCase("fourier-3d-even.spi", 4, 4, 2)]
  [Category("Unit")]
  public void TheHeaderReader_AgreesWithTheDecode(string name, int width, int height, int frames) {
    var data = _Bytes(name);
    var file = SpiderReader.FromBytes(data);
    var image = SpiderFile.ToRawImage(file);
    Assert.That((image.Width, image.Height, SpiderFile.ImageCount(file)), Is.EqualTo((width, height, frames)));
    Assert.That(SpiderFile.ReadImageInfo(data.AsSpan(0, 1024)), Is.EqualTo(new ImageInfo(width, height, 16, "Grayscale", "None", frames)));
    Assert.That(SpiderFile.ReadImageInfo(data.AsSpan(0, 20)), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherFilesUnderTheseNames_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("spider");
    try {
      var picture = _Picture(8, 8, PixelFormat.Rgb24, 3, static i => (byte)(i * 5));
      foreach (var extension in FormatRegistry.AllExtensions(ImageFormat.Spider))
        foreach (var format in new[] { ImageFormat.Jpeg, ImageFormat.Png, ImageFormat.Bmp }) {
          var file = new FileInfo(Path.Combine(folder.FullName, format + extension));
          File.WriteAllBytes(file.FullName, FormatRegistry.Write(picture, format)!);
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), file.Name);
          Assert.That(() => SpiderReader.FromFile(file), Throws.TypeOf<InvalidDataException>());
        }
    } finally {
      folder.Delete(true);
    }
  }
}
