using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.AmiraMesh.Tests;

[TestFixture]
public sealed class AmiraMeshTests {

  private static byte[] _Ascii(string text) => Encoding.ASCII.GetBytes(text);

  private static byte[] _Concat(params byte[][] parts) => parts.SelectMany(static p => p).ToArray();

  private static float _Float(AmiraMeshFile file, int x, int y, int z, int c = 0) {
    var index = ((z * file.Height + y) * file.Width + x) * file.Components + c;
    return BinaryPrimitives.ReadSingleLittleEndian(file.PixelData.AsSpan(index * 4, 4));
  }

  private static string _Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

  // ---- real files, compared against ahds ----

  [Test]
  public void TestScalar_HeaderAndSamplesMatchAhds() {
    var file = AmiraMeshReader.FromBytes(AmiraMeshSamples.TestScalar);

    Assert.That((file.Width, file.Height, file.Depth, file.Components), Is.EqualTo((4, 6, 8, 1)));
    Assert.That(file.DataType, Is.EqualTo(AmiraMeshDataType.Float));
    Assert.That(file.Encoding, Is.EqualTo(AmiraMeshEncoding.BinaryLittleEndian));
    Assert.That(file.FieldName, Is.EqualTo("Data"));
    Assert.That(file.BoundingBox, Is.EqualTo(new[] { -1, 0, 0, 1, -0.5, 0.5 }));
    Assert.That(_Float(file, 0, 0, 0), Is.EqualTo(-1f));
    Assert.That(_Float(file, 1, 0, 0), Is.EqualTo(0.33333337f));
    Assert.That(_Float(file, 2, 0, 0), Is.EqualTo(1.6666667f));
    Assert.That(_Float(file, 3, 0, 0), Is.EqualTo(3f));
    Assert.That(_Float(file, 3, 5, 7), Is.EqualTo(1f));
    Assert.That(_Sha256(file.PixelData), Is.EqualTo("7d68380bbfce2c918bfbb4c3c42e74c30ccdff3383f9ef5f2fe36b08b902c8d9"));
  }

