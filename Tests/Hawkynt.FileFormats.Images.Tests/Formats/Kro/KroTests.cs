using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Kro.Tests;

[TestFixture]
[Category("Unit")]
public sealed class KroTests {

  /// <summary>An independently built KRO file: the header fields in big-endian order, then <paramref name="payload"/>.</summary>
  private static byte[] _File(int width, int height, int depth, int channels, byte[] payload, string magic = "KRO", int version = 1) {
    var bytes = new byte[20 + payload.Length];
    for (var i = 0; i < 3; ++i)
      bytes[i] = (byte)magic[i];
    bytes[3] = (byte)version;
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), width);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8), height);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(12), depth);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), channels);
    payload.CopyTo(bytes, 20);
    return bytes;
  }

  private static byte[] _Pattern(int length) => Enumerable.Range(0, length).Select(static i => (byte)(i * 37 + 11)).ToArray();

  [TestCase(8, 1)]
  [TestCase(8, 3)]
  [TestCase(16, 2)]
  [TestCase(16, 4)]
  [TestCase(32, 1)]
  [TestCase(32, 4)]
  [TestCase(8, 7)]
  [TestCase(16, 5)]
  public void ReadAndWrite_PreserveEverySample(int depth, int channels) {
    var payload = _Pattern(3 * 2 * channels * depth / 8);
    var data = _File(3, 2, depth, channels, payload);

    var file = KroReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Depth, file.Channels), Is.EqualTo((3, 2, depth, channels)));
      Assert.That(file.PixelData, Is.EqualTo(payload));
      Assert.That(KroWriter.ToBytes(file), Is.EqualTo(data));
    });
  }

  [Test]
  public void Read_SixteenBitSamplesAreBigEndianInTheGenericModel() {
    var file = KroReader.FromBytes(_File(2, 1, 16, 1, [0x12, 0x34, 0xAB, 0xCD]));

    var image = KroFile.ToRawImage(file);

    Assert.That(image.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(image.PixelData, Is.EqualTo(new byte[] { 0x12, 0x34, 0xAB, 0xCD }));
  }

  [Test]
  public void Read_FloatSamplesKeepEveryBit() {
    float[] values = [-0.0f, -1.5f, 1e30f, float.PositiveInfinity, float.NaN, 3.25f];
    var payload = new byte[values.Length * 4];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteSingleBigEndian(payload.AsSpan(i * 4), values[i]);
    payload[16 + 3] = 0x5A; // a NaN with its own payload bits
    var data = _File(2, 1, 32, 3, payload);

    var image = KroFile.ToRawImage(KroReader.FromBytes(data));

    Assert.That(image.Format, Is.EqualTo(PixelFormat.RgbF32));
    for (var i = 0; i < values.Length; ++i)
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(image.PixelData.AsSpan(i * 4)), Is.EqualTo(BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(i * 4))), $"sample {i}");
    Assert.That(KroWriter.ToBytes(KroFile.FromRawImage(image)), Is.EqualTo(data));
  }

  [TestCase(PixelFormat.Gray8, 8, 1)]
  [TestCase(PixelFormat.GrayAlpha16, 8, 2)]
  [TestCase(PixelFormat.Rgb24, 8, 3)]
  [TestCase(PixelFormat.Rgba32, 8, 4)]
  [TestCase(PixelFormat.Gray16, 16, 1)]
  [TestCase(PixelFormat.GrayAlpha32, 16, 2)]
  [TestCase(PixelFormat.Rgb48, 16, 3)]
  [TestCase(PixelFormat.Rgba64, 16, 4)]
  [TestCase(PixelFormat.GrayF32, 32, 1)]
  [TestCase(PixelFormat.GrayAlphaF32, 32, 2)]
  [TestCase(PixelFormat.RgbF32, 32, 3)]
  [TestCase(PixelFormat.RgbaF32, 32, 4)]
  public void NativeGenericImage_SurvivesEncodeAndDecode(PixelFormat format, int depth, int channels) {
    var image = new RawImage { Width = 5, Height = 3, Format = format, PixelData = _Pattern(5 * 3 * channels * depth / 8) };

    var file = KroFile.FromRawImage(image);
    var back = KroFile.ToRawImage(KroReader.FromBytes(KroWriter.ToBytes(file)));

    Assert.Multiple(() => {
      Assert.That((file.Depth, file.Channels), Is.EqualTo((depth, channels)));
      Assert.That(back.Format, Is.EqualTo(format));
      Assert.That(back.PixelData, Is.EqualTo(image.PixelData));
    });
  }

  [Test]
  public void OtherGenericFormats_AreConvertedBeforeEncoding() {
    var bgra = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Bgra32, PixelData = [1, 2, 3, 4, 5, 6, 7, 8] };

    var file = KroFile.FromRawImage(bgra);

    Assert.That((file.Depth, file.Channels), Is.EqualTo((8, 4)));
    Assert.That(file.PixelData, Is.EqualTo(new byte[] { 3, 2, 1, 4, 7, 6, 5, 8 }));
  }

  [Test]
  public void MoreThanFourBands_AreRefusedByTheGenericModelNotDropped() {
    var file = KroReader.FromBytes(_File(1, 1, 8, 5, [1, 2, 3, 4, 5]));

    Assert.Throws<NotSupportedException>(() => KroFile.ToRawImage(file));
  }

  [Test]
  public void LowercaseMagic_IsAccepted_AndWrittenBackUppercase() {
    var data = _File(1, 1, 8, 1, [9], magic: "kro");

    var file = KroReader.FromBytes(data);

    Assert.That(KroWriter.ToBytes(file).AsSpan(0, 4).ToArray(), Is.EqualTo("KRO\u0001"u8.ToArray()));
  }

  [Test]
  public void TrailingBytes_AreIgnored() {
    var data = _File(1, 1, 8, 2, [7, 8, 0xEE, 0xEE]);

    Assert.That(KroReader.FromBytes(data).PixelData, Is.EqualTo(new byte[] { 7, 8 }));
  }

  [Test]
  public void HeaderAlone_GivesImageInfo() {
    var header = _File(640, 480, 16, 3, []);

    var info = KroFile.ReadImageInfo(header);

    Assert.That(info, Is.EqualTo(new ImageInfo(640, 480, 48, "RGB", "None", 1)));
  }

  private static TestCaseData _Bad(string name, byte[] data, bool headerValid = false) => new TestCaseData(data, headerValid).SetName("Invalid_IsRefused_" + name);

  private static System.Collections.Generic.IEnumerable<TestCaseData> Invalid() {
    yield return _Bad("Short", new byte[19]);
    yield return _Bad("ForeignMagic", _File(1, 1, 8, 1, [0], magic: "KRA"));
    yield return _Bad("Version2", _File(1, 1, 8, 1, [0], version: 2));
    yield return _Bad("Depth12", _File(1, 1, 12, 1, [0, 0]));
    yield return _Bad("ZeroWidth", _File(0, 1, 8, 1, []));
    yield return _Bad("NegativeHeight", _File(1, -1, 8, 1, []));
    yield return _Bad("ZeroBands", _File(1, 1, 8, 0, []));
    yield return _Bad("Overflowing", _File(int.MaxValue, int.MaxValue, 32, int.MaxValue, []));
    yield return _Bad("Truncated", _File(2, 2, 16, 3, new byte[23]), headerValid: true);
  }

  [TestCaseSource(nameof(Invalid))]
  public void Invalid_IsRefused(byte[] data, bool headerValid) {
    Assert.Throws<InvalidDataException>(() => KroReader.FromBytes(data));
    Assert.That(KroFile.ReadImageInfo(data).HasValue, Is.EqualTo(headerValid), "the header alone decides the info");
  }

  [Test]
  public void Registry_DetectsReadsAndWritesKro() {
    var data = _File(2, 2, 8, 3, _Pattern(12));

    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromExtension(".kro"), Is.EqualTo(ImageFormat.Kro));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Kro));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(e => e.Format), Does.Contain(ImageFormat.Kro));
    });
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Jpeg)]
  public void OtherContentNamedKro_KeepsItsOwnFormat(ImageFormat format) {
    var picture = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = _Pattern(48) };
    var data = FormatRegistry.Write(picture, format)!;

    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(format));
    Assert.That(KroFile.ReadImageInfo(data), Is.Null);
  }
}
