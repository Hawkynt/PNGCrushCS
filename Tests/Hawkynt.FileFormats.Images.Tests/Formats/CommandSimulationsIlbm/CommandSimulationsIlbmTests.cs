using System;
using System.Linq;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.CommandSimulationsIlbm.Tests;

[TestFixture]
public sealed class CommandSimulationsIlbmTests {

  /// <summary>
  /// A 16x3, four-plane, ByteRun1 picture built by hand in the Command Simulations layout (reversed
  /// chunk names, little-endian lengths and BMHD words), with a GRAB chunk to be dropped. Index (x, y)
  /// is (3x + 5y) mod 16 for x below 12 and 7 beyond; palette entry i is (16i, 255 - 16i, 37i).
  /// </summary>
  private const string _CASE = "4d524f46900000004d424c4944484d421400000010000300000000000400010000000a0b4001c80050414d433000000000ff0010ef2520df4a30cf6f40bf9450afb9609fde708f03807f28906f4da05f72b04f97c03fbcd02fe1e01f06f00f2b42415247040000000100020059444f422400000001555f01666f012d2f011ce001aaaf01333f01969f01718001555f01999f014b4f01c730";

  /// <summary>What Deark (cs_ilbm, then its ILBM decoder) made of <see cref="_CASE"/>, as RGB rows.</summary>
  private const string _DEARK_RGB = "00ff0030cf6f609fde906f4dc03fbcf00f2b20df4a50afb9807f28b04f97e01f0610ef25708f03708f03708f03708f0350afb9807f28b04f97e01f0610ef2540bf94708f03a05f72d02fe100ff0030cf6f609fde708f03708f03708f03708f03a05f72d02fe100ff0030cf6f609fde906f4dc03fbcf00f2b20df4a50afb9807f28b04f97708f03708f03708f03708f03";

  private static byte[] _Case() => Convert.FromHexString(_CASE);

  [Test]
  [Category("Unit")]
  public void Header_IsReadLittleEndian() {
    var file = CommandSimulationsIlbmFile.FromSpan(_Case());
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((16, 3)));
      Assert.That(file.Picture.NumPlanes, Is.EqualTo(4));
      Assert.That(file.Picture.XAspect, Is.EqualTo(10));
      Assert.That(file.Picture.YAspect, Is.EqualTo(11));
      Assert.That((file.Picture.PageWidth, file.Picture.PageHeight), Is.EqualTo((320, 200)));
    });
  }

  [Test]
  [Category("Unit")]
  public void Pixels_MatchDeark() {
    var raw = CommandSimulationsIlbmFile.ToRawImage(CommandSimulationsIlbmFile.FromSpan(_Case()));
    Assert.That(raw.ToRgb24(), Is.EqualTo(Convert.FromHexString(_DEARK_RGB)));
  }

  [Test]
  [Category("Unit")]
  public void ToBigEndian_IsTheIlbmDearkWrites() {
    var standard = CommandSimulationsIlbmCodec.ToBigEndian(_Case());
    Assert.Multiple(() => {
      Assert.That(standard.AsSpan(0, 4).ToArray(), Is.EqualTo("FORM"u8.ToArray()));
      Assert.That(standard.AsSpan(8, 8).ToArray(), Is.EqualTo("ILBMBMHD"u8.ToArray()));
      Assert.That(standard.AsSpan(16, 4).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 20 }));
      Assert.That(standard.AsSpan(20, 4).ToArray(), Is.EqualTo(new byte[] { 0, 16, 0, 3 }));
      Assert.That(System.Text.Encoding.ASCII.GetString(standard).Contains("GRAB"), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_ProducesTheReversedLittleEndianLayout() {
    var bytes = CommandSimulationsIlbmFile.ToBytes(CommandSimulationsIlbmFile.FromSpan(_Case()));
    Assert.Multiple(() => {
      Assert.That(bytes.AsSpan(0, 4).ToArray(), Is.EqualTo("MROF"u8.ToArray()));
      Assert.That(BitConverter.ToUInt32(bytes, 4), Is.EqualTo((uint)bytes.Length - 8));
      Assert.That(bytes.AsSpan(8, 8).ToArray(), Is.EqualTo("MBLIDHMB"u8.ToArray()));
      Assert.That(BitConverter.ToUInt16(bytes, 20), Is.EqualTo(16));
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.CommandSimulationsIlbm));
    });
  }

  [Test]
  [Category("Unit")]
  public void TransparentColour_IsClearWithMasking2() {
    var data = _Case();
    data[12 + 8 + 9] = 2;
    data[12 + 8 + 12] = 3;
    data[12 + 8 + 13] = 0;
    var raw = CommandSimulationsIlbmFile.ToRawImage(CommandSimulationsIlbmFile.FromSpan(data));
    Assert.That(raw.AlphaTable, Is.Not.Null);
    Assert.That(raw.AlphaTable![3], Is.Zero);
    Assert.That(raw.AlphaTable.Count(a => a == 255), Is.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_KeepsThePicture() {
    var original = CommandSimulationsIlbmFile.ToRawImage(CommandSimulationsIlbmFile.FromSpan(_Case()));
    var written = CommandSimulationsIlbmFile.ToBytes(CommandSimulationsIlbmFile.FromRawImage(original));
    var back = CommandSimulationsIlbmFile.ToRawImage(CommandSimulationsIlbmFile.FromSpan(written));
    Assert.That(back.ToRgb24(), Is.EqualTo(original.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_ReadsTheHeader() {
    var info = CommandSimulationsIlbmFile.ReadImageInfo(_Case());
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel, info.Value.Compression), Is.EqualTo((16, 3, 4, "ByteRun1")));
  }

  [Test]
  [Category("Unit")]
  public void StandardIlbm_IsNotClaimed() {
    var standard = CommandSimulationsIlbmCodec.ToBigEndian(_Case());
    Assert.That(FormatRegistry.DetectFromBytes(standard), Is.EqualTo(ImageFormat.Ilbm));
    Assert.Throws<InvalidDataException>(() => CommandSimulationsIlbmFile.FromSpan(standard));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = _Case();
    foreach (var length in new[] { 0, 4, 11, 12, 20, 39, 100, bytes.Length - 2 })
      Assert.Throws<InvalidDataException>(() => CommandSimulationsIlbmFile.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void AbsurdLengths_AreRefusedBeforeAllocating() {
    var bytes = _Case();
    bytes[4] = 0xFF;
    bytes[5] = 0xFF;
    bytes[6] = 0xFF;
    bytes[7] = 0x1F;
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => CommandSimulationsIlbmFile.FromSpan(bytes));
    bytes = _Case();
    bytes[16] = 0xFF;
    bytes[17] = 0xFF;
    Assert.Throws<InvalidDataException>(() => CommandSimulationsIlbmFile.FromSpan(bytes));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }
}
