using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.HereticM32.Tests;

/// <summary>What a Heretic II / Soldier of Fortune 32-bit texture is.</summary>
/// <remarks>
/// The files are built by hand from the <c>miptex32_t</c> layout in the Heretic II <c>qfiles.h</c>,
/// not by the writer under test, so a reader and writer sharing one mistake cannot pass.
/// </remarks>
[TestFixture]
public sealed class HereticM32Tests {

  /// <summary>A file with a 4x2 level and a 2x1 level, every field set to something recognisable.</summary>
  private static byte[] _HandBuilt() {
    var data = new byte[968 + 4 * 2 * 4 + 2 * 1 * 4];
    BinaryPrimitives.WriteInt32LittleEndian(data, 4);
    "textures/wall"u8.CopyTo(data.AsSpan(4));
    "alt"u8.CopyTo(data.AsSpan(132));
    "next"u8.CopyTo(data.AsSpan(260));
    "broken"u8.CopyTo(data.AsSpan(388));

    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(516), 4);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(520), 2);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(580), 2);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(584), 1);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(644), 968);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(648), 968 + 32);

    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(708), 0x11);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(712), 0x22);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(716), 7);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(720), 0.5f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(724), 2f);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(728), 3);
    "detail/rock"u8.CopyTo(data.AsSpan(732));
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(860), 4f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(864), 8f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(868), 0.25f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(872), 0.75f);
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(876), 0.125f);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(880), 5);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(884), 6);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(888), 2);

    // Soldier of Fortune's damage_health, which Heretic II leaves as unused space.
    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(892), 100f);
    data[967] = 0xEE;

    for (var i = 0; i < 4 * 2; ++i) {
      data[968 + i * 4] = (byte)(i * 30);
      data[968 + i * 4 + 1] = (byte)(255 - i);
      data[968 + i * 4 + 2] = (byte)i;
      data[968 + i * 4 + 3] = (byte)(i * 16);
    }

    for (var i = 0; i < 8; ++i)
      data[968 + 32 + i] = 0xA0;

    return data;
  }

  [Test]
  [Category("Unit")]
  public void Header_Is968Bytes_WithTheFieldsWhereQfilesPutsThem() {
    Assert.Multiple(() => {
      Assert.That(HereticM32File.HeaderSize, Is.EqualTo(968));
      Assert.That(HereticM32File.WidthsOffset, Is.EqualTo(516));
      Assert.That(HereticM32File.OffsetsOffset, Is.EqualTo(644));
      Assert.That(HereticM32File.DetailOffset, Is.EqualTo(732));
      Assert.That(HereticM32File.TailOffset, Is.EqualTo(888));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ReadsEveryHeaderField() {
    var file = HereticM32Reader.FromBytes(_HandBuilt());
    Assert.Multiple(() => {
      Assert.That(file.Name, Is.EqualTo("textures/wall"));
      Assert.That(file.AltName, Is.EqualTo("alt"));
      Assert.That(file.AnimName, Is.EqualTo("next"));
      Assert.That(file.DamageName, Is.EqualTo("broken"));
      Assert.That(file.Width, Is.EqualTo(4));
      Assert.That(file.Height, Is.EqualTo(2));
      Assert.That(file.Flags, Is.EqualTo(0x11));
      Assert.That(file.Contents, Is.EqualTo(0x22));
      Assert.That(file.Value, Is.EqualTo(7));
      Assert.That(file.ScaleX, Is.EqualTo(0.5f));
      Assert.That(file.ScaleY, Is.EqualTo(2f));
      Assert.That(file.MipScale, Is.EqualTo(3));
      Assert.That(file.DetailName, Is.EqualTo("detail/rock"));
      Assert.That(file.DetailScaleX, Is.EqualTo(4f));
      Assert.That(file.DetailScaleY, Is.EqualTo(8f));
      Assert.That(file.DetailU, Is.EqualTo(0.25f));
      Assert.That(file.DetailV, Is.EqualTo(0.75f));
      Assert.That(file.DetailAlpha, Is.EqualTo(0.125f));
      Assert.That(file.DetailSourceBlendMode, Is.EqualTo(5));
      Assert.That(file.DetailDestinationBlendMode, Is.EqualTo(6));
      Assert.That(file.Flags2, Is.EqualTo(2));
      Assert.That(BinaryPrimitives.ReadSingleLittleEndian(file.Tail.AsSpan(4)), Is.EqualTo(100f));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_ReadsRgbaPixelsOfEveryLevel() {
    var file = HereticM32Reader.FromBytes(_HandBuilt());
    Assert.Multiple(() => {
      Assert.That(file.PixelData[4..8], Is.EqualTo(new byte[] { 30, 254, 1, 16 }));
      Assert.That(file.MipMaps, Has.Count.EqualTo(1));
      Assert.That(file.MipMaps[0].Width, Is.EqualTo(2));
      Assert.That(file.MipMaps[0].Height, Is.EqualTo(1));
      Assert.That(file.MipMaps[0].PixelData, Is.All.EqualTo(0xA0));
    });
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_IsRgba32InFileOrder() {
    var raw = HereticM32File.ToRawImage(HereticM32Reader.FromBytes(_HandBuilt()));
    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgba32));
      Assert.That(raw.PixelData[28..32], Is.EqualTo(new byte[] { 210, 248, 7, 112 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_ReproducesAHandBuiltFileByteForByte() {
    var original = _HandBuilt();
    Assert.That(HereticM32Writer.ToBytes(HereticM32Reader.FromBytes(original)), Is.EqualTo(original));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RoundTripsPixels() {
    var pixels = Enumerable.Range(0, 3 * 5 * 4).Select(i => (byte)(i * 7)).ToArray();
    var image = new RawImage { Width = 3, Height = 5, Format = PixelFormat.Rgba32, PixelData = pixels };
    var bytes = HereticM32Writer.ToBytes(HereticM32File.FromRawImage(image));
    var back = HereticM32File.ToRawImage(HereticM32Reader.FromBytes(bytes));
    Assert.Multiple(() => {
      Assert.That(bytes.Length, Is.EqualTo(968 + pixels.Length));
      Assert.That(back.Width, Is.EqualTo(3));
      Assert.That(back.Height, Is.EqualTo(5));
      Assert.That(back.PixelData, Is.EqualTo(pixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_WrongVersion_IsRefused() {
    var data = _HandBuilt();
    data[0] = 2;
    Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_Truncated_IsRefused() {
    var data = _HandBuilt();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data[..967]));
      Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data[..^1]));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_AbsurdSize_IsRefusedBeforeAllocating() {
    var data = _HandBuilt();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(516), 0xFFFFFFFF);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(580), 0xFFFFFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_OffsetBeyondTheFile_IsRefused() {
    var data = _HandBuilt();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(648), 0x7FFFFFF0);
    Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_NoLevels_IsRefused() {
    var data = _HandBuilt();
    data.AsSpan(516, 4).Clear();
    Assert.Throws<InvalidDataException>(() => HereticM32Reader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void Registry_FindsTheFormatByItsExtension_AndRoundTrips() {
    Assert.That(FormatRegistry.DetectFromExtension(".m32"), Is.EqualTo(ImageFormat.HereticM32));
    var image = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgba32, PixelData = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16] };
    var bytes = FormatRegistry.Write(image, ImageFormat.HereticM32)!;
    Assert.That(HereticM32Reader.FromBytes(bytes).PixelData, Is.EqualTo(image.PixelData));
  }
}
