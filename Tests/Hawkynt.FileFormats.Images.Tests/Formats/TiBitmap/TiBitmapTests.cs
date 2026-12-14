using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.TiBitmap;
using FileFormat.Core;

namespace FileFormat.TiBitmap.Tests;

[TestFixture]
public class TiBitmapReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => TiBitmapReader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => TiBitmapReader.FromFile(new FileInfo("nonexistent.bin")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => TiBitmapReader.FromBytes(null!));

  [Test]
  public void FromBytes_TooSmall_ThrowsInvalidDataException()
    => Assert.Throws<InvalidDataException>(() => TiBitmapReader.FromBytes(new byte[7]));

  [Test]
  public void FromBytes_ValidHeader_Succeeds() {
    var data = new byte[8 + (96 + 7) / 8 * 64];
    data[0] = 96;
    data[1] = 0;
    data[4] = 64; data[5] = 0;
    var result = TiBitmapReader.FromBytes(data);
    Assert.That(result.Width, Is.GreaterThan(0));
    Assert.That(result.Height, Is.GreaterThan(0));
  }

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => TiBitmapReader.FromStream(null!));

  [Test]
  public void FromBytes_ZeroWidth_ThrowsInvalidDataException() {
    // A zero size used to be replaced with an invented default and the file read as that picture.
    var data = new byte[8 + 64];
    data[4] = 1;
    Assert.Throws<InvalidDataException>(() => TiBitmapReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_ZeroHeight_ThrowsInvalidDataException() {
    var data = new byte[8 + 64];
    data[0] = 1;
    Assert.Throws<InvalidDataException>(() => TiBitmapReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_SizeBeyondTheData_ThrowsInvalidDataException() {
    var data = new byte[8 + 1];
    data[0] = 0xFF; data[1] = 0xFF;
    data[4] = 0xFF; data[5] = 0xFF;
    Assert.Throws<InvalidDataException>(() => TiBitmapReader.FromBytes(data));
  }
}

[TestFixture]
public class RoundTripTests {

  [Test]
  public void ToBytes_WidthAndHeightAre32BitAt0And4() {
    var file = new TiBitmapFile { Width = 300, Height = 2, PixelData = new byte[(300 + 7) / 8 * 2] };
    var bytes = TiBitmapWriter.ToBytes(file);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes), Is.EqualTo(300));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)), Is.EqualTo(2));
      Assert.That(bytes, Has.Length.EqualTo(8 + (300 + 7) / 8 * 2));
    });
    var back = TiBitmapReader.FromBytes(bytes);
    Assert.That((back.Width, back.Height), Is.EqualTo((300, 2)));
  }

  [Test]
  public void ToBytes_PixelDataTooShort_ThrowsArgumentException() {
    var file = new TiBitmapFile { Width = 300, Height = 2, PixelData = new byte[(300 + 7) / 8 * 2 - 1] };
    Assert.Throws<ArgumentException>(() => TiBitmapWriter.ToBytes(file));
  }

  [Test]
  public void ToBytes_ZeroWidth_ThrowsArgumentException() {
    var file = new TiBitmapFile { Width = 0, Height = 2, PixelData = [] };
    Assert.Throws<ArgumentException>(() => TiBitmapWriter.ToBytes(file));
  }

  [Test]
  public void RoundTrip_PixelDataPreserved() {
    var file = new TiBitmapFile {
      Width = 96,
      Height = 64,
      PixelData = new byte[(96 + 7) / 8 * 64],
    };
    for (var i = 0; i < file.PixelData.Length; ++i)
      file.PixelData[i] = (byte)(i & 0xFF);
    var bytes = TiBitmapWriter.ToBytes(file);
    var file2 = TiBitmapReader.FromBytes(bytes);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  public void RoundTrip_ViaRawImage() {
    var file = new TiBitmapFile {
      Width = 96,
      Height = 64,
      PixelData = new byte[(96 + 7) / 8 * 64],
    };
    var raw = TiBitmapFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed1));
    var file2 = TiBitmapFile.FromRawImage(raw);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }
}

