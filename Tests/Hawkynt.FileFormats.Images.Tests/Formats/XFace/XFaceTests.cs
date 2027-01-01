using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.XFace;

namespace Hawkynt.FileFormats.Images.Tests.Formats.XFace;

[TestFixture]
public sealed class XFaceTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "XFaceFixtures", name));

  /// <summary>The pixels in the text uncompface writes: words of 16 pixels in hexadecimal.</summary>
  private static byte[] _Pixels(string name)
    => [.. Encoding.ASCII.GetString(_Fixture(name)).Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
      .Select(static word => Convert.ToInt32(word, 16))
      .SelectMany(static word => Enumerable.Range(0, 16).Select(bit => (byte)(word >> (15 - bit) & 1)))];

  private static RawImage _Gray(int width, int height, Func<int, int, byte> shade) => new() {
    Width = width,
    Height = height,
    Format = PixelFormat.Gray8,
    PixelData = [.. Enumerable.Range(0, width * height).Select(i => shade(i % width, i / width))],
  };

  // ---- reading

  [TestCase("smiley.xface", "smiley.hex")]
  [TestCase("glow.xface", "glow.hex")]
  [TestCase("ffmpeg-smiley.xface", "smiley.hex")]
  public void Face_OfAnotherProgram_HasThePixelsOfUncompface(string name, string pixels) {
    var file = XFaceReader.FromBytes(_Fixture(name));
    Assert.That(file.HasFieldName, Is.False);
    Assert.That(file.Faces, Has.Count.EqualTo(1));
    Assert.That(file.Faces[0], Is.EqualTo(_Pixels(pixels)));
  }

  [Test]
  public void Fields_AreFacesOfTheirOwn_WhateverTheCaseOfTheirName() {
    var file = XFaceReader.FromBytes(_Fixture("fields.xface"));
    Assert.That(file.HasFieldName, Is.True);
    Assert.That(file.Faces, Is.EqualTo(new[] { _Pixels("smiley.hex"), _Pixels("glow.hex") }));
    Assert.That(XFaceFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(XFaceFile.ToRawImage(file, 1).PixelData, Is.EqualTo(_Pixels("glow.hex")));
  }

  [TestCase("\n")]
  [TestCase("\r\n ")]
  [TestCase("\n\t")]
  [TestCase("")]
  public void Face_FoldedInAnyWay_IsTheSame(string fold) {
    var digits = new string([.. Encoding.ASCII.GetString(_Fixture("smiley.xface")).Where(static c => c > ' ')]);
    var text = string.Join(fold, digits.Chunk(20).Select(static part => new string(part)));
    Assert.That(XFaceReader.FromBytes(Encoding.ASCII.GetBytes("X-Face:" + text)).Faces[0], Is.EqualTo(_Pixels("smiley.hex")));
    Assert.That(XFaceReader.FromBytes(Encoding.ASCII.GetBytes("!!" + text)).Faces[0], Is.EqualTo(_Pixels("smiley.hex")), "leading zeros");
  }

  [Test]
  public void Picture_IsBlackOnWhite() {
    var picture = XFaceFile.ToRawImage(XFaceReader.FromBytes(_Fixture("smiley.xface")));
    Assert.That((picture.Width, picture.Height), Is.EqualTo((48, 48)));
    var rgb = picture.ToRgb24();
    Assert.That(rgb[0], Is.EqualTo(255), "the corner is paper");
    Assert.That(rgb[(2 * 48 + 24) * 3], Is.EqualTo(0), "the top of the head is ink");
  }

  [TestCase("smiley.xface", 1)]
  [TestCase("fields.xface", 2)]
  public void Info_SaysWhatDecodingSays(string name, int faces)
    => Assert.That(XFaceFile.ReadImageInfo(_Fixture(name)), Is.EqualTo(new ImageInfo(48, 48, 1, "Monochrome", "compface", faces)));

  // ---- damage

  [Test]
  public void Face_CutOffAnywhere_IsRefused() {
    var bytes = _Fixture("smiley.xface");
    // The last byte is the line end.
    for (var length = 0; length < bytes.Length - 1; ++length)
      Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes(bytes[..length]), $"{length} bytes");
  }

  [Test]
  public void Face_WithADoubledBackslash_IsRefused() {
    // Programs that quote the field do this; real mails have such faces.
    var text = Encoding.ASCII.GetString(_Fixture("smiley.xface"));
    Assert.That(text, Does.Contain("\\"));
    Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes(Encoding.ASCII.GetBytes(text.Replace("\\", "\\\\"))));
  }

  [TestCase("")]
  [TestCase("X-Face:")]
  [TestCase("X-Face: \n \n")]
  [TestCase("!")]
  [TestCase("X-Face: caf\u00e9")]
  [TestCase("This is a letter and not a face.")]
  public void Text_ThatIsNoFace_IsRefused(string text) {
    Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes(Encoding.Latin1.GetBytes(text)));
  }

  [Test]
  public void Digits_BeyondWhatAFaceCanTake_AreRefusedAtOnce() {
    var bytes = Enumerable.Repeat((byte)'~', 10_000_000).ToArray();
    Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes(bytes));
    Assert.That(XFaceFile.ReadImageInfo(bytes), Is.Null);
  }

  [Test]
  public void Fields_BeyondNumber_AreRefused() {
    var field = XFaceWriter.ToBytes(new() { Faces = [new byte[48 * 48]], HasFieldName = true });
    Assert.Throws<InvalidDataException>(() => XFaceReader.FromBytes([.. Enumerable.Repeat(field, 5000).SelectMany(static f => f)]));
  }

  // ---- writing

  [TestCase("smiley.hex", "smiley.xface")]
  [TestCase("glow.hex", "glow.xface")]
  public void Written_IsWhatCompfaceWrites(string pixels, string expected)
    => Assert.That(XFaceWriter.ToBytes(new() { Faces = [_Pixels(pixels)] }), Is.EqualTo(_Fixture(expected)));

  [Test]
  public void Written_KeepsTheNameOfTheFieldAndEveryFace() {
    var bytes = XFaceWriter.ToBytes(XFaceReader.FromBytes(_Fixture("fields.xface")));
    Assert.That(Encoding.ASCII.GetString(bytes), Is.EqualTo(Encoding.ASCII.GetString(_Fixture("fields.xface")).Replace("x-face:", "X-Face:")));
  }

  [Test]
  public void AnyPixels_ComeBackUnchanged() {
    var random = new Random(1084);
    for (var i = 0; i < 300; ++i) {
      var share = i / 299.0;
      var face = new byte[48 * 48];
      for (var at = 0; at < face.Length; ++at)
        face[at] = (byte)(random.NextDouble() < share ? 1 : 0);

      var written = XFaceWriter.ToBytes(new() { Faces = [face] });
      Assert.That(written.Count(static b => b > ' '), Is.LessThanOrEqualTo(666));
      Assert.That(XFaceReader.FromBytes(written).Faces[0], Is.EqualTo(face), $"{share:P0} black");
    }
  }

  [Test]
  public void Picture_IsCutAtMiddleGrey() {
    var file = XFaceFile.FromRawImage(_Gray(48, 48, static (x, y) => (byte)(x * 255 / 47)));
    Assert.That(file.Faces[0].Take(48), Is.EqualTo(Enumerable.Range(0, 48).Select(static x => (byte)(x * 255 / 47 < 128 ? 1 : 0))));
    Assert.That(XFaceReader.FromBytes(XFaceWriter.ToBytes(file)).Faces[0], Is.EqualTo(file.Faces[0]));
  }

  [Test]
  public void SeveralPictures_AreWrittenAsFields() {
    var file = XFaceFile.FromRawImages([_Gray(48, 48, static (x, _) => (byte)(x < 9 ? 0 : 255)), _Gray(48, 48, static (_, y) => (byte)(y < 9 ? 0 : 255))]);
    var back = XFaceReader.FromBytes(XFaceWriter.ToBytes(file));
    Assert.That(back.Faces, Is.EqualTo(file.Faces));
  }

  [TestCase(1, 1)]
  [TestCase(47, 48)]
  [TestCase(48, 49)]
  [TestCase(320, 200)]
  public void Picture_OfAnotherSize_IsRefused(int width, int height)
    => Assert.Throws<ArgumentException>(() => XFaceFile.FromRawImage(_Gray(width, height, static (_, _) => 0)));

  [Test]
  public void NoFace_OrOneOfTheWrongSize_IsNotWritten() {
    Assert.Throws<ArgumentException>(() => XFaceWriter.ToBytes(new()));
    Assert.Throws<ArgumentException>(() => XFaceWriter.ToBytes(new() { Faces = [new byte[47 * 48]] }));
  }
}
