using System;
using System.IO;
using FileFormat.DoomFlat;
using FileFormat.Core;

namespace FileFormat.DoomFlat.Tests;

[TestFixture]
public class DoomFlatReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => DoomFlatReader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => DoomFlatReader.FromFile(new FileInfo("nonexistent.bin")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => DoomFlatReader.FromBytes(null!));

  [Test]
  public void FromBytes_TooSmall_ThrowsInvalidDataException()
    => Assert.Throws<InvalidDataException>(() => DoomFlatReader.FromBytes(new byte[1]));

  [Test]
  public void FromBytes_ExactSize_Succeeds() {
    var data = new byte[4096];
    var result = DoomFlatReader.FromBytes(data);
    Assert.That(result.Width, Is.EqualTo(64));
    Assert.That(result.Height, Is.EqualTo(64));
  }

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => DoomFlatReader.FromStream(null!));
}

[TestFixture]
public class RoundTripTests {

  [Test]
  public void RoundTrip_AllBytes_Preserved() {
    var original = new byte[4096];
    for (var i = 0; i < original.Length; ++i)
      original[i] = (byte)(i * 7 & 0xFF);
    var file = DoomFlatReader.FromBytes(original);
    var written = DoomFlatWriter.ToBytes(file);
    Assert.That(written, Is.EqualTo(original));
  }

  [Test]
  public void RoundTrip_ViaFile() {
    var original = new byte[4096];
    var tmp = Path.GetTempFileName();
    try {
      File.WriteAllBytes(tmp, original);
      var file = DoomFlatReader.FromFile(new FileInfo(tmp));
      var written = DoomFlatWriter.ToBytes(file);
      Assert.That(written, Is.EqualTo(original));
    } finally {
      File.Delete(tmp);
    }
  }
}


/// <summary>
/// A flat carries no palette and is drawn with Doom's PLAYPAL, the same one the picture reader uses.
/// </summary>
/// <remarks>
/// The pinned entries were read from the PLAYPAL lump of id's <c>doom2.wad</c>; Freedoom 0.13.0's
/// lump is byte-identical.
/// </remarks>
[TestFixture]
public class DoomFlatPaletteTests {

  [Test]
  [Category("Unit")]
  public void ToRawImage_UsesDoomsPlaypal() {
    var raw = DoomFlatFile.ToRawImage(new() { PixelData = new byte[DoomFlatFile.FileSize] });

    Assert.Multiple(() => {
      Assert.That(raw.PaletteCount, Is.EqualTo(256));
      Assert.That(raw.Palette, Is.EqualTo(FileFormat.DoomPicture.DoomPlaypal.ToRgb()));
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(0, 0, 0, 0)]
  [TestCase(4, 255, 255, 255)]
  [TestCase(16, 255, 183, 183)]
  [TestCase(112, 119, 255, 111)]
  [TestCase(176, 255, 0, 0)]
  [TestCase(231, 255, 255, 0)]
  [TestCase(247, 0, 0, 0)]
  [TestCase(255, 167, 107, 107)]
  public void ToRawImage_PinsKnownPlaypalEntries(int index, int r, int g, int b) {
    var pixels = new byte[DoomFlatFile.FileSize];
    pixels[0] = (byte)index;
    var rgba = DoomFlatFile.ToRawImage(new() { PixelData = pixels }).ToRgba32();
    Assert.That(rgba[..4], Is.EqualTo(new[] { (byte)r, (byte)g, (byte)b, (byte)255 }));
  }

  [Test]
  [Category("Unit")]
  public void SaveAsPalette_IsDoomsPlaypal() {
    var modes = Hawkynt.FileFormats.Images.FormatRegistry.GetEntry(Hawkynt.FileFormats.Images.ImageFormat.DoomFlat)!.VideoModes!;
    var palette = modes[0].AvailablePalettes![0];
    Assert.That(palette.ToPackedRgb(), Is.EqualTo(FileFormat.DoomPicture.DoomPlaypal.ToRgb()));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_MapsPlaypalColoursToTheirIndices() {
    var playpal = FileFormat.DoomPicture.DoomPlaypal.ToRgb();
    var rgb = new byte[DoomFlatFile.FileSize * 3];
    // Index 247 is black like index 0, so the first match is the one expected for it.
    int[] indices = [4, 16, 112, 176, 231, 255];
    for (var i = 0; i < indices.Length; ++i)
      playpal.AsSpan(indices[i] * 3, 3).CopyTo(rgb.AsSpan(i * 3));

    var flat = DoomFlatFile.FromRawImage(new() {
      Width = DoomFlatFile.FixedWidth, Height = DoomFlatFile.FixedHeight, Format = PixelFormat.Rgb24, PixelData = rgb,
    });
    Assert.That(flat.PixelData[..indices.Length], Is.EqualTo(Array.ConvertAll(indices, i => (byte)i)));
  }
}
