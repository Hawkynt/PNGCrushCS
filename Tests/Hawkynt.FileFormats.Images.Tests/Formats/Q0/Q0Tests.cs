using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Q0;
using FileFormat.Core;

namespace FileFormat.Q0.Tests;

[TestFixture]
public class Q0ReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => Q0Reader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => Q0Reader.FromFile(new FileInfo("nonexistent.bin")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => Q0Reader.FromBytes(null!));

  [Test]
  public void FromBytes_TooSmall_ThrowsInvalidDataException()
    => Assert.Throws<InvalidDataException>(() => Q0Reader.FromBytes(new byte[7]));

  [Test]
  public void FromBytes_ValidHeader_Succeeds() {
    var data = new byte[8 + 640 * 400 * 3];
    data[0] = 128;
    data[1] = 2;
    data[4] = 144; data[5] = 1;
    var result = Q0Reader.FromBytes(data);
    Assert.That(result.Width, Is.GreaterThan(0));
    Assert.That(result.Height, Is.GreaterThan(0));
  }

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => Q0Reader.FromStream(null!));

  [Test]
  public void FromBytes_ZeroWidth_ThrowsInvalidDataException() {
    // A zero size used to be replaced with an invented default and the file read as that picture.
    var data = new byte[8 + 64];
    data[4] = 1;
    Assert.Throws<InvalidDataException>(() => Q0Reader.FromBytes(data));
  }

  [Test]
  public void FromBytes_ZeroHeight_ThrowsInvalidDataException() {
    var data = new byte[8 + 64];
    data[0] = 1;
    Assert.Throws<InvalidDataException>(() => Q0Reader.FromBytes(data));
  }

  [Test]
  public void FromBytes_SizeBeyondTheData_ThrowsInvalidDataException() {
    var data = new byte[8 + 1];
    data[0] = 0xFF; data[1] = 0xFF;
    data[4] = 0xFF; data[5] = 0xFF;
    Assert.Throws<InvalidDataException>(() => Q0Reader.FromBytes(data));
  }
}

[TestFixture]
public class RoundTripTests {

  [Test]
  public void ToBytes_WidthAndHeightAre32BitAt0And4() {
    var file = new Q0File { Width = 300, Height = 2, PixelData = new byte[300 * 2 * 3] };
    var bytes = Q0Writer.ToBytes(file);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes), Is.EqualTo(300));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)), Is.EqualTo(2));
      Assert.That(bytes, Has.Length.EqualTo(8 + 300 * 2 * 3));
    });
    var back = Q0Reader.FromBytes(bytes);
    Assert.That((back.Width, back.Height), Is.EqualTo((300, 2)));
  }

  [Test]
  public void ToBytes_PixelDataTooShort_ThrowsArgumentException() {
    var file = new Q0File { Width = 300, Height = 2, PixelData = new byte[300 * 2 * 3 - 1] };
    Assert.Throws<ArgumentException>(() => Q0Writer.ToBytes(file));
  }

  [Test]
  public void ToBytes_ZeroWidth_ThrowsArgumentException() {
    var file = new Q0File { Width = 0, Height = 2, PixelData = [] };
    Assert.Throws<ArgumentException>(() => Q0Writer.ToBytes(file));
  }

  [Test]
  public void RoundTrip_PixelDataPreserved() {
    var file = new Q0File {
      Width = 640,
      Height = 400,
      PixelData = new byte[640 * 400 * 3],
    };
    for (var i = 0; i < file.PixelData.Length; ++i)
      file.PixelData[i] = (byte)(i & 0xFF);
    var bytes = Q0Writer.ToBytes(file);
    var file2 = Q0Reader.FromBytes(bytes);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  public void RoundTrip_ViaRawImage() {
    var file = new Q0File {
      Width = 640,
      Height = 400,
      PixelData = new byte[640 * 400 * 3],
    };
    var raw = Q0File.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgb24));
    var file2 = Q0File.FromRawImage(raw);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }
}

