using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.PwgRaster;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.CupsRaster.Tests;

[TestFixture]
public sealed class CupsRasterTests {

  private const string _EVERY_KIND = "every-kind.cups";

  private static string _Path(string name) => Path.Combine(AppContext.BaseDirectory, "CupsRasterFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Path(name));

  private static byte[] _Gunzip(byte[] data) {
    using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
    using var result = new MemoryStream();
    gzip.CopyTo(result);
    return result.ToArray();
  }

  /// <summary>One row of what the C libraries make of a page; the hashes are FNV-1a over 64 bits.</summary>
  public sealed record Expected(
    string File, int Page, int Space, int Bits, int Order, int Width, int Height, int Colors, int PixelBits, int LineBytes, int DpiX, int DpiY,
    string Raw, string Rgb);

  private static List<Expected> _Table(string name) => [.. File.ReadLines(_Path(name)).Select(static line => {
    var f = line.Split('\t');
    var n = f[1..12].Select(int.Parse).ToArray();
    return new Expected(f[0], n[0], n[1], n[2], n[3], n[4], n[5], n[6], n[7], n[8], n[9], n[10], f[12], f[13]);
  })];

  private static string _Fnv(ReadOnlySpan<byte> data) {
    var hash = 14695981039346656037UL;
    foreach (var value in data)
      hash = unchecked((hash ^ value) * 1099511628211UL);

    return hash.ToString("x16");
  }

  private static IEnumerable<string> _Files() => _Table("expected.tsv").Select(static e => e.File).Distinct();

  private static byte[] _Swap16(byte[] samples) {
    for (var i = 0; i + 1 < samples.Length; i += 2)
      (samples[i], samples[i + 1]) = (samples[i + 1], samples[i]);

    return samples;
  }

  /// <summary>The picture as rasterview shows it: 8 bits, cut off, and what is transparent on its light grey.</summary>
  private static byte[] _OnScreen(RawImage picture) {
    var rgba = picture.Format switch {
      PixelFormat.Rgb48 or PixelFormat.Gray16 or PixelFormat.Rgba64 => _HighBytes(picture),
      _ => picture.ToRgba32(),
    };
    var result = new byte[picture.Width * picture.Height * 3];
    for (var i = 0; i < picture.Width * picture.Height; ++i) {
      int alpha = rgba[i * 4 + 3];
      var grey = (picture.Width - i % picture.Width & 128) != (picture.Height - i / picture.Width & 128) ? 128 : 192;
      for (var c = 0; c < 3; ++c)
        result[i * 3 + c] = (byte)(alpha == 255 ? rgba[i * 4 + c] : (alpha * rgba[i * 4 + c] + (255 - alpha) * grey) / 255);
    }

    return result;
  }

  private static byte[] _HighBytes(RawImage picture) {
    var count = picture.Width * picture.Height;
    var channels = picture.PixelData.Length / 2 / count;
    var result = new byte[count * 4];
    for (var i = 0; i < count; ++i)
      for (var c = 0; c < 4; ++c)
        result[i * 4 + c] = c == 3 && channels != 4 ? (byte)255 : picture.PixelData[(i * channels + (channels == 1 ? 0 : c)) * 2];

    return result;
  }

  private static void _AssertPage(CupsRasterPage page, Expected expected) {
    var h = page.Header;
    Assert.That(
      ((int)h.ColorSpace, h.BitsPerColor, (int)h.ColorOrder, h.Width, h.Height, h.Colors, h.BitsPerPixel, h.BytesPerLine, h.HorizontalResolution, h.VerticalResolution),
      Is.EqualTo((expected.Space, expected.Bits, expected.Order, expected.Width, expected.Height, expected.Colors, expected.PixelBits, expected.LineBytes, expected.DpiX, expected.DpiY)));

    // libcups hands samples out as a little-endian machine has them.
    var pixels = page.ReadPixels();
    Assert.That(_Fnv(expected.Bits == 16 ? _Swap16(pixels) : pixels), Is.EqualTo(expected.Raw), $"stored samples of page {expected.Page}");
  }

  // ------------------------------------------------------------------------------------------
  // Against libcups, rasterview and Ghostscript
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Files))]
  [Category("Unit")]
  public void EveryPage_HoldsWhatLibcupsReads(string name) {
    var expected = _Table("expected.tsv").Where(e => e.File == name).ToList();
    var file = CupsRasterReader.FromSpan(_Bytes(name));
    Assert.That(file.Pages, Has.Count.EqualTo(expected.Count));
    foreach (var row in expected)
      _AssertPage(file.Pages[row.Page], row);
  }

  [Test]
  [Category("Unit")]
  public void EveryKindOfPage_LooksAsRasterviewShowsIt() {
    var table = _Table("expected.tsv").Where(static e => e.File == _EVERY_KIND).ToList();
    var screen = _Gunzip(_Bytes("every-kind.rgb.gz"));
    var file = CupsRasterReader.FromSpan(_Bytes(_EVERY_KIND));
    var at = 0;
    var shown = 0;
    Assert.Multiple(() => {
      foreach (var row in table.Where(static e => e.Rgb != "-")) {
        var size = row.Width * row.Height * 3;
        var wanted = screen.AsSpan(at, size).ToArray();
        at += size;
        ++shown;

        // rasterview cuts samples of 16 bits before it reckons with them, here they are cut afterwards.
        var actual = _OnScreen(CupsRasterFile.ToRawImage(file, row.Page));
        Assert.That(actual, row.Bits == 16 ? Is.EqualTo(wanted).Within(2) : Is.EqualTo(wanted), $"page {row.Page}: {(CupsRasterColorSpace)row.Space}, {row.Bits} bits, {(CupsRasterColorOrder)row.Order}");
      }
    });
    Assert.That(at, Is.EqualTo(screen.Length));
    Assert.That(shown, Is.GreaterThan(200));
  }

  /// <summary>rasterview draws no planar pages, and no inks of the device but in chunks of 8 and 16 bits.</summary>
  [Test]
  [Category("Unit")]
  public void TheColourOrder_DoesNotChangeThePicture() {
    var file = CupsRasterReader.FromSpan(_Bytes(_EVERY_KIND));
    var compared = 0;
    for (var i = 0; i + 2 < file.Pages.Count; ++i) {
      if (file.Pages[i].Header.ColorOrder != CupsRasterColorOrder.Chunked || file.Pages[i + 1].Header.ColorOrder != CupsRasterColorOrder.Banded)
        continue;

      var chunked = CupsRasterFile.ToRawImage(file, i);
      foreach (var other in new[] { i + 1, i + 2 }) {
        var picture = CupsRasterFile.ToRawImage(file, other);
        Assert.That(picture.Format, Is.EqualTo(chunked.Format));
        Assert.That(picture.PixelData, Is.EqualTo(chunked.PixelData), $"page {other}: {file.Pages[other].Header.ColorSpace}, {file.Pages[other].Header.BitsPerColor} bits, {file.Pages[other].Header.ColorOrder}");
      }

      ++compared;
    }

    Assert.That(compared, Is.GreaterThan(100));
  }

  [TestCaseSource(nameof(_Files))]
  [Category("Unit")]
  public void PagesOfGhostscriptAndLibcups_LookAsRasterviewShowsThem(string name) {
    var file = CupsRasterReader.FromSpan(_Bytes(name));

    // Reckoning with 16 bits is compared with a tolerance above.
    foreach (var row in _Table("expected.tsv").Where(e => e.File == name && e.Rgb != "-" && (e.Bits < 16 || e.Space is 0 or 1 or 3 or 18 or 19 or 20)))
      Assert.That(_Fnv(_OnScreen(CupsRasterFile.ToRawImage(file, row.Page))), Is.EqualTo(row.Rgb), $"page {row.Page}: {(CupsRasterColorSpace)row.Space}, {row.Bits} bits");
  }

  /// <summary>The PWG's own samples may not be passed on; <c>PWG_SAMPLES</c> names the folder they were unpacked to.</summary>
  [Test]
  [Category("Conformance")]
  public void ThePwgsOwnSamples_HoldAndShowWhatTheCLibrariesSay() {
    var folder = Environment.GetEnvironmentVariable("PWG_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Ignore("PWG_SAMPLES does not name the unpacked pwg-raster-samples-150dpi-20180607.zip.");

    var table = _Table("expected-pwg-samples.tsv").ToLookup(static e => e.File);
    var found = 0;
    foreach (var path in Directory.EnumerateFiles(folder!, "*.pwg", SearchOption.AllDirectories)) {
      var rows = table[Path.GetFileName(path)].ToList();
      if (rows.Count == 0)
        continue;

      ++found;
      var data = File.ReadAllBytes(path);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.PwgRaster), path);
      var file = PwgRasterFile.FromSpan(data);
      Assert.That(file.Pages, Has.Count.EqualTo(rows.Count), path);
      Assert.That(PwgRasterFile.ReadImageInfo(data)!.Value.FrameCount, Is.EqualTo(rows.Count), path);
      foreach (var row in rows) {
        _AssertPage(file.Pages[row.Page], row);
        Assert.That(_Fnv(_OnScreen(PwgRasterFile.ToRawImage(file, row.Page))), Is.EqualTo(row.Rgb), $"{path}, page {row.Page}");
      }

      Assert.That(_SameWhenUnpacked(PwgRasterFile.ToBytes(file), data), Is.True, path);
    }

    Assert.That(found, Is.GreaterThanOrEqualTo(38));
  }

  private static bool _SameWhenUnpacked(byte[] written, byte[] original)
    => original is [0x1F, 0x8B, ..] ? _Gunzip(written).AsSpan().SequenceEqual(_Gunzip(original)) : written.AsSpan().SequenceEqual(original);

  // ------------------------------------------------------------------------------------------
  // Writing
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(_Files))]
  [Category("Unit")]
  public void AFileReadAndWrittenAgain_IsTheSame(string name) {
    var data = _Bytes(name);
    var written = name.EndsWith(".pwg", StringComparison.Ordinal) ? PwgRasterFile.ToBytes(PwgRasterFile.FromSpan(data)) : CupsRasterWriter.ToBytes(CupsRasterReader.FromSpan(data));
    Assert.That(_SameWhenUnpacked(written, data), Is.True);
  }

  /// <summary>Given pages that libcups packed, when they are packed again here, then every byte is the same.</summary>
  [TestCase("libcups-packed.cups")]
  [TestCase("libcups-pwg.pwg")]
  [Category("Unit")]
  public void Packing_ChoosesTheRunsOfLibcups(string name) {
    var file = CupsRasterReader.FromSpan(_Bytes(name));
    var again = new CupsRasterFile {
      Version = CupsRasterVersion.V2,
      IsLittleEndian = file.IsLittleEndian,
      Pages = [.. file.Pages.Select(static p => new CupsRasterPage(p.Header, p.ReadPixels()))],
    };
    Assert.That(CupsRasterWriter.ToBytes(again), Is.EqualTo(_Gunzip(_Bytes(name))));
  }

  [Test]
  [Category("Unit")]
  public void EveryVersionInEitherByteOrder_HoldsTheSamePages([Values] CupsRasterVersion version, [Values] bool isLittleEndian, [Values] bool isCompressed) {
    var pages = CupsRasterReader.FromSpan(_Bytes(_EVERY_KIND)).Pages;
    var data = CupsRasterWriter.ToBytes(new() { Version = version, IsLittleEndian = isLittleEndian, IsCompressed = isCompressed, Pages = pages });
    if (!isCompressed)
      Assert.That(
        Encoding.ASCII.GetString(data, 0, 4),
        Is.EqualTo((version, isLittleEndian) switch {
          (CupsRasterVersion.V1, false) => "RaSt",
          (CupsRasterVersion.V1, true) => "tSaR",
          (CupsRasterVersion.V2, false) => "RaS2",
          (CupsRasterVersion.V2, true) => "2SaR",
          (_, false) => "RaS3",
          _ => "3SaR",
        }));

    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.CupsRaster));
    var file = CupsRasterReader.FromSpan(data);
    Assert.That((file.Version, file.IsLittleEndian, file.IsCompressed, file.Pages.Count), Is.EqualTo((version, isLittleEndian, isCompressed, pages.Count)));
    for (var i = 0; i < pages.Count; ++i) {
      Assert.That(file.Pages[i].ReadPixels(), Is.EqualTo(pages[i].ReadPixels()), $"page {i}");
      var kept = version == CupsRasterVersion.V1 ? CupsRasterHeader.SizeOfVersion1 : CupsRasterHeader.Size;
      Assert.That(file.Pages[i].Header.ToArray()[..kept], Is.EqualTo(pages[i].Header.ToArray()[..kept]), $"page {i}");
      Assert.That(file.Pages[i].Header.Colors, Is.EqualTo(pages[i].Header.Colors), $"page {i}");
    }
  }

  private static RawImage _Picture(int width, int height, PixelFormat format, int bitsPerPixel, ImageMetadata? metadata = null) {
    // Lines of bits follow each other without a gap.
    var pixels = new byte[(width * height * bitsPerPixel + 7) / 8];
    new Random(width * 31 + height).NextBytes(pixels);

    return new() {
      Width = width,
      Height = height,
      Format = format,
      PixelData = pixels,
      Palette = format == PixelFormat.Indexed1 ? [0, 0, 0, 255, 255, 255] : null,
      PaletteCount = format == PixelFormat.Indexed1 ? 2 : 0,
      Metadata = metadata,
    };
  }

  private static readonly (PixelFormat Format, int Bits, CupsRasterColorSpace Space)[] _Pictures = [
    (PixelFormat.Indexed1, 1, CupsRasterColorSpace.K),
    (PixelFormat.Gray8, 8, CupsRasterColorSpace.Sw),
    (PixelFormat.Gray16, 16, CupsRasterColorSpace.Sw),
    (PixelFormat.Rgb24, 24, CupsRasterColorSpace.Srgb),
    (PixelFormat.Rgb48, 48, CupsRasterColorSpace.Srgb),
    (PixelFormat.Rgba32, 32, CupsRasterColorSpace.Rgba),
    (PixelFormat.Rgba64, 64, CupsRasterColorSpace.Rgba),
  ];

  [Test]
  [Category("Unit")]
  public void APicture_ComesBackAsItWas([Values(1, 7, 8, 129, 300)] int width, [Values(1, 5)] int height, [Values(0, 1, 2, 3, 4, 5, 6)] int kind) {
    var (format, bits, space) = _Pictures[kind];
    var picture = _Picture(width, height, format, bits, new() { DpiX = 300, DpiY = 600 });
    var data = CupsRasterWriter.ToBytes(CupsRasterFile.FromRawImage(picture));
    var file = CupsRasterReader.FromSpan(data);
    Assert.That(file.Pages.Single().Header.ColorSpace, Is.EqualTo(space));

    var back = CupsRasterFile.ToRawImage(file);
    Assert.That((back.Width, back.Height, back.Metadata!.DpiX, back.Metadata.DpiY), Is.EqualTo((width, height, 300, 600)));
    if (format == PixelFormat.Indexed1)
      Assert.That(back.ToRgb24(), Is.EqualTo(picture.ToRgb24()));
    else
      Assert.That((back.Format, back.PixelData), Is.EqualTo((format, picture.PixelData)));

    var info = CupsRasterFile.ReadImageInfo(data);
    Assert.That(info, Is.EqualTo(new ImageInfo(width, height, bits, space.ToString(), "PackBits")));

    // PWG raster has no opacity, but everything else.
    if (space == CupsRasterColorSpace.Rgba)
      return;

    var pwg = PwgRasterFile.ToBytes(PwgRasterFile.FromRawImage(picture));
    Assert.That(FormatRegistry.DetectFromBytes(pwg), Is.EqualTo(ImageFormat.PwgRaster));
    Assert.That(PwgRasterFile.ReadImageInfo(pwg), Is.EqualTo(info));
    Assert.That(PwgRasterFile.ToRawImage(PwgRasterFile.FromSpan(pwg)).ToRgb24(), Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void WhatIsTransparent_IsWhitePaperInPwgRaster() {
    byte[] pixels = [10, 20, 30, 255, 10, 20, 30, 0, 0, 0, 0, 51];
    var page = PwgRasterFile.FromRawImage(new() { Width = 3, Height = 1, Format = PixelFormat.Rgba32, PixelData = pixels }).Pages.Single();
    Assert.That(page.ReadPixels(), Is.EqualTo(new byte[] { 10, 20, 30, 255, 255, 255, 204, 204, 204 }));

    byte[] deep = [1, 2, 3, 4, 5, 6, 255, 255, 1, 2, 3, 4, 5, 6, 0, 0];
    page = PwgRasterFile.FromRawImage(new() { Width = 2, Height = 1, Format = PixelFormat.Rgba64, PixelData = deep }).Pages.Single();
    Assert.That(page.ReadPixels(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 255, 255, 255, 255, 255, 255 }));
  }

  /// <summary>Given a page in a colour space pictures have no word for, when its picture is written, then it is in that space again.</summary>
  [TestCase(CupsRasterColorSpace.AdobeRgb, 8)]
  [TestCase(CupsRasterColorSpace.AdobeRgb, 16)]
  [TestCase(CupsRasterColorSpace.Rgb, 8)]
  [TestCase(CupsRasterColorSpace.K, 1)]
  [TestCase(CupsRasterColorSpace.K, 8)]
  [TestCase(CupsRasterColorSpace.K, 16)]
  [TestCase(CupsRasterColorSpace.W, 1)]
  [TestCase(CupsRasterColorSpace.W, 8)]
  [Category("Unit")]
  public void TheColourSpaceAndTheTexts_GoThroughAPicture(CupsRasterColorSpace space, int bits) {
    var source = CupsRasterReader.FromSpan(_Bytes(_EVERY_KIND)).Pages.First(p => p.Header.ColorSpace == space && p.Header.BitsPerColor == bits);
    var page = new CupsRasterPage(new(source.Header) { MediaType = "photographic", PageSizeName = "na_letter_8.5x11in", RenderingIntent = "Saturation" }, source.ReadPixels());
    var picture = CupsRasterFile.ToRawImage(new() { Pages = [page] });
    var again = CupsRasterFile.FromRawImage(picture).Pages.Single();
    var h = again.Header;
    Assert.That((h.ColorSpace, h.BitsPerColor, h.HorizontalResolution, h.VerticalResolution), Is.EqualTo((space, bits, 300, 600)));
    Assert.That((h.MediaType, h.PageSizeName, h.RenderingIntent), Is.EqualTo(("photographic", "na_letter_8.5x11in", "Saturation")));
    Assert.That(CupsRasterFile.ToRawImage(new() { Pages = [again] }).PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AHeaderOfPwgRaster_KeepsToTheStandard() {
    var picture = _Picture(600, 300, PixelFormat.Rgb24, 24, new() { DpiX = 150, DpiY = 150 });
    var data = PwgRasterFile.ToBytes(PwgRasterFile.FromRawImages([picture, picture, picture]));
    Assert.That(Encoding.ASCII.GetString(data, 0, 13), Is.EqualTo("RaS2PwgRaster"));

    var file = PwgRasterFile.FromSpan(data);
    Assert.That(PwgRasterFile.ImageCount(file), Is.EqualTo(3));
    Assert.That(PwgRasterFile.ReadImageInfo(data)!.Value.FrameCount, Is.EqualTo(3));
    var header = file.Pages[2].Header;
    Assert.That(header.PageSize, Is.EqualTo((288, 144)));
    Assert.That((header.TotalPageCount, header.CrossFeedTransform, header.FeedTransform, header.ImageBox), Is.EqualTo((3, 1, 1, (0, 0, 600, 300))));

    // Table 1 of PWG 5102.4: these have to be zero.
    var bytes = header.ToArray();
    foreach (var (from, to) in new[] { (256, 268), (284, 300), (312, 324), (332, 340), (348, 352), (360, 368), (380, 384), (404, 420), (424, 452), (488, 508), (1604, 1668) })
      Assert.That(bytes[from..to], Is.All.Zero, $"{from} to {to}");
  }

  [Test]
  [Category("Unit")]
  public void WhatPwgRasterDoesNotKnow_IsNotWrittenAsIt() {
    var pages = CupsRasterReader.FromSpan(_Bytes(_EVERY_KIND)).Pages;
    void Refused(Func<CupsRasterHeader, bool> which, bool isNamed = true) {
      var page = pages.First(p => which(p.Header));
      var header = isNamed ? new CupsRasterHeader(page.Header) { MediaClass = CupsRasterHeader.PwgMediaClass } : page.Header;
      Assert.Throws<ArgumentException>(() => PwgRasterFile.ToBytes(new() { Pages = [new(header, page.ReadPixels())] }));
    }

    Refused(static h => h.ColorSpace == CupsRasterColorSpace.Srgb && h.BitsPerColor == 8, false);
    Refused(static h => h.ColorSpace == CupsRasterColorSpace.Rgba && h.BitsPerColor == 8);
    Refused(static h => h.ColorSpace == CupsRasterColorSpace.K && h.BitsPerColor == 4);
    Refused(static h => h is { ColorSpace: CupsRasterColorSpace.Cmyk, BitsPerColor: 8, ColorOrder: CupsRasterColorOrder.Planar });
    Assert.Throws<ArgumentException>(static () => PwgRasterFile.ToBytes(new()));
    Assert.Throws<ArgumentException>(static () => CupsRasterWriter.ToBytes(new()));
  }

  // ------------------------------------------------------------------------------------------
  // Damaged and foreign files
  // ------------------------------------------------------------------------------------------

  private static byte[] _Small(CupsRasterVersion version, bool isLittleEndian = false) {
    var pages = CupsRasterFile.FromRawImages([_Picture(9, 6, PixelFormat.Rgb24, 24), _Picture(20, 3, PixelFormat.Gray8, 8)]).Pages;
    return CupsRasterWriter.ToBytes(new() { Version = version, IsLittleEndian = isLittleEndian, Pages = pages });
  }

  [Test]
  [Category("Unit")]
  public void AFileCutOffAnywhere_IsRefused([Values] CupsRasterVersion version) {
    var data = _Small(version);
    var second = CupsRasterReader.FromSpan(data).Pages.Count == 2 ? data.Length : throw new InvalidOperationException();
    var ends = new List<int>();
    for (var length = 0; length < second; ++length)
      try {
        _ = CupsRasterReader.FromSpan(data.AsSpan(0, length));
        ends.Add(length);
      } catch (InvalidDataException) {
      }

    // Only where the first page ends is the rest a whole file.
    Assert.That(ends, Has.Count.EqualTo(1));
  }

  [TestCase(372, 0u)]
  [TestCase(372, 0x01000000u)]
  [TestCase(372, 10u)]
  [TestCase(376, 0u)]
  [TestCase(376, 0xFFFFFFFFu)]
  [TestCase(376, 0x00FFFFFFu)]
  [TestCase(384, 0u)]
  [TestCase(384, 3u)]
  [TestCase(384, 32u)]
  [TestCase(388, 32u)]
  [TestCase(392, 0u)]
  [TestCase(392, 28u)]
  [TestCase(396, 3u)]
  [TestCase(400, 21u)]
  [TestCase(400, 63u)]
  [TestCase(400, 16u + 30u)]
  [TestCase(420, 4u)]
  [TestCase(420, 0xFFFFFFFFu)]
  [TestCase(276, 0u)]
  [Category("Unit")]
  public void AHeaderThatDescribesNoPage_IsRefused(int offset, uint value) {
    var data = _Small(CupsRasterVersion.V2);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4 + offset), value);
    if (offset == 400 && value == 46) {
      // L*a*b* has three colours of 8 bits as well.
      Assert.DoesNotThrow(() => CupsRasterReader.FromSpan(data));
      return;
    }

    Assert.That(() => CupsRasterReader.FromSpan(data), Throws.InstanceOf<InvalidDataException>().With.Message.StartsWith("Page 1"));
    Assert.That(CupsRasterFile.ReadImageInfo(data) == null, Is.EqualTo(offset != 376 || value != 0x00FFFFFF));
  }

  [Test]
  [Category("Unit")]
  public void RunsAndRepeatsBeyondTheirEnd_AreRefused() {
    var page = CupsRasterFile.FromRawImage(_Picture(4, 2, PixelFormat.Gray8, 8));
    var start = CupsRasterWriter.ToBytes(page)[..(4 + CupsRasterHeader.Size)];
    void Refused(params byte[] body) => Assert.Throws<InvalidDataException>(() => CupsRasterReader.FromSpan([.. start, .. body]));
    byte[] Read(params byte[] body) => CupsRasterReader.FromSpan([.. start, .. body]).Pages.Single().ReadPixels();

    Assert.That(Read(1, 3, 7), Is.EqualTo(new byte[] { 7, 7, 7, 7, 7, 7, 7, 7 }));
    Assert.That(Read(0, 253, 1, 2, 3, 4, 0, 0, 9, 128), Is.EqualTo(new byte[] { 1, 2, 3, 4, 9, 255, 255, 255 }), "128 empties the rest of the line");
    Refused(2, 3, 7);
    Refused(1, 4, 7);
    Refused(0, 252, 1, 2, 3, 4, 5, 0, 3, 7);
    Refused(1, 3, 7, 0);
  }

  [Test]
  [Category("Unit")]
  public void TheFirstBytes_TellTheKindsOfRasterApart() {
    foreach (var name in _Files()) {
      var kind = name.EndsWith(".pwg", StringComparison.Ordinal) ? ImageFormat.PwgRaster : ImageFormat.CupsRaster;
      Assert.That(FormatRegistry.DetectFromBytes(_Bytes(name)), Is.EqualTo(kind), name);
      Assert.That(FormatRegistry.DetectFromFile(new(_Path(name))), Is.EqualTo(kind), name);
    }

    // A Sun raster keeps the name both have, and either is known by its first word.
    Assert.That(FormatRegistry.DetectFromExtension(".ras"), Is.EqualTo(ImageFormat.SunRaster));
    var folder = Directory.CreateTempSubdirectory("cupsraster");
    try {
      foreach (var (data, kind) in new[] { (_Small(CupsRasterVersion.V1), ImageFormat.CupsRaster), (_Small(CupsRasterVersion.V3, true), ImageFormat.CupsRaster) }) {
        var file = new FileInfo(Path.Combine(folder.FullName, $"{data[0]}.ras"));
        File.WriteAllBytes(file.FullName, data);
        Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(kind));
        Assert.That(FormatRegistry.Read(file)!.Width, Is.EqualTo(9));
      }
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void OtherPicturesUnderTheseNames_AreRefused() {
    foreach (var data in new byte[][] { [0xFF, 0xD8, 0xFF, 0xE0, 0, 16], [0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10], [0x42, 0x4D, 0, 0, 0, 0], [], [0x59, 0xA6, 0x6A, 0x95] }) {
      Assert.Throws<InvalidDataException>(() => CupsRasterReader.FromSpan(data));
      Assert.Throws<InvalidDataException>(() => PwgRasterFile.FromSpan(data));
      Assert.That(CupsRasterFile.MatchesSignature(data), Is.Not.True);
      Assert.That(PwgRasterFile.MatchesSignature(data), Is.Not.True);
      Assert.That(CupsRasterFile.ReadImageInfo(data), Is.Null);
    }

    Assert.Throws<InvalidDataException>(() => PwgRasterFile.FromSpan(_Small(CupsRasterVersion.V2)), "CUPS raster is not PWG raster");
  }
}
