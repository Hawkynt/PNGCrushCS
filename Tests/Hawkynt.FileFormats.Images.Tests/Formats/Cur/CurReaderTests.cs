using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Cur;

namespace FileFormat.Cur.Tests;

[TestFixture]
public sealed class CurReaderTests {

  [Test]
  [Category("Unit")]
  public void FromBytes_Null_ThrowsArgumentNullException() {
    Assert.Throws<ArgumentNullException>(() => CurReader.FromBytes(null!));
  }

  [Test]
  [Category("Unit")]
  public void FromFile_Null_ThrowsArgumentNullException() {
    Assert.Throws<ArgumentNullException>(() => CurReader.FromFile(null!));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_TooSmall_ThrowsInvalidDataException() {
    var data = new byte[4];
    Assert.Throws<InvalidDataException>(() => CurReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_InvalidType_ThrowsInvalidDataException() {
    var data = new byte[6];
    data[0] = 0; data[1] = 0; // reserved = 0
    data[2] = 1; data[3] = 0; // type = 1 (Icon, not Cursor)
    data[4] = 0; data[5] = 0; // count = 0
    Assert.Throws<InvalidDataException>(() => CurReader.FromBytes(data));
  }

  [TestCase(40000, 16000, 32, 0)]
  [TestCase(40000, 16000, 24, 0)]
  [TestCase(40000, 16000, 8, 0)]
  [TestCase(40000, 16000, 4, 0)]
  [TestCase(40000, 32000, 1, 0)]
  [TestCase(16, 32, 4, 500_000_000)]
  [TestCase(16, 32, 1, 500_000_000)]
  [Category("Unit")]
  public void ToRawImage_RefusesRowsThatAreNotThere_BeforeMakingRoomForThem(int width, int height, int bitsPerPixel, int colors) {
    // Given a cursor of a few hundred bytes whose bitmap header was damaged.
    var data = CurWriter.ToBytes(CurFile.FromRawImage(new() { Width = 16, Height = 16, Format = PixelFormat.Bgra32, PixelData = new byte[1024] }));
    var dib = data.AsSpan(22);
    BinaryPrimitives.WriteInt32LittleEndian(dib[4..], width);
    BinaryPrimitives.WriteInt32LittleEndian(dib[8..], height);
    BinaryPrimitives.WriteInt16LittleEndian(dib[14..], (short)bitsPerPixel);
    BinaryPrimitives.WriteInt32LittleEndian(dib[32..], colors);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => CurFile.ToRawImage(CurReader.FromBytes(data)));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
