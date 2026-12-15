using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.QuakeLmp;
using FileFormat.Core;

namespace FileFormat.QuakeLmp.Tests;

[TestFixture]
public class QuakeLmpReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => QuakeLmpReader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => QuakeLmpReader.FromFile(new FileInfo("nonexistent.bin")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => QuakeLmpReader.FromBytes(null!));

  [Test]
  public void FromBytes_TooSmall_ThrowsInvalidDataException()
    => Assert.Throws<InvalidDataException>(() => QuakeLmpReader.FromBytes(new byte[7]));

  [Test]
  public void FromBytes_ValidHeader_Succeeds() {
    var data = new byte[8 + 128 * 128];
    data[0] = 128;
    data[1] = 0;
    data[4] = 128; data[5] = 0;
    var result = QuakeLmpReader.FromBytes(data);
    Assert.That(result.Width, Is.GreaterThan(0));
    Assert.That(result.Height, Is.GreaterThan(0));
  }

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => QuakeLmpReader.FromStream(null!));

  [Test]
  public void FromBytes_ZeroWidth_ThrowsInvalidDataException() {
    // A zero size used to be replaced with an invented default and the file read as that picture.
    var data = new byte[8 + 64];
    data[4] = 1;
    Assert.Throws<InvalidDataException>(() => QuakeLmpReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_ZeroHeight_ThrowsInvalidDataException() {
    var data = new byte[8 + 64];
    data[0] = 1;
    Assert.Throws<InvalidDataException>(() => QuakeLmpReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_SizeBeyondTheData_ThrowsInvalidDataException() {
    var data = new byte[8 + 1];
    data[0] = 0xFF; data[1] = 0xFF;
    data[4] = 0xFF; data[5] = 0xFF;
    Assert.Throws<InvalidDataException>(() => QuakeLmpReader.FromBytes(data));
  }
}

[TestFixture]
public class RoundTripTests {

  [Test]
  public void ToBytes_WidthAndHeightAre32BitAt0And4() {
    var file = new QuakeLmpFile { Width = 300, Height = 2, PixelData = new byte[300 * 2] };
    var bytes = QuakeLmpWriter.ToBytes(file);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes), Is.EqualTo(300));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)), Is.EqualTo(2));
      Assert.That(bytes, Has.Length.EqualTo(8 + 300 * 2));
    });
    var back = QuakeLmpReader.FromBytes(bytes);
    Assert.That((back.Width, back.Height), Is.EqualTo((300, 2)));
  }

  [Test]
  public void ToBytes_PixelDataTooShort_ThrowsArgumentException() {
    var file = new QuakeLmpFile { Width = 300, Height = 2, PixelData = new byte[300 * 2 - 1] };
    Assert.Throws<ArgumentException>(() => QuakeLmpWriter.ToBytes(file));
  }

  [Test]
  public void ToBytes_ZeroWidth_ThrowsArgumentException() {
    var file = new QuakeLmpFile { Width = 0, Height = 2, PixelData = [] };
    Assert.Throws<ArgumentException>(() => QuakeLmpWriter.ToBytes(file));
  }

  [Test]
  public void RoundTrip_PixelDataPreserved() {
    var file = new QuakeLmpFile {
      Width = 128,
      Height = 128,
      PixelData = new byte[128 * 128],
    };
    for (var i = 0; i < file.PixelData.Length; ++i)
      file.PixelData[i] = (byte)(i & 0xFF);
    var bytes = QuakeLmpWriter.ToBytes(file);
    var file2 = QuakeLmpReader.FromBytes(bytes);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  public void RoundTrip_ViaRawImage() {
    var file = new QuakeLmpFile {
      Width = 128,
      Height = 128,
      PixelData = new byte[128 * 128],
    };
    var raw = QuakeLmpFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
    var file2 = QuakeLmpFile.FromRawImage(raw);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }
}