  [Test]
  public void TestVector3C_ComponentsInterleavedAndPagedAsRgbF32() {
    var file = AmiraMeshReader.FromBytes(AmiraMeshSamples.TestVector3C);

    Assert.That((file.Width, file.Height, file.Depth, file.Components), Is.EqualTo((4, 6, 8, 3)));
    Assert.That(_Sha256(file.PixelData), Is.EqualTo("de172702460e6927b7c26843ca116aeac807580a574f794e2a6d767e926bc91c"));
    Assert.That(new[] { _Float(file, 0, 0, 0, 0), _Float(file, 0, 0, 0, 1), _Float(file, 0, 0, 0, 2) }, Is.EqualTo(new[] { 1f, -1f, 1f }));
    Assert.That(new[] { _Float(file, 1, 2, 3, 0), _Float(file, 1, 2, 3, 1), _Float(file, 1, 2, 3, 2) }, Is.EqualTo(new[] { 0.25714284f, -0.5238095f, 1f }));

    Assert.That(AmiraMeshFile.ImageCount(file), Is.EqualTo(8));
    var page = AmiraMeshFile.ToRawImage(file, 7);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.RgbF32));
    var last = page.PixelData.AsSpan(((5 * 4) + 3) * 12, 12);
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(last), Is.EqualTo(-1f));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(last[4..]), Is.EqualTo(1f));
    Assert.That(BinaryPrimitives.ReadSingleLittleEndian(last[8..]), Is.EqualTo(1f));
  }

  [Test]
  public void Registry_DetectsBySignature() {
    Assert.That(FormatRegistry.DetectFromBytes(AmiraMeshSamples.TestScalar), Is.EqualTo(ImageFormat.AmiraMesh));
    Assert.That(FormatRegistry.DetectFromBytes(_Ascii("# Avizo BINARY-LITTLE-ENDIAN 2.1\n\ndefine Lattice 1 1 1\n")), Is.EqualTo(ImageFormat.AmiraMesh));
    Assert.That(FormatRegistry.DetectFromExtension(".am"), Is.EqualTo(ImageFormat.AmiraMesh));
  }

  [Test]
  public void ReadImageInfo_FromHeaderOnly() {
    var info = AmiraMeshFile.ReadImageInfo(AmiraMeshSamples.TestScalar.AsSpan(0, 300));
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount, info.Value.BitsPerPixel), Is.EqualTo((4, 6, 8, 32)));
  }

  // ---- hand-built vectors ----

  [Test]
  public void BigEndianBinary_SwapsEverySample() {
    var data = _Concat(
      _Ascii("# AmiraMesh BINARY 2.1\ndefine Lattice 2 1 1\nParameters {\n CoordType \"uniform\"\n}\nLattice { ushort Data } @1\n# Data section follows\n@1\n"),
      [0x01, 0x02, 0xFF, 0x00],
      _Ascii("\n"));

    var file = AmiraMeshReader.FromBytes(data);
    Assert.That(file.Encoding, Is.EqualTo(AmiraMeshEncoding.BinaryBigEndian));
    Assert.That(file.PixelData, Is.EqualTo(new byte[] { 0x02, 0x01, 0x00, 0xFF }), "held little-endian");
    var page = AmiraMeshFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 0x01, 0x02, 0xFF, 0x00 }), "Gray16 is big-endian");
  }

  [Test]
  public void Ascii_ShortSamplesParsedAndOffset() {
    var data = _Ascii("# AmiraMesh 3D ASCII 2.0\n\n\ndefine Lattice 2 2 1\n\nParameters {\n    BoundingBox 0 1 0 1 0 0,\n    CoordType \"uniform\"\n}\n\nLattice { short Data } @1\n\n# Data section follows\n@1\n-32768\n0\n1 \n32767\n");

    var file = AmiraMeshReader.FromBytes(data);
    Assert.That(file.DataType, Is.EqualTo(AmiraMeshDataType.Short));
    Assert.That(file.Encoding, Is.EqualTo(AmiraMeshEncoding.Ascii));
    var page = AmiraMeshFile.ToRawImage(file);
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 0x00, 0x00, 0x80, 0x00, 0x80, 0x01, 0xFF, 0xFF }));
  }

  [Test]
  public void HxZip_InflatesZlibSection() {
    byte[] samples = [10, 20, 30, 40, 50, 60];
    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
      zlib.Write(samples);

    var data = _Concat(
      _Ascii($"# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 3 2\nLattice {{ byte Data }} = @1(HxZip,{compressed.Length})\n@1\n"),
      compressed.ToArray(),
      _Ascii("\n"));

    var file = AmiraMeshReader.FromBytes(data);
    Assert.That((file.Width, file.Height, file.Depth), Is.EqualTo((3, 2, 1)), "a 2-D lattice is one slice");
    Assert.That(file.Compression, Is.EqualTo(AmiraMeshCompression.HxZip));
    Assert.That(file.PixelData, Is.EqualTo(samples));
    Assert.That(AmiraMeshFile.ToRawImage(file).Format, Is.EqualTo(PixelFormat.Gray8));
  }

  [Test]
  public void HxByteRle_KnownVector() {
    // 0x83: three literals; 0x04: repeat 9 four times; 0x00: an empty repeat ahds also tolerates.
    byte[] stream = [0x83, 1, 2, 3, 0x00, 7, 0x04, 9];
    var output = new byte[7];
    AmiraMeshByteRle.Decode(stream, output);
    Assert.That(output, Is.EqualTo(new byte[] { 1, 2, 3, 9, 9, 9, 9 }));

    var data = _Concat(
      _Ascii($"# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 7 1 1\nLattice {{ byte Labels }} @1(HxByteRLE,{stream.Length})\n# Data section follows\n@1\n"),
      stream);
    Assert.That(AmiraMeshReader.FromBytes(data).PixelData, Is.EqualTo(output));
  }

  [Test]
  public void HxByteRle_EncodeDecodeRoundTrip() {
    var random = new Random(714);
    var data = new byte[5000];
    for (var i = 0; i < data.Length; ++i)
      data[i] = random.Next(4) == 0 ? (byte)random.Next(256) : (byte)(i / 300);

    var encoded = AmiraMeshByteRle.Encode(data);
    Assert.That(encoded.Length, Is.LessThan(data.Length));
    var decoded = new byte[data.Length];
    AmiraMeshByteRle.Decode(encoded, decoded);
    Assert.That(decoded, Is.EqualTo(data));
  }

  [Test]
  public void HxByteRle_EncoderEndsOnARepeatCode() {
    // Bio-Formats locates the next slice two bytes past the last code, so a slice must not end on a literal.
    Assert.That(AmiraMeshByteRle.Encode([1, 2, 3]), Is.EqualTo(new byte[] { 0x82, 1, 2, 0x01, 3 }));
    Assert.That(AmiraMeshByteRle.Encode([7, 7, 7, 7]), Is.EqualTo(new byte[] { 0x04, 7 }));
  }

  [Test]
  public void HxByteRle_RefusesOverrunAndTruncation() {
    Assert.Throws<InvalidDataException>(() => AmiraMeshByteRle.Decode([0x05, 1], new byte[3]));
    Assert.Throws<InvalidDataException>(() => AmiraMeshByteRle.Decode([0x83, 1, 2], new byte[3]));
    Assert.Throws<InvalidDataException>(() => AmiraMeshByteRle.Decode([0x02, 1], new byte[3]));
  }

  [Test]
  public void Sections_AreFoundByLabelNotByOrder() {
    // @1 is a binary section that itself contains the bytes "\n@2\n"; the walker must step over it by length.
    var data = _Concat(
      _Ascii("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Other 6\ndefine Lattice 2 1 1\nOther { byte Junk } @1\nLattice { byte Data } @2\n# Data section follows\n@1\n"),
      _Ascii("\n@2\n\n"),
      [0xEE],
      _Ascii("\n@2\n"),
      [0x11, 0x22],
      _Ascii("\n"));

    Assert.That(AmiraMeshReader.FromBytes(data).PixelData, Is.EqualTo(new byte[] { 0x11, 0x22 }));
  }

  [Test]
  public void Materials_ColourTheLabelPalette() {
    var data = _Concat(
      _Ascii("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 3 1 1\nParameters {\n    Materials {\n        Exterior {\n        }\n        Inside {\n            Color 1 0 0\n        }\n        Spikes {\n            Id 5,\n            Color \"0 0.5 1\"\n        }\n    }\n    Content \"3x1x1 byte, uniform coordinates\",\n    CoordType \"uniform\"\n}\nLattice { byte Labels } @1\n# Data section follows\n@1\n"),
      [0, 1, 5],
      _Ascii("\n"));

    var file = AmiraMeshReader.FromBytes(data);
    Assert.That(file.Materials.Select(static m => (m.Name, m.Id)), Is.EqualTo(new[] { ("Exterior", 0), ("Inside", 1), ("Spikes", 5) }));
    var page = AmiraMeshFile.ToRawImage(file);
    Assert.That(page.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(page.PixelData, Is.EqualTo(new byte[] { 0, 1, 5 }));
    Assert.That(page.Palette!.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0 }), "no Color keeps the grey ramp");
    Assert.That(page.Palette!.AsSpan(3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
    Assert.That(page.Palette!.AsSpan(15, 3).ToArray(), Is.EqualTo(new byte[] { 0, 128, 255 }));
  }

  [Test]
  public void Volume_EachSliceIsAPage() {
    var samples = new byte[2 * 2 * 3];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (byte)(i * 10);

    var file = new AmiraMeshFile { Width = 2, Height = 2, Depth = 3, PixelData = samples };
    var back = AmiraMeshReader.FromBytes(AmiraMeshWriter.ToBytes(file));
    Assert.That(AmiraMeshFile.ImageCount(back), Is.EqualTo(3));
    Assert.That(AmiraMeshFile.ToRawImage(back, 2).PixelData, Is.EqualTo(new byte[] { 80, 90, 100, 110 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => AmiraMeshFile.ToRawImage(back, 3));
  }

  // ---- writer round trips: every type, every encoding, every compression ----

  private static IEnumerable<TestCaseData> _RoundTripCases() {
    foreach (var type in Enum.GetValues<AmiraMeshDataType>())
      foreach (var components in new[] { 1, 3 })
        foreach (var encoding in Enum.GetValues<AmiraMeshEncoding>())
          foreach (var compression in Enum.GetValues<AmiraMeshCompression>())
            if ((encoding != AmiraMeshEncoding.Ascii || compression == AmiraMeshCompression.None)
                && (compression != AmiraMeshCompression.HxByteRle || type == AmiraMeshDataType.Byte))
              yield return new TestCaseData(type, components, encoding, compression);
  }

  [TestCaseSource(nameof(_RoundTripCases))]
  public void RoundTrip_PreservesSamples(AmiraMeshDataType type, int components, AmiraMeshEncoding encoding, AmiraMeshCompression compression) {
    var size = type switch { AmiraMeshDataType.Byte => 1, AmiraMeshDataType.Short or AmiraMeshDataType.UShort => 2, AmiraMeshDataType.Double => 8, _ => 4 };
    var count = 5 * 4 * 3 * components;
    var samples = new byte[count * size];
    var random = new Random((int)type * 31 + components);
    for (var i = 0; i < count; ++i) {
      var span = samples.AsSpan(i * size, size);
      switch (type) {
        case AmiraMeshDataType.Float: BinaryPrimitives.WriteSingleLittleEndian(span, (float)(random.NextDouble() * 2000 - 1000)); break;
        case AmiraMeshDataType.Double: BinaryPrimitives.WriteDoubleLittleEndian(span, random.NextDouble() * 1e9 - 5e8); break;
        default: random.NextBytes(span); break;
      }
    }

    var original = new AmiraMeshFile {
      Width = 5, Height = 4, Depth = 3, DataType = type, Components = components,
      Encoding = encoding, Compression = compression, BoundingBox = [0, 1.5, -2, 2, 0, 9], PixelData = samples,
    };

    var back = AmiraMeshReader.FromBytes(AmiraMeshWriter.ToBytes(original));
    Assert.That((back.Width, back.Height, back.Depth, back.Components), Is.EqualTo((5, 4, 3, components)));
    Assert.That(back.DataType, Is.EqualTo(type));
    Assert.That(back.Encoding, Is.EqualTo(encoding));
    Assert.That(back.Compression, Is.EqualTo(compression));
    Assert.That(back.BoundingBox, Is.EqualTo(original.BoundingBox));
    Assert.That(back.PixelData, Is.EqualTo(samples));
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.Rgba64)]
  [TestCase(PixelFormat.GrayF32)]
  public void FromRawImage_KeepsFormatThroughFile(PixelFormat format) {
    var bytesPerPixel = format switch {
      PixelFormat.Gray8 => 1, PixelFormat.Gray16 => 2, PixelFormat.Rgb24 => 3, PixelFormat.Rgba32 => 4,
      PixelFormat.Rgb48 => 6, PixelFormat.Rgba64 => 8, _ => 4,
    };
    var pixels = new byte[3 * 2 * bytesPerPixel];
    new Random(7).NextBytes(pixels);
    if (format == PixelFormat.GrayF32)
      for (var i = 0; i < 6; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(pixels.AsSpan(i * 4), i * 0.25f - 0.5f);

    var image = new RawImage { Width = 3, Height = 2, Format = format, PixelData = pixels };
    var bytes = AmiraMeshWriter.ToBytes(AmiraMeshFile.FromRawImage(image));
    var page = AmiraMeshFile.ToRawImage(AmiraMeshReader.FromBytes(bytes));
    Assert.That(page.Format, Is.EqualTo(format));
    Assert.That(page.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void Writer_RefusesHxByteRleForWideSamples() {
    var file = new AmiraMeshFile { Width = 1, Height = 1, DataType = AmiraMeshDataType.UShort, Compression = AmiraMeshCompression.HxByteRle, PixelData = [1, 2] };
    Assert.Throws<ArgumentException>(() => AmiraMeshWriter.ToBytes(file));
  }

  [Test]
  public void Reader_DecodesHxByteRleOfWideSamplesBytewise() {
    byte[] stream = [0x84, 1, 2, 3, 4];
    var data = _Concat(
      _Ascii($"# AmiraMesh BINARY 2.1\ndefine Lattice 2 1 1\nLattice {{ ushort Data }} @1(HxByteRLE,{stream.Length})\n@1\n"),
      stream);
    Assert.That(AmiraMeshReader.FromBytes(data).PixelData, Is.EqualTo(new byte[] { 2, 1, 4, 3 }));
  }

  [Test]
  public void Writer_LabelsWithMaterialsRoundTrip() {
    var file = new AmiraMeshFile {
      Width = 2, Height = 1, FieldName = "Labels", Compression = AmiraMeshCompression.HxByteRle,
      Materials = [new("Exterior", 0), new("Bone", 1, 0.9f, 0.8f, 0.7f)], PixelData = [0, 1],
    };

    var back = AmiraMeshReader.FromBytes(AmiraMeshWriter.ToBytes(file));
    Assert.That(back.FieldName, Is.EqualTo("Labels"));
    Assert.That(back.Materials, Is.EqualTo(file.Materials));
  }

  // ---- refusals ----

  [Test]
  public void Refuses_ForeignData() {
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]));
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes(_Ascii("# AmiraMesh nonsense\n")));
  }

  [Test]
  public void Refuses_TruncatedData() {
    var bytes = AmiraMeshSamples.TestScalar;
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes(bytes[..^40]));
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes(bytes[..200]), "header without data section");
  }

  [TestCase("# AmiraMesh 3D BINARY 2.0\nnNodes 4\nnTetrahedra 1\nNodes { float[3] Coordinates } @1\n@1\n", "no 'Lattice'")]
  [TestCase("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1 <hxsurface>\nnVertices 3\nVertices { float[3] Vertices } @1\n@1\n", "hxsurface")]
  [TestCase("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 2 2 2\nParameters {\n CoordType \"rectilinear\"\n}\nLattice { byte Data } @1\nLattice { float Coordinates } @2\n@1\n", "rectilinear")]
  [TestCase("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 2 2 2\nLattice { complex Data } @1\n@1\n", "complex")]
  [TestCase("# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 2 2 2\nLattice { byte Data } @1(HxFoo,3)\n@1\n", "HxFoo")]
  public void Refuses_NonImageContentByName(string header, string name) {
    var data = _Concat(_Ascii(header), new byte[64]);
    var exception = Assert.Throws<NotSupportedException>(() => AmiraMeshReader.FromBytes(data));
    Assert.That(exception!.Message, Does.Contain(name));
  }

  [TestCase("")]
  [TestCase("(HxZip,8)")]
  [TestCase("(HxByteRLE,8)")]
  public void Refuses_AbsurdSizeBeforeAllocating(string compression) {
    var data = _Concat(
      _Ascii($"# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 1000 1000 100\nLattice {{ byte Data }} @1{compression}\n@1\n"),
      new byte[8]);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Catch(() => AmiraMeshReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  public void Refuses_AbsurdAsciiCountBeforeAllocating() {
    var data = _Ascii("# AmiraMesh ASCII 2.1\ndefine Lattice 3000 3000 1\nLattice { float Data } @1\n@1\n1 2 3\n");
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  public void Refuses_HxZipThatInflatesShort() {
    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
      zlib.Write(new byte[5]);

    var data = _Concat(
      _Ascii($"# AmiraMesh BINARY-LITTLE-ENDIAN 2.1\ndefine Lattice 3 2 1\nLattice {{ byte Data }} @1(HxZip,{compressed.Length})\n@1\n"),
      compressed.ToArray());
    Assert.Throws<InvalidDataException>(() => AmiraMeshReader.FromBytes(data));
  }
}
