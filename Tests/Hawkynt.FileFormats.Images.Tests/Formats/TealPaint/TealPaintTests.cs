using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TealPaint.Tests;

[TestFixture]
[Category("Unit")]
public sealed class TealPaintTests {

  internal static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "TealPaintFixtures", name));

  internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

  /// <summary>Databases TealPoint's paintlib wrote, and what paintlib's own export shows of each picture
  /// (Tools/parity/tealpaint/expected.py; a one-tile export cropped to the size its name states).</summary>
  private static readonly (string File, int Image, int Width, int Height, string Pixels)[] _Paintlib = [
    ("d1.pdb", 0, 75, 41, "abb8a72ecdb94e8b039880b2fbe22db9667e676fbfbd82e43695f2ba1866f11d"),
    ("d2.pdb", 0, 75, 41, "86974d1cc1be9fb6d4c5d53dbd62c13e50d437d70a810f159d7dcb26856628ca"),
    ("d4.pdb", 0, 75, 41, "754a22a378b23d2beb67ffcec029127a6fe831245a2b7e5d98f2b07540b26fc3"),
    ("d8.pdb", 0, 75, 41, "ff1f7413f77685733324c0a727982356fbbcca3927199bd9af4c56e7cea09933"),
    ("d16.pdb", 0, 75, 41, "a4dbdc429abcdc9426a2ff9e65afd0c1ca393e7d8e9a2e409cbe2a37e4f60b94"),
    ("tiles8.pdb", 0, 330, 170, "b0137bdc51807d7e89e2ed617ad79a3edcafa2bc5df1e2b2850680b8287f8c0f"),
    ("two.pdb", 0, 17, 9, "18c4199eee043f3be5003524315dcc72d4de16e13c53de56b0cb93c3dd8f1012"),
    ("two.pdb", 1, 75, 41, "86974d1cc1be9fb6d4c5d53dbd62c13e50d437d70a810f159d7dcb26856628ca"),
  ];

  private static IEnumerable<TestCaseData> Paintlib()
    => _Paintlib.Select(static c => new TestCaseData(c.File, c.Image, c.Width, c.Height, c.Pixels).SetName($"PaintlibDatabase_DecodesAsPaintlibExportsIt_{c.File}_{c.Image}"));

  [TestCaseSource(nameof(Paintlib))]
  public void PaintlibDatabase_DecodesAsPaintlibExportsIt(string name, int index, int width, int height, string pixels) {
    var file = TealPaintReader.FromBytes(Fixture(name));

    var image = TealPaintFile.ToRawImage(file, index);

    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, PixelFormat.Rgb24)));
    Assert.That(Hash(image.PixelData), Is.EqualTo(pixels));
  }

  [Test]
  public void PaintlibDatabases_WriteBackByteForByte() {
    foreach (var name in _Paintlib.Select(static c => c.File).Distinct()) {
      var data = Fixture(name);
      Assert.That(TealPaintWriter.ToBytes(TealPaintReader.FromBytes(data)), Is.EqualTo(data), name);
    }
  }

  [Test]
  public void TwoPictures_AreTwoPages_InRecordOrder_WithTheirTitles() {
    var file = TealPaintReader.FromBytes(Fixture("two.pdb"));

    Assert.That(TealPaintFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(file.Images.Select(static i => (i.Title, i.Depth)), Is.EqualTo(new[] { ("first", 4), ("second", 2) }));
    Assert.That(TealPaintFile.ReadImageInfo(Fixture("two.pdb")), Is.EqualTo(new ImageInfo(17, 9, 4, "Indexed", "RLE", 2)));
  }

  /// <summary>A picture whose every pixel is a colour of the given depth, at odd sizes; ten tiles at the largest.</summary>
  internal static RawImage Representable(int depth, int width, int height) {
    var colors = depth switch {
      1 => new[] { 0xFFFFFF, 0 },
      2 => TealPaintPalette.Remap2.Select(_Color).ToArray(),
      4 => TealPaintPalette.Remap4.Select(_Color).ToArray(),
      8 => Enumerable.Range(0, 230).Select(static i => _Color((byte)i)).ToArray(),
      _ => Enumerable.Range(0, 4096).Select(static i => ((i * 37 & 0x1F) << 19) | ((i * 11 & 0x3F) << 10) | ((i * 5 & 0x1F) << 3)).ToArray(),
    };
    var pixels = new byte[width * height * 3];
    for (var p = 0; p < width * height; ++p) {
      var c = colors[(p * 7 + p / width * 3) % colors.Length];
      (pixels[p * 3], pixels[p * 3 + 1], pixels[p * 3 + 2]) = ((byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static int _Color(byte index) => (TealPaintPalette.Rgb[index * 3] << 16) | (TealPaintPalette.Rgb[index * 3 + 1] << 8) | TealPaintPalette.Rgb[index * 3 + 2];

  [TestCase(1, 75, 41)]
  [TestCase(2, 160, 160)]
  [TestCase(4, 161, 3)]
  [TestCase(8, 330, 170)]
  [TestCase(16, 401, 333)]
  public void RepresentablePicture_SurvivesWriteAndRead_AtTheSmallestDepth(int depth, int width, int height) {
    var picture = Representable(depth, width, height);

    var file = TealPaintFile.FromRawImage(picture);
    var back = TealPaintFile.ToRawImage(TealPaintReader.FromBytes(TealPaintWriter.ToBytes(file)));

    Assert.Multiple(() => {
      Assert.That(file.Images.Single().Depth, Is.EqualTo(depth));
      Assert.That(file.Records, Has.Count.EqualTo(((width + 159) / 160) * ((height + 159) / 160)));
      Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  [Test]
  public void TransparentPixels_AreWrittenAsWhite() {
    var picture = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Rgba32, PixelData = [0, 0, 0, 0, 0, 0, 0, 255] };

    var back = TealPaintFile.ToRawImage(TealPaintFile.FromRawImage(picture));

    Assert.That(back.PixelData, Is.EqualTo(new byte[] { 255, 255, 255, 0, 0, 0 }));
  }

  [Test]
  public void Rle_RoundTripsRunsLiteralsAndLongPackets() {
    var data = new byte[1000];
    for (var i = 0; i < data.Length; ++i)
      data[i] = i < 300 ? (byte)7 : i < 600 ? (byte)(i * 13) : (byte)(i / 50);

    var packed = TealPaintCodec.Compress(data);

    Assert.That(TealPaintCodec.Expand(packed, data.Length), Is.EqualTo(data));
    Assert.That(packed.Length, Is.LessThan(data.Length));
  }

  [Test]
  public void Rle_PacketMeaning_IsOddRepeatsEvenCopies() {
    // 0x05: 1 + 2 = 3 copies of 0xAB; 0x02: 1 + 1 = 2 literal bytes.
    Assert.That(TealPaintCodec.Expand([0x05, 0xAB, 0x02, 0x01, 0x02], 5), Is.EqualTo(new byte[] { 0xAB, 0xAB, 0xAB, 0x01, 0x02 }));
  }

  /// <summary>Changes one big-endian field of the first record of a fixture.</summary>
  private static byte[] _Patched(string name, Action<byte[], int> patch) {
    var data = Fixture(name);
    var record = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(78));
    patch(data, record);
    return data;
  }

  private static IEnumerable<TestCaseData> Malformed() {
    TestCaseData Case(string name, byte[] data) => new TestCaseData(data).SetName("Read_Refuses_" + name);
    var good = Fixture("two.pdb");
    var wrongCreator = good.ToArray(); wrongCreator[64] = (byte)'X';
    yield return Case("WrongCreator", wrongCreator);
    yield return Case("Header", good[..70]);
    var reversed = good.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(reversed.AsSpan(86), BinaryPrimitives.ReadUInt32BigEndian(good.AsSpan(78)) - 1);
    yield return Case("OffsetsOutOfOrder", reversed);
    var past = good.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(past.AsSpan(86), (uint)good.Length + 10);
    yield return Case("OffsetPastTheEnd", past);
    yield return Case("Depth3", _Patched("d8.pdb", static (d, r) => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(r + 26), 3)));
    yield return Case("Compression2", _Patched("d8.pdb", static (d, r) => d[r + 21] = 2));
    yield return Case("BodyPastTheRecord", _Patched("d16.pdb", static (d, r) => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(r + 12), 0x7FFFFF)));
    yield return Case("RawBodyShort", _Patched("d16.pdb", static (d, r) => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(r + 12), 1000)));
    yield return Case("RleStreamShort", _Patched("d8.pdb", static (d, r) => BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(r + 12), 40)));
    yield return Case("RleRecordFarLargerThanItsBody", _Patched("d8.pdb", static (d, r) => {
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(r + 22), 32767);
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(r + 24), 32767);
    }));
    yield return Case("RecordWiderThanTheWriterAllows", _Patched("d16.pdb", static (d, r) => BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(r + 22), 40000)));
    var tiles = Fixture("tiles8.pdb");
    var missing = new byte[tiles.Length];
    tiles.CopyTo(missing, 0);
    BinaryPrimitives.WriteUInt16BigEndian(missing.AsSpan(76), 5);
    yield return Case("MissingTile", missing);
  }

  [TestCaseSource(nameof(Malformed))]
  public void Read_Refuses(byte[] data) {
    Assert.Throws<InvalidDataException>(() => TealPaintFile.ToRawImage(TealPaintReader.FromBytes(data)));
  }

  [Test]
  public void Registry_DetectsReadsAndWritesTealPaint() {
    var data = Fixture("two.pdb");

    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.TealPaint));
      Assert.That(FormatRegistry.SupportedWriteFormats.Select(static e => e.Format), Does.Contain(ImageFormat.TealPaint));
      Assert.That(FormatRegistry.Read(data)!.Width, Is.EqualTo(17));
    });
  }

  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  [TestCase(ImageFormat.Jpeg)]
  public void OtherContentNamedPdb_IsNotTealPaint(ImageFormat format) {
    var data = FormatRegistry.Write(Representable(8, 90, 70), format)!;

    Assert.That(FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(ImageFormat.TealPaint));
    Assert.That(TealPaintFile.ReadImageInfo(data), Is.Null);
  }
}
