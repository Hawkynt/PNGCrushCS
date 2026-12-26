using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.DigitalMicrograph.Tests;

[TestFixture]
public sealed class DigitalMicrographTests {

  private static DigitalMicrographImage _Image(int dataType, byte[] samples, params int[] dimensions)
    => new() { DataType = dataType, Dimensions = dimensions, Samples = samples };

  private static byte[] _Write(int version, params DigitalMicrographImage[] images)
    => DigitalMicrographWriter.ToBytes(new() { Version = version, Root = DigitalMicrographWriter.BuildTree(images) });

  /// <summary>
  /// A DM3 file built byte by byte from Boothroyd's description, big-endian values (byte-order flag 0):
  /// ImageList holding one 2x1 int16 image, plus a Thumbnails entry naming image index 5.
  /// </summary>
  private static byte[] _HandBuiltBigEndianDm3() {
    var body = new MemoryStream();
    void Bytes(params byte[] b) => body.Write(b);
    void Be32(uint v) { Span<byte> s = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(s, v); body.Write(s); }
    void Name(byte kind, string name) { Bytes(kind, 0, (byte)name.Length); body.Write(Encoding.ASCII.GetBytes(name)); }
    void Single(string name, uint type, byte[] value) { Name(0x15, name); Bytes((byte)'%', (byte)'%', (byte)'%', (byte)'%'); Be32(1); Be32(type); Bytes(value); }

    Bytes(1, 0); Be32(2);                     // root: sorted, closed, two entries
    Name(0x14, "ImageList"); Bytes(1, 0); Be32(1);
    Name(0x14, ""); Bytes(1, 0); Be32(1);     // the unnamed image entry
    Name(0x14, "ImageData"); Bytes(1, 0); Be32(3);
    Name(0x15, "Data"); Bytes((byte)'%', (byte)'%', (byte)'%', (byte)'%'); Be32(3); Be32(20); Be32(2); Be32(2);
    Bytes(0xFF, 0xFE, 0x00, 0x05);           // int16 -2 and 5, big-endian
    Single("DataType", 3, [0, 0, 0, 1]);
    Name(0x14, "Dimensions"); Bytes(1, 0); Be32(2);
    Single("", 5, [0, 0, 0, 2]);
    Single("", 5, [0, 0, 0, 1]);
    Name(0x14, "Thumbnails"); Bytes(1, 0); Be32(1);
    Name(0x14, ""); Bytes(1, 0); Be32(1);
    Single("ImageIndex", 5, [0, 0, 0, 5]);
    Bytes(0, 0, 0, 0, 0, 0, 0, 0);

    var output = new byte[12 + body.Length];
    BinaryPrimitives.WriteInt32BigEndian(output, 3);
    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), (uint)(output.Length - 16));
    BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(8), 0);
    body.ToArray().CopyTo(output, 12);
    return output;
  }

  [Test]
  public void HandBuiltBigEndianDm3_ValuesSwappedAndOffset() {
    var file = DigitalMicrographReader.FromBytes(_HandBuiltBigEndianDm3());
    Assert.That((file.Version, file.WasLittleEndian), Is.EqualTo((3, false)));
    var image = file.Images.Single();
    Assert.That((image.DataType, image.Width, image.Height, image.IsThumbnail), Is.EqualTo((1, 2, 1, false)));
    Assert.That(image.Samples, Is.EqualTo(new byte[] { 0xFE, 0xFF, 0x05, 0x00 }), "held little-endian");

    var page = DigitalMicrographFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 0x7F, 0xFE, 0x80, 0x05 }), "int16 offset by 32768, big-endian");
  }

  [Test]
  public void Detection_BySignatureAndExtension() {
    var dm3 = _Write(3, _Image(6, [1, 2, 3, 4], 2, 2));
    var dm4 = _Write(4, _Image(6, [1, 2, 3, 4], 2, 2));
    Assert.That(FormatRegistry.DetectFromBytes(dm3), Is.EqualTo(ImageFormat.DigitalMicrograph));
    Assert.That(FormatRegistry.DetectFromBytes(dm4), Is.EqualTo(ImageFormat.DigitalMicrograph));
    Assert.That(FormatRegistry.DetectFromBytes(_HandBuiltBigEndianDm3()), Is.EqualTo(ImageFormat.DigitalMicrograph));
    Assert.That(FormatRegistry.DetectFromExtension(".dm4"), Is.EqualTo(ImageFormat.DigitalMicrograph));

    var notDm = new byte[64];
    BinaryPrimitives.WriteInt32BigEndian(notDm, 3);
    Assert.That(DigitalMicrographReader.HasSignature(notDm), Is.False, "a bare version word is not enough");
  }

  [TestCase(3)]
  [TestCase(4)]
  public void Writer_RoundTripsTreeAndSamples(int version) {
    var samples = Enumerable.Range(0, 3 * 2 * 4).Select(static i => (byte)(i * 7)).ToArray();
    var image = new DigitalMicrographImage {
      DataType = 2, Dimensions = [3, 2], Samples = samples, Name = "survey",
      Calibrations = [new(1, 0.5, "nm"), new(0, 0.25, "nm")], Brightness = new(0, 1, "counts"),
    };
    var bytes = _Write(version, image);
    Assert.That(BinaryPrimitives.ReadInt32BigEndian(bytes), Is.EqualTo(version));

    var file = DigitalMicrographReader.FromBytes(bytes);
    var read = file.Images.Single();
    Assert.That(read.Samples, Is.EqualTo(samples));
    Assert.That(read.Name, Is.EqualTo("survey"));
    Assert.That(read.Calibrations, Is.EqualTo(image.Calibrations));
    Assert.That(read.Brightness, Is.EqualTo(image.Brightness));

    // The tree survives a second pass byte for byte.
    Assert.That(DigitalMicrographWriter.ToBytes(file), Is.EqualTo(bytes));
  }

  [TestCase(PixelFormat.Gray8, 6)]
  [TestCase(PixelFormat.Gray16, 10)]
  [TestCase(PixelFormat.GrayF32, 2)]
  [TestCase(PixelFormat.Rgb24, 8)]
  public void FromRawImage_KeepsPixels(PixelFormat format, int dataType) {
    var bytes = RawImage.BytesPerPixel(format) * 5 * 3;
    var data = Enumerable.Range(0, bytes).Select(static i => (byte)(i * 13 + 1)).ToArray();
    if (format == PixelFormat.GrayF32)
      for (var i = 0; i < 15; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), i * 0.5f - 3f);
    var source = new RawImage { Width = 5, Height = 3, Format = format, PixelData = data };

    var file = DigitalMicrographReader.FromBytes(FormatRegistry.Write(source, ImageFormat.DigitalMicrograph)!);
    Assert.That(file.Images[0].DataType, Is.EqualTo(dataType));
    var back = DigitalMicrographFile.ToRawImage(file);
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(data));
  }

  [Test]
  public void DataTypes_KnownVectors() {
    Assert.That(DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(_Write(3, _Image(9, [0x80, 0x7F, 0x00], 3, 1)))).PixelData,
      Is.EqualTo(new byte[] { 0x00, 0xFF, 0x80 }), "int8 offset by 128");
    Assert.That(DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(_Write(3, _Image(14, [0, 1], 2, 1)))).PixelData,
      Is.EqualTo(new byte[] { 0, 255 }), "binary");

    var int32 = new byte[8];
    BinaryPrimitives.WriteInt32LittleEndian(int32, -7);
    BinaryPrimitives.WriteInt32LittleEndian(int32.AsSpan(4), 100000);
    var page = DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(_Write(4, _Image(7, int32, 2, 1))));
    Assert.That(page.Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That((BinaryPrimitives.ReadSingleLittleEndian(page.PixelData), BinaryPrimitives.ReadSingleLittleEndian(page.PixelData.AsSpan(4))), Is.EqualTo((-7f, 100000f)));

    var complex = new byte[16];
    BinaryPrimitives.WriteDoubleLittleEndian(complex, -6);
    BinaryPrimitives.WriteDoubleLittleEndian(complex.AsSpan(8), 8);
    var magnitude = DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(_Write(3, _Image(13, complex, 1, 1))));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(magnitude.PixelData), Is.EqualTo(10f));

    var rgba = DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(_Write(3, _Image(23, [10, 20, 30, 40], 1, 1))));
    Assert.That((rgba.Format, rgba.PixelData), Is.EqualTo((PixelFormat.Rgba32, new byte[] { 30, 20, 10, 40 })), "stored B, G, R, A");
  }

  [Test]
  public void SpectrumAndStack_PagesPerPlane() {
    var spectrum = DigitalMicrographReader.FromBytes(_Write(3, _Image(6, [1, 2, 3, 4, 5], 5)));
    Assert.That(DigitalMicrographFile.ImageCount(spectrum), Is.EqualTo(1));
    Assert.That((DigitalMicrographFile.ToRawImage(spectrum).Width, DigitalMicrographFile.ToRawImage(spectrum).Height), Is.EqualTo((5, 1)));

    var stack = DigitalMicrographReader.FromBytes(_Write(4, _Image(6, [1, 2, 3, 4, 5, 6], 2, 1, 3)));
    Assert.That(DigitalMicrographFile.ImageCount(stack), Is.EqualTo(3));
    Assert.That(DigitalMicrographFile.ToRawImage(stack, 2).PixelData, Is.EqualTo(new byte[] { 5, 6 }));
  }

  [Test]
  public void Thumbnail_SkippedByImageIndex() {
    var thumbnail = _Image(23, new byte[16], 2, 2);
    var main = _Image(6, [9, 8, 7, 6], 2, 2);
    var root = DigitalMicrographWriter.BuildTree([thumbnail, main]);
    var index = DigitalMicrographTag.Group(string.Empty, DigitalMicrographTag.UInt("ImageIndex", 0));
    root.Children.Add(DigitalMicrographTag.Group("Thumbnails", index));

    var file = DigitalMicrographReader.FromBytes(DigitalMicrographWriter.ToBytes(new() { Root = root }));
    Assert.That(file.Images.Select(static i => i.IsThumbnail), Is.EqualTo(new[] { true, false }));
    Assert.That(DigitalMicrographFile.ImageCount(file), Is.EqualTo(1));
    Assert.That(DigitalMicrographFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 9, 8, 7, 6 }));
  }

  [Test]
  public void PackedComplex_MirroredMagnitude() {
    // Type 27, width 4: three stored complex values a row, centre column first.
    var samples = new byte[3 * 8];
    for (var k = 0; k < 3; ++k)
      BinaryPrimitives.WriteSingleLittleEndian(samples.AsSpan(k * 8), k + 1);
    var root = DigitalMicrographWriter.BuildTree([_Image(3, samples, 3, 1)]);
    var data = root.Find("ImageList")!.Children[0].Find("ImageData")!;
    data.Children.RemoveAll(static t => t.Name is "DataType" or "Dimensions");
    data.Children.Add(DigitalMicrographTag.Int("DataType", 27));
    data.Children.Add(DigitalMicrographTag.Group("Dimensions", DigitalMicrographTag.UInt(string.Empty, 4), DigitalMicrographTag.UInt(string.Empty, 1)));

    var page = DigitalMicrographFile.ToRawImage(DigitalMicrographReader.FromBytes(DigitalMicrographWriter.ToBytes(new() { Root = root })));
    var values = Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadSingleLittleEndian(page.PixelData.AsSpan(i * 4))).ToArray();
    Assert.That(values, Is.EqualTo(new[] { 3f, 2f, 1f, 2f }));
  }

  [Test]
  public void ReadImageInfo_ReportsMainImage() {
    var info = DigitalMicrographFile.ReadImageInfo(_Write(3, _Image(10, new byte[12], 3, 2)));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel, info.Value.ColorMode), Is.EqualTo((3, 2, 16, "uint16")));
  }

  [Test]
  public void ForeignTruncatedAndAbsurdInputRefused() {
    byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0, 0, 0, 0];
    Assert.That(() => DigitalMicrographReader.FromBytes(png), Throws.InstanceOf<InvalidDataException>());

    var good = _Write(4, _Image(6, new byte[64], 8, 8));
    for (var cut = 40; cut < good.Length - 8; cut += 37)
      Assert.That(() => DigitalMicrographReader.FromBytes(good[..cut]), Throws.InstanceOf<InvalidDataException>(), $"cut at {cut}");

    // An array claiming four billion uint32 values in a 200-byte file is refused before allocating.
    var root = DigitalMicrographTag.Group(string.Empty, DigitalMicrographTag.Group("ImageList"));
    var bytes = DigitalMicrographWriter.ToBytes(new() { Version = 3, Root = new() { IsGroup = true, Children = [new() { Name = "x", Info = [20, 5, 1], Data = new byte[4] }, root.Children[0]] } });
    var at = bytes.AsSpan().IndexOf("%%%%"u8) + 4 + 12;
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), 0xFFFFFFF0);
    Assert.That(() => DigitalMicrographReader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("more values"));

    var mismatch = _Write(3, _Image(10, new byte[12], 3, 2));
    var dims = DigitalMicrographReader.FromBytes(mismatch);
    Assert.That(dims.Images[0].Samples.Length, Is.EqualTo(12));
    var tampered = DigitalMicrographWriter.ToBytes(new() { Root = DigitalMicrographWriter.BuildTree([_Image(10, new byte[10], 3, 2)]) });
    Assert.That(() => DigitalMicrographReader.FromBytes(tampered), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("need"));
  }

  [Test]
  public void UnsupportedDataTypeRefusedByName() {
    var root = DigitalMicrographWriter.BuildTree([_Image(6, new byte[4], 2, 2)]);
    var data = root.Find("ImageList")!.Children[0].Find("ImageData")!;
    data.Children.RemoveAll(static t => t.Name == "DataType");
    data.Children.Add(DigitalMicrographTag.Int("DataType", 5));
    Assert.That(() => DigitalMicrographReader.FromBytes(DigitalMicrographWriter.ToBytes(new() { Root = root })),
      Throws.InstanceOf<NotSupportedException>().With.Message.Contains("packed complex (DM2)"));
  }
}
