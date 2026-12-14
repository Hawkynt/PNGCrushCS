using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.HalfLifeMdl;
using FileFormat.Core;

namespace FileFormat.HalfLifeMdl.Tests;

[TestFixture]
public class HalfLifeMdlReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => HalfLifeMdlReader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => HalfLifeMdlReader.FromFile(new FileInfo("nonexistent.bin")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => HalfLifeMdlReader.FromBytes(null!));

  [Test]
  public void FromBytes_TooSmall_ThrowsInvalidDataException()
    => Assert.Throws<InvalidDataException>(() => HalfLifeMdlReader.FromBytes(new byte[15]));

  [Test]
  public void FromBytes_ValidHeader_Succeeds() {
    var data = new byte[16 + 256 * 256];
    data[0] = 0;
    data[1] = 1;
    data[4] = 0; data[5] = 1;
    var result = HalfLifeMdlReader.FromBytes(data);
    Assert.That(result.Width, Is.GreaterThan(0));
    Assert.That(result.Height, Is.GreaterThan(0));
  }

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => HalfLifeMdlReader.FromStream(null!));

  [Test]
  public void FromBytes_ZeroWidth_ThrowsInvalidDataException() {
    // A zero size used to be replaced with an invented default and the file read as that picture.
    var data = new byte[16 + 64];
    data[4] = 1;
    Assert.Throws<InvalidDataException>(() => HalfLifeMdlReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_ZeroHeight_ThrowsInvalidDataException() {
    var data = new byte[16 + 64];
    data[0] = 1;
    Assert.Throws<InvalidDataException>(() => HalfLifeMdlReader.FromBytes(data));
  }

  [Test]
  public void FromBytes_SizeBeyondTheData_ThrowsInvalidDataException() {
    var data = new byte[16 + 1];
    data[0] = 0xFF; data[1] = 0xFF;
    data[4] = 0xFF; data[5] = 0xFF;
    Assert.Throws<InvalidDataException>(() => HalfLifeMdlReader.FromBytes(data));
  }
}

[TestFixture]
public class RoundTripTests {

  [Test]
  public void ToBytes_WidthAndHeightAre32BitAt0And4() {
    var file = new HalfLifeMdlFile { Width = 300, Height = 2, PixelData = new byte[300 * 2] };
    var bytes = HalfLifeMdlWriter.ToBytes(file);
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes), Is.EqualTo(300));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)), Is.EqualTo(2));
      Assert.That(bytes, Has.Length.EqualTo(16 + 300 * 2));
    });
    var back = HalfLifeMdlReader.FromBytes(bytes);
    Assert.That((back.Width, back.Height), Is.EqualTo((300, 2)));
  }

  [Test]
  public void ToBytes_PixelDataTooShort_ThrowsArgumentException() {
    var file = new HalfLifeMdlFile { Width = 300, Height = 2, PixelData = new byte[300 * 2 - 1] };
    Assert.Throws<ArgumentException>(() => HalfLifeMdlWriter.ToBytes(file));
  }

  [Test]
  public void ToBytes_ZeroWidth_ThrowsArgumentException() {
    var file = new HalfLifeMdlFile { Width = 0, Height = 2, PixelData = [] };
    Assert.Throws<ArgumentException>(() => HalfLifeMdlWriter.ToBytes(file));
  }

  [Test]
  public void RoundTrip_PixelDataPreserved() {
    var file = new HalfLifeMdlFile {
      Width = 256,
      Height = 256,
      PixelData = new byte[256 * 256],
    };
    for (var i = 0; i < file.PixelData.Length; ++i)
      file.PixelData[i] = (byte)(i & 0xFF);
    var bytes = HalfLifeMdlWriter.ToBytes(file);
    var file2 = HalfLifeMdlReader.FromBytes(bytes);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  public void RoundTrip_ViaRawImage() {
    var file = new HalfLifeMdlFile {
      Width = 256,
      Height = 256,
      PixelData = new byte[256 * 256],
    };
    var raw = HalfLifeMdlFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
    var file2 = HalfLifeMdlFile.FromRawImage(raw);
    Assert.That(file2.PixelData, Is.EqualTo(file.PixelData));
  }
}

