using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Xisf.Tests;

[TestFixture]
public sealed class XisfTests {

  private const int _Width = 7;
  private const int _Height = 5;

  /// <summary>Builds a monolithic file whose single attachment starts at byte 4096.</summary>
  private static byte[] _Build(string body, byte[]? attachment = null) {
    var header = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?><xisf version=\"1.0\" xmlns=\"http://www.pixinsight.com/xisf\">{body}</xisf>");
    var output = new byte[4096 + (attachment?.Length ?? 0)];
    "XISF0100"u8.CopyTo(output);
    BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)header.Length);
    header.CopyTo(output, 16);
    attachment?.CopyTo(output, 4096);
    return output;
  }

  private static ushort _U16(XisfImage image, int index) => BinaryPrimitives.ReadUInt16LittleEndian(image.Samples.AsSpan(index * 2));

  private static float _F32(RawImage image, int index) => BinaryPrimitives.ReadSingleLittleEndian(image.PixelData.AsSpan(index * 4));

  // ---- files written by the independent xisf Python package ----

  [Test]
  public void PythonWritten_UInt16Lz4hcShuffled_SamplesAndKeyword() {
    var file = XisfReader.FromBytes(XisfSamples.U16MonoLz4hcSh);
    var image = file.Images.Single();

    Assert.That((image.Width, image.Height, image.Channels, image.SampleFormat), Is.EqualTo((_Width, _Height, 1, XisfSampleFormat.UInt16)));
    Assert.That(image.CompressionCodec, Is.EqualTo("lz4hc+sh"));
    for (var y = 0; y < _Height; ++y)
      for (var x = 0; x < _Width; ++x)
        Assert.That(_U16(image, y * _Width + x), Is.EqualTo(x * 1000 + y * 37 + 3));

    Assert.That(image.FitsKeywords.Single(k => k.Name == "OBJECT").Value, Is.EqualTo("'TEST'"));
    var page = XisfFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(page.PixelData.AsSpan(2 * (4 * _Width + 6))), Is.EqualTo(6 * 1000 + 4 * 37 + 3));
  }

  [Test]
  public void PythonWritten_Float32RgbZlibShuffled_PlanarToRgbF32() {
    var file = XisfReader.FromBytes(XisfSamples.F32RgbZlibSh);
    Assert.That(file.Images[0].CompressionCodec, Is.EqualTo("zlib+sh"));
    Assert.That(file.Images[0].Bounds, Is.EqualTo((0d, 1d)));

    var page = XisfFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.RgbF32));
    for (var y = 0; y < _Height; ++y)
      for (var x = 0; x < _Width; ++x) {
        var p = (y * _Width + x) * 3;
        Assert.That(_F32(page, p), Is.EqualTo((float)(x / 6.0)));
        Assert.That(_F32(page, p + 1), Is.EqualTo((float)(y / 4.0)));
        Assert.That(_F32(page, p + 2), Is.EqualTo((float)((x + y) / 10.0)));
      }
  }

  [Test]
  public void PythonWritten_UInt8RgbZstd_Rgb24() {
    var file = XisfReader.FromBytes(XisfSamples.U8RgbZstdNormal);
    Assert.That(file.Images[0].CompressionCodec, Is.EqualTo("zstd"));
    var page = XisfFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Rgb24));
    for (var y = 0; y < _Height; ++y)
      for (var x = 0; x < _Width; ++x) {
        var p = (y * _Width + x) * 3;
        Assert.That(page.PixelData[p..(p + 3)], Is.EqualTo(new[] { (byte)(x * 30), (byte)(y * 50), (byte)(x * y % 256) }));
      }
  }

  [Test]
  public void PythonWritten_UncompressedUInt16AndFloat64() {
    var u16 = XisfReader.FromBytes(XisfSamples.U16MonoLz4).Images[0];
    Assert.That(u16.CompressionCodec, Is.Null, "the writer stored the block raw because LZ4 did not shrink it");
    Assert.That(_U16(u16, 3 * _Width + 2), Is.EqualTo(2 * 3 + 3 * 1000));

    var page = XisfFile.ToRawImage(XisfReader.FromBytes(XisfSamples.F64MonoRaw));
    Assert.That(page.Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That(_F32(page, 2 * _Width + 5), Is.EqualTo((float)((5 - 3) * 0.125 + 2 * 0.01)));
  }

  [Test]
  public void Registry_DetectsBySignatureAndExtension() {
    Assert.That(FormatRegistry.DetectFromBytes(XisfSamples.F64MonoRaw), Is.EqualTo(ImageFormat.Xisf));
    Assert.That(FormatRegistry.DetectFromExtension(".xisf"), Is.EqualTo(ImageFormat.Xisf));
  }

  [Test]
  public void ReadImageInfo_FromHeaderOnly() {
    var info = XisfFile.ReadImageInfo(XisfSamples.F32RgbZlibSh.AsSpan(0, 4096));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel, info.Value.FrameCount), Is.EqualTo((_Width, _Height, 96, 1)));
    Assert.That(info.Value.Compression, Is.EqualTo("zlib+sh"));
  }

  // ---- hand-built vectors ----

  [Test]
  public void Shuffle_KnownVectorKeepsTrailingBytes() {
    byte[] data = [1, 2, 3, 4, 5, 6, 7];
    var shuffled = XisfDataBlock.Shuffle(data, 2);
    Assert.That(shuffled, Is.EqualTo(new byte[] { 1, 3, 5, 2, 4, 6, 7 }));
    Assert.That(XisfDataBlock.Unshuffle(shuffled, 2), Is.EqualTo(data));
  }

  [Test]
  public void EmbeddedHexAndBase64_BigEndian() {
    var hex = _Build("<Image geometry=\"2:1:1\" sampleFormat=\"UInt16\" byteOrder=\"big\" location=\"embedded\"><Data encoding=\"hex\">0102 ff00</Data></Image>");
    var image = XisfReader.FromBytes(hex).Images[0];
    Assert.That(image.WasBigEndian, Is.True);
    Assert.That(image.Samples, Is.EqualTo(new byte[] { 0x02, 0x01, 0x00, 0xFF }), "held little-endian");

    var base64 = _Build($"<Image geometry=\"3:1:1\" sampleFormat=\"UInt8\" location=\"embedded\"><Data encoding=\"base64\">\n {Convert.ToBase64String([9, 8, 7])}\n</Data></Image>");
    Assert.That(XisfReader.FromBytes(base64).Images[0].Samples, Is.EqualTo(new byte[] { 9, 8, 7 }));
  }

  [Test]
  public void Checksum_VerifiedAndMismatchRefused() {
    byte[] samples = [1, 2, 3, 4];
    var sha1 = Convert.ToHexString(SHA1.HashData(samples)).ToLowerInvariant();
    var good = _Build($"<Image geometry=\"2:2:1\" sampleFormat=\"UInt8\" location=\"attachment:4096:4\" checksum=\"sha1:{sha1}\"/>", samples);
    Assert.That(XisfReader.FromBytes(good).Images[0].Samples, Is.EqualTo(samples));

    var sha512 = Convert.ToHexString(SHA512.HashData(samples));
    var upper = _Build($"<Image geometry=\"2:2:1\" sampleFormat=\"UInt8\" location=\"attachment:4096:4\" checksum=\"sha512:{sha512}\"/>", samples);
    Assert.That(XisfReader.FromBytes(upper).Images[0].Samples, Is.EqualTo(samples));

    var bad = (byte[])good.Clone();
    bad[4096] ^= 1;
    Assert.That(() => XisfReader.FromBytes(bad), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("checksum"));
  }

  [Test]
  public void Subblocks_CompressedAndUncompressedRevision2() {
    byte[] first = Enumerable.Repeat((byte)0x55, 64).ToArray();
    byte[] second = [10, 20, 30, 40];
    using var buffer = new MemoryStream();
    using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, true))
      zlib.Write(first);
    var packed = buffer.ToArray();
    var stored = packed.Concat(second).ToArray();

    var data = _Build($"<Image geometry=\"68:1:1\" sampleFormat=\"UInt8\" compression=\"zlib:68\" subblocks=\"{packed.Length},64:4,4\" location=\"attachment:4096:{stored.Length}\"/>", stored);
    Assert.That(XisfReader.FromBytes(data).Images[0].Samples, Is.EqualTo(first.Concat(second).ToArray()));
  }

  [Test]
  public void Lz4LiteralBlock_Decoded() {
    byte[] samples = [5, 6, 7, 8, 9, 10];
    var block = Lz4Block.PackLiteralOnly(samples);
    var data = _Build($"<Image geometry=\"3:1:1\" sampleFormat=\"UInt16\" compression=\"lz4:6\" location=\"attachment:4096:{block.Length}\"/>", block);
    Assert.That(XisfReader.FromBytes(data).Images[0].Samples, Is.EqualTo(samples));
  }

  [Test]
  public void VolumeAndAlpha_PagesPerPlane() {
    // 2x1 pixels, 3 z-planes, grey + alpha, planar: channel 0 of every plane, then channel 1.
    byte[] samples = [1, 2, 3, 4, 5, 6, 100, 101, 102, 103, 104, 105];
    var data = _Build("<Image geometry=\"2:1:3:2\" sampleFormat=\"UInt8\" location=\"attachment:4096:12\"/>", samples);
    var file = XisfReader.FromBytes(data);
    Assert.That(XisfFile.ImageCount(file), Is.EqualTo(3));
    var page = XisfFile.ToRawImage(file, 2);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 5, 104, 6, 105 }));
  }

  [Test]
  public void ComplexAndUInt32_AsFloat() {
    var complex = new byte[8];
    BinaryPrimitives.WriteSingleLittleEndian(complex, 3f);
    BinaryPrimitives.WriteSingleLittleEndian(complex.AsSpan(4), 4f);
    var page = XisfFile.ToRawImage(XisfReader.FromBytes(_Build("<Image geometry=\"1:1:1\" sampleFormat=\"Complex32\" location=\"attachment:4096:8\"/>", complex)));
    Assert.That(_F32(page, 0), Is.EqualTo(5f), "magnitude");

    var u32 = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(u32, uint.MaxValue);
    var full = XisfFile.ToRawImage(XisfReader.FromBytes(_Build("<Image geometry=\"1:1:1\" sampleFormat=\"UInt32\" location=\"attachment:4096:4\"/>", u32)));
    Assert.That(_F32(full, 0), Is.EqualTo(1f));
  }

  [Test]
  public void IntegerWithBounds_MappedToFloatRange() {
    var page = XisfFile.ToRawImage(XisfReader.FromBytes(_Build("<Image geometry=\"2:1:1\" sampleFormat=\"UInt8\" bounds=\"0:100\" location=\"attachment:4096:2\"/>", [50, 100])));
    Assert.That(page.Format, Is.EqualTo(PixelFormat.GrayF32));
    Assert.That((_F32(page, 0), _F32(page, 1)), Is.EqualTo((0.5f, 1f)));
  }

  [Test]
  public void NormalPixelStorage_Interleaved() {
    var page = XisfFile.ToRawImage(XisfReader.FromBytes(_Build("<Image geometry=\"2:1:3\" sampleFormat=\"UInt8\" colorSpace=\"RGB\" pixelStorage=\"Normal\" location=\"attachment:4096:6\"/>", [1, 2, 3, 4, 5, 6])));
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
  }

  [Test]
  public void ReferenceAndPropertiesAndThumbnail_Read() {
    var thumb = Convert.ToBase64String([200]);
    var vector = new byte[8];
    BinaryPrimitives.WriteSingleLittleEndian(vector, 1.5f);
    BinaryPrimitives.WriteSingleLittleEndian(vector.AsSpan(4), -2f);
    var data = _Build(
      "<Image geometry=\"1:1:1\" sampleFormat=\"UInt8\" location=\"attachment:4096:1\">" +
      "<Property id=\"Observer:Name\" type=\"String\">Anne</Property>" +
      "<Property id=\"Exposure\" type=\"Float64\" value=\"1.25\"/>" +
      $"<Property id=\"Coeffs\" type=\"F32Vector\" length=\"2\" location=\"inline:base64\">{Convert.ToBase64String(vector)}</Property>" +
      "<Reference ref=\"K1\"/>" +
      $"<Thumbnail geometry=\"1:1:1\" sampleFormat=\"UInt8\" location=\"embedded\"><Data encoding=\"base64\">{thumb}</Data></Thumbnail>" +
      "</Image><FITSKeyword uid=\"K1\" name=\"EXPTIME\" value=\"300\" comment=\"seconds\"/>",
      [42]);

    var image = XisfReader.FromBytes(data).Images[0];
    Assert.That(image.Properties.Single(p => p.Id == "Observer:Name").Value, Is.EqualTo("Anne"));
    Assert.That(image.Properties.Single(p => p.Id == "Exposure").Value, Is.EqualTo("1.25"));
    var coeffs = image.Properties.Single(p => p.Id == "Coeffs");
    Assert.That((coeffs.Length, coeffs.Data), Is.EqualTo((2L, vector)));
    Assert.That(image.FitsKeywords.Single(), Is.EqualTo(new XisfFitsKeyword("EXPTIME", "300", "seconds")));
    Assert.That(image.Thumbnail!.Samples, Is.EqualTo(new byte[] { 200 }));
    Assert.That(XisfFile.ImageCount(XisfReader.FromBytes(data)), Is.EqualTo(1), "a thumbnail is not a page");
  }

  // ---- writer ----

  private static RawImage _Picture(PixelFormat format) {
    var bytes = RawImage.BytesPerPixel(format) * _Width * _Height;
    var data = new byte[bytes];
    if (RawImage.IsFloatingPointFormat(format))
      for (var i = 0; i < bytes / 4; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), i / 97f - 0.1f);
    else
      for (var i = 0; i < bytes; ++i)
        data[i] = (byte)(i * 37 + 11);
    return new() { Width = _Width, Height = _Height, Format = format, PixelData = data };
  }

  [Test]
  public void Writer_RoundTripsEveryKeptFormatAndCodec(
    [Values(PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayAlpha16, PixelFormat.GrayAlpha32, PixelFormat.Rgb24, PixelFormat.Rgba32,
      PixelFormat.Rgb48, PixelFormat.Rgba64, PixelFormat.GrayF32, PixelFormat.GrayAlphaF32, PixelFormat.RgbF32, PixelFormat.RgbaF32)] PixelFormat format,
    [Values] XisfCompression compression) {
    var source = _Picture(format);
    var file = XisfFile.FromRawImage(source);
    var bytes = XisfWriter.ToBytes(new() { Images = file.Images, Compression = compression });
    var back = XisfFile.ToRawImage(XisfReader.FromBytes(bytes));
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(source.PixelData));
  }

  [Test]
  public void Writer_OtherFormatsBecomeRgb() {
    var source = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Bgra32, PixelData = [1, 2, 3, 255, 4, 5, 6, 128] };
    var back = XisfFile.ToRawImage(XisfReader.FromBytes(FormatRegistry.Write(source, ImageFormat.Xisf)!));
    Assert.That(back.Format, Is.EqualTo(PixelFormat.Rgba32));
    Assert.That(back.PixelData, Is.EqualTo(new byte[] { 3, 2, 1, 255, 6, 5, 4, 128 }));
  }

  [Test]
  public void Writer_KeepsMetadataThumbnailAndIcc() {
    var icc = Enumerable.Range(0, 300).Select(static i => (byte)i).ToArray();
    var image = XisfFile.FromRawImage(_Picture(PixelFormat.Gray16)).Images[0];
    var thumbnail = XisfFile.FromRawImage(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Gray8, PixelData = [1, 2, 3, 4] }).Images[0];
    var original = new XisfFile {
      Images = [
        new() {
          Dimensions = image.Dimensions, Channels = 1, SampleFormat = image.SampleFormat, Samples = image.Samples,
          ImageType = "Light", Id = "main", Offset = 12.5, IccProfile = icc, Thumbnail = thumbnail,
          FitsKeywords = [new("EXPTIME", "300", "seconds"), new("HISTORY", "", "made by a test")],
          Properties = [
            new("Observer:Name", "String") { Value = " spaced  text " },
            new("Exposure", "Float64") { Value = "1.25", Comment = "s" },
            new("Coeffs", "F64Vector") { Data = new byte[16], Length = 2 },
            new("Grid", "UI8Matrix") { Data = [1, 2, 3, 4, 5, 6], Rows = 2, Columns = 3 },
          ],
        },
      ],
      UnitProperties = [new("XISF:CreatorApplication", "String") { Value = "unit test" }],
    };

    var back = XisfReader.FromBytes(XisfWriter.ToBytes(original));
    var read = back.Images.Single();
    Assert.That(read.Samples, Is.EqualTo(image.Samples));
    Assert.That((read.ImageType, read.Id, read.Offset), Is.EqualTo(("Light", "main", (double?)12.5)));
    Assert.That(read.IccProfile, Is.EqualTo(icc));
    Assert.That(read.Thumbnail!.Samples, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
    Assert.That(read.FitsKeywords, Is.EqualTo(original.Images[0].FitsKeywords));
    Assert.That(read.Properties.Select(static p => (p.Id, p.Type, p.Value, p.Comment)), Is.EqualTo(original.Images[0].Properties.Select(static p => (p.Id, p.Type, p.Value, p.Comment))));
    Assert.That(read.Properties[3].Data, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
    Assert.That((read.Properties[3].Rows, read.Properties[3].Columns), Is.EqualTo((2L, 3L)));
    Assert.That(back.UnitProperties.Single(p => p.Id == "XISF:CreatorApplication").Value, Is.EqualTo("unit test"));
    Assert.That(back.UnitProperties.Any(p => p.Id == "XISF:CreationTime"), Is.True);
    Assert.That(XisfFile.ToRawImage(back).Metadata!.IccProfile, Is.EqualTo(icc));
  }

  // ---- refusals ----

  [Test]
  public void ForeignAndTruncatedInputRefused() {
    byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
    byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0, 1, 1, 0, 0, 1];
    byte[] bmp = [0x42, 0x4D, 0x3E, 0, 0, 0, 0, 0, 0, 0, 0x3E, 0, 0, 0, 40, 0];
    foreach (var foreign in new[] { png, jpeg, bmp })
      Assert.That(() => XisfReader.FromBytes(foreign), Throws.InstanceOf<InvalidDataException>());

    var whole = XisfSamples.F64MonoRaw;
    Assert.That(() => XisfReader.FromBytes(whole[..2000]), Throws.InstanceOf<InvalidDataException>());
    Assert.That(() => XisfReader.FromBytes(whole[..4200]), Throws.InstanceOf<InvalidDataException>(), "attachment cut short");
  }

  [Test]
  public void AbsurdGeometryRefusedBeforeAllocating() {
    var huge = _Build("<Image geometry=\"100000:100000:3\" sampleFormat=\"Float64\" location=\"attachment:4096:8\"/>", new byte[8]);
    Assert.That(() => XisfReader.FromBytes(huge), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("too large"));

    var bomb = _Build("<Image geometry=\"20000:20000:1\" sampleFormat=\"UInt8\" compression=\"zlib:400000000\" location=\"attachment:4096:8\"/>", new byte[8]);
    Assert.That(() => XisfReader.FromBytes(bomb), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cannot expand"));

    var mismatch = _Build("<Image geometry=\"4:4:1\" sampleFormat=\"UInt8\" compression=\"zlib:99\" location=\"attachment:4096:8\"/>", new byte[8]);
    Assert.That(() => XisfReader.FromBytes(mismatch), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void UnsupportedFeaturesRefusedByName() {
    var external = _Build("<Image geometry=\"1:1:1\" sampleFormat=\"UInt8\" location=\"path(@header_dir/data.xisb)\"/>");
    Assert.That(() => XisfReader.FromBytes(external), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("distributed"));

    var lab = XisfReader.FromBytes(_Build("<Image geometry=\"1:1:3\" sampleFormat=\"UInt8\" colorSpace=\"CIELab\" location=\"attachment:4096:3\"/>", [1, 2, 3]));
    Assert.That(lab.Images[0].Samples, Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(() => XisfFile.ToRawImage(lab), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("L*a*b*"));

    var codec = _Build("<Image geometry=\"1:1:1\" sampleFormat=\"UInt8\" compression=\"bzip2:1\" location=\"attachment:4096:1\"/>", [1]);
    Assert.That(() => XisfReader.FromBytes(codec), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("bzip2"));

    var doctype = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE xisf [<!ENTITY a \"b\">]><xisf version=\"1.0\"/>");
    var withDtd = new byte[16 + doctype.Length];
    "XISF0100"u8.CopyTo(withDtd);
    BinaryPrimitives.WriteUInt32LittleEndian(withDtd.AsSpan(8), (uint)doctype.Length);
    doctype.CopyTo(withDtd, 16);
    Assert.That(() => XisfReader.FromBytes(withDtd), Throws.InstanceOf<InvalidDataException>());
  }
}
