using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Kontron.Tests;

[TestFixture]
public sealed class KontronTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "KontronFixtures", name);

  private static byte[] _Bytes(string name) => File.ReadAllBytes(_Fixture(name));

  private static string _Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  private static IEnumerable<TestCaseData> SpecRows()
    => File.ReadLines(_Fixture("spec-expected.tsv")).Select(static l => l.Split('\t'))
      .Select(static e => new TestCaseData(e[0], int.Parse(e[1]), int.Parse(e[2]), int.Parse(e[3]), e[4] == "yes", e[5], e[6]).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(SpecRows))]
  [Category("Unit")]
  public void EverySample_IsWhatWasLaidOut(string name, int frames, int width, int height, bool hasPalette, string samples, string palette) {
    var data = _Bytes(name);
    var file = KontronFile.FromBytes(data);
    Assert.That((file.FrameCount, file.Width, file.Height, file.Palette != null), Is.EqualTo((frames, width, height, hasPalette)));
    var pages = Enumerable.Range(0, KontronFile.ImageCount(file)).Select(i => KontronFile.ToRawImage(file, i)).ToList();
    Assert.That(_Sha(pages.SelectMany(static p => p.PixelData).ToArray()), Is.EqualTo(samples));
    Assert.That(pages[0].Format, Is.EqualTo(hasPalette ? PixelFormat.Indexed8 : PixelFormat.Gray8));
    if (hasPalette)
      Assert.That(_Sha(pages[0].Palette!), Is.EqualTo(palette));

    Assert.That(KontronFile.ToBytes(file), Is.EqualTo(data), "written back byte for byte");
    Assert.That(KontronFile.ReadImageInfo(data), Is.EqualTo(new ImageInfo(width, height, 8, hasPalette ? "Indexed" : "Grayscale", "None", frames)));
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Kontron));
  }

  [Test]
  [Category("Unit")]
  public void TheGrafX2Header_IsKept() {
    var file = KontronFile.FromBytes(_Bytes("grafx2.img"));
    Assert.That(file.Reserved[4], Is.EqualTo(0xFF));
    Assert.That(System.Text.Encoding.ASCII.GetString(file.Reserved, 23, 6), Is.EqualTo("GRAFX2"));
    Assert.That(KontronFile.FromBytes(_Bytes("palette-trailing.img")).TrailingData, Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void GreysAreWrittenWithoutAndColoursWithAColourTable() {
    var grey = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Gray8, PixelData = Enumerable.Range(0, 15).Select(static i => (byte)(i * 17)).ToArray() };
    var written = KontronFile.ToBytes(KontronFile.FromRawImage(grey));
    Assert.That(written.Length, Is.EqualTo(128 + 15));
    Assert.That(KontronFile.ToRawImage(KontronFile.FromBytes(written)).PixelData, Is.EqualTo(grey.PixelData));

    var colour = new RawImage { Width = 5, Height = 3, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 45).Select(static i => (byte)(i % 3 == 0 ? 200 : i)).ToArray() };
    written = KontronFile.ToBytes(KontronFile.FromRawImage(colour.EnsureFormat(PixelFormat.Indexed8)));
    var back = KontronFile.ToRawImage(KontronFile.FromBytes(written));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(back.EnsureFormat(PixelFormat.Rgb24).PixelData, Is.EqualTo(colour.PixelData));
    Assert.That(written[14], Is.EqualTo(0xFF));
  }

  [Test]
  [Category("Unit")]
  public void WhatWouldReadBackOtherwise_IsRefused() {
    static void Refuses(KontronFile file) => Assert.That(() => KontronFile.ToBytes(file), Throws.ArgumentException);

    Refuses(new() { Width = 0, Height = 1, Data = [1] });
    Refuses(new() { Width = 2, Height = 2, Data = [1, 2, 3] });
    Refuses(new() { Width = 1, Height = 1, Data = [1], Palette = new byte[3] });
    Refuses(new() { Width = 1, Height = 1, Data = [1], Reserved = new byte[2] });
    Refuses(new() { Width = 1, Height = 1, Data = [1], TrailingData = [2] });
    // 768 pixels: one image with a colour table is also two without, so the size cannot tell them apart.
    Refuses(new() { Width = 32, Height = 24, Data = new byte[768 * 2] });
    Assert.That(() => KontronFile.FromRawImage(new RawImage { Width = 70000, Height = 1, Format = PixelFormat.Gray8, PixelData = new byte[70000] }), Throws.ArgumentException);
  }

  private static IEnumerable<TestCaseData> Broken() {
    static byte[] Header(int width, int height, int extra) {
      var data = new byte[128 + extra];
      KontronFile.Magic.CopyTo(data);
      BitConverter.GetBytes((ushort)width).CopyTo(data, 6);
      BitConverter.GetBytes((ushort)height).CopyTo(data, 8);
      return data;
    }

    yield return new TestCaseData(Array.Empty<byte>()).SetName("{m}(empty)");
    yield return new TestCaseData(new byte[200]).SetName("{m}(no magic)");
    yield return new TestCaseData(Header(0, 5, 10)).SetName("{m}(no width)");
    yield return new TestCaseData(Header(4, 0, 10)).SetName("{m}(no height)");
    yield return new TestCaseData(Header(4, 4, 15)).SetName("{m}(an image short)");
    yield return new TestCaseData(Header(4, 4, 33)).SetName("{m}(neither layout)");
    yield return new TestCaseData(Header(4, 4, 0)[..100]).SetName("{m}(header cut off)");
  }

  [TestCaseSource(nameof(Broken))]
  [Category("Unit")]
  public void BrokenFiles_AreRefused(byte[] data) {
    Assert.That(() => KontronFile.FromBytes(data), Throws.TypeOf<InvalidDataException>().With.Message.Not.Empty);
    Assert.That(KontronFile.ReadImageInfo(data), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void OtherImgFiles_AreNotTaken() {
    var folder = Directory.CreateTempSubdirectory("kontron");
    try {
      var file = new FileInfo(Path.Combine(folder.FullName, "kontron.img"));
      File.WriteAllBytes(file.FullName, _Bytes("kontron.img"));
      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(ImageFormat.Kontron));
      Assert.That(KontronFile.MatchesSignature(new byte[16]), Is.Null);
      Assert.That(KontronFile.MatchesSignature(_Bytes("grafx2.img").AsSpan(0, 16)), Is.True);
    } finally {
      folder.Delete(true);
    }
  }
}
