using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.Fits;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Fits.Tests;

/// <summary>The FITS tiled image compression convention (ZIMAGE BINTABLE, fpack's <c>.fz</c>).</summary>
/// <remarks>
/// The fixtures are synthetic pictures (gen.py beside the impl notes made them with numpy): the
/// integer ones compressed by fpack 1.7.0 of CFITSIO 4.08, the floating-point ones by astropy 7's
/// CompImageHDU, because that fpack refuses to write dithered floats. Each expected hash is the
/// SHA-256 of what funpack (CFITSIO 4.08) decompresses the fixture to, as big-endian samples with
/// every NaN written as the bytes of numpy's NaN. One exception: for f32_hcomp funpack 4.08
/// returns scrambled values in the first tile (the one holding a NaN, up to 125 away from the
/// source picture, whose quantisation step is about 1), while astropy decodes it to within half a
/// step; the hash there is astropy's, which this decoder matches.
/// </remarks>
[TestFixture]
public sealed class TileCompressionTests {

  private static string _Fixture(string name)
    => Path.Combine(TestContext.CurrentContext.TestDirectory, "FitsFixtures", name + ".fz");

  [Test]
  [Category("Integration")]
  [TestCase("i16_rice", FitsCompressionAlgorithm.Rice, 16, "2b1a4f74722c500bdd14f1b322659eb86b387b313575617b3a2e8d82d7e61af4")]
  [TestCase("i16_rice_t16", FitsCompressionAlgorithm.Rice, 16, "2b1a4f74722c500bdd14f1b322659eb86b387b313575617b3a2e8d82d7e61af4")]
  [TestCase("i16_gzip1", FitsCompressionAlgorithm.Gzip1, 16, "2b1a4f74722c500bdd14f1b322659eb86b387b313575617b3a2e8d82d7e61af4")]
  [TestCase("i16_gzip2", FitsCompressionAlgorithm.Gzip2, 16, "2b1a4f74722c500bdd14f1b322659eb86b387b313575617b3a2e8d82d7e61af4")]
  [TestCase("i16_hcomp", FitsCompressionAlgorithm.Hcompress, 16, "2b1a4f74722c500bdd14f1b322659eb86b387b313575617b3a2e8d82d7e61af4")]
  [TestCase("i16_hcomp_s4", FitsCompressionAlgorithm.Hcompress, 16, "95a7e448a983178337db173fd30b42f35246929591bf4e36ac7350ebb639c5af")]
  [TestCase("i16neg_rice", FitsCompressionAlgorithm.Rice, 16, "60886cdbe9864b8324b4496636de6e50a046ee30cf29ff651d7062f36e9d561f")]
  [TestCase("i16neg_hcomp", FitsCompressionAlgorithm.Hcompress, 16, "60886cdbe9864b8324b4496636de6e50a046ee30cf29ff651d7062f36e9d561f")]
  [TestCase("u8_rice", FitsCompressionAlgorithm.Rice, 8, "17897cb768e2c8970da7ec80414eba5ffb2868b06336b9073b0a4519ba8502ce")]
  [TestCase("u8_gzip2", FitsCompressionAlgorithm.Gzip2, 8, "17897cb768e2c8970da7ec80414eba5ffb2868b06336b9073b0a4519ba8502ce")]
  [TestCase("u8_plio", FitsCompressionAlgorithm.Plio, 8, "17897cb768e2c8970da7ec80414eba5ffb2868b06336b9073b0a4519ba8502ce")]
  [TestCase("u8_hcomp", FitsCompressionAlgorithm.Hcompress, 8, "17897cb768e2c8970da7ec80414eba5ffb2868b06336b9073b0a4519ba8502ce")]
  [TestCase("i32_rice", FitsCompressionAlgorithm.Rice, 32, "bb610a85688ad299d297c5cee906aa8b0be2fd43b81fdd1066a6faf1fa962607")]
  [TestCase("i32_gzip2", FitsCompressionAlgorithm.Gzip2, 32, "bb610a85688ad299d297c5cee906aa8b0be2fd43b81fdd1066a6faf1fa962607")]
  [TestCase("i32_hcomp", FitsCompressionAlgorithm.Hcompress, 32, "bb610a85688ad299d297c5cee906aa8b0be2fd43b81fdd1066a6faf1fa962607")]
  [TestCase("i32_hcomp_s8", FitsCompressionAlgorithm.Hcompress, 32, "934751a837b8734c72fea8e0f7249d07af02766fb9fe3a3bb74f80be98c6c348")]
  [TestCase("u16_rice", FitsCompressionAlgorithm.Rice, 16, "c469fa55b5f18ad2c6dc61a59ff18120cd1c95ee8cae66fe03b6470b008fd727")]
  [TestCase("u16_plio", FitsCompressionAlgorithm.Plio, 16, "c469fa55b5f18ad2c6dc61a59ff18120cd1c95ee8cae66fe03b6470b008fd727")]
  [TestCase("mask_plio", FitsCompressionAlgorithm.Plio, 32, "1b09e71f8da08cdeecde82c351049494b05a1e50aab7b4b416168ccebf97f87d")]
  [TestCase("cube_rice", FitsCompressionAlgorithm.Rice, 16, "752aebf0420f45353a35d302e4eb651a0eb4637cede0a1c3d9506b45d5046951")]
  [TestCase("f32_rice_d1", FitsCompressionAlgorithm.Rice, -32, "4a6e3ec39673179fcda17850031e68920652eca83f73421d105586f1bb9ba393")]
  [TestCase("f32_rice_d2", FitsCompressionAlgorithm.Rice, -32, "949159f1a268b61c95cad10ed333e55af276c8e3cae384b5fe3a932ddc5b3bdf")]
  [TestCase("f32_gzip_nodither", FitsCompressionAlgorithm.Gzip1, -32, "da38d85bb847969ac20202eadf89d5e6f8a00569754572d98e4e6c25bfd504e3")]
  [TestCase("f32_gzip_lossless", FitsCompressionAlgorithm.Gzip1, -32, "6aab3f04a8a858fa2dbc61d8cd6fbd0c544fd93924529b221e5d215276e4f0a7")]
  [TestCase("f32_hcomp", FitsCompressionAlgorithm.Hcompress, -32, "7a6155cd00d53d33bf665570490a32926a33148063af1d1180d59f888e2538ca")]
  [TestCase("f64_rice", FitsCompressionAlgorithm.Rice, -64, "c1bcfb65a26936a205ac955a7c7121d412aceb9715280c01ca67c7a98cbf2e95")]
  [TestCase("f64_gzip2_lossless", FitsCompressionAlgorithm.Gzip2, -64, "e9136a987fa7ff052c2d7a2bbc39eaa5ba799dd05233200234dc2ac1bb3afaac")]
  public void Fixture_DecodesAsFunpackDoes(string name, FitsCompressionAlgorithm algorithm, int bitpix, string sha256) {
    var file = FitsReader.FromFile(new FileInfo(_Fixture(name)));

    Assert.That(file.Compression, Is.Not.Null);
    Assert.That(file.Compression!.Algorithm, Is.EqualTo(algorithm));
    Assert.That((int)file.Bitpix, Is.EqualTo(bitpix));
    Assert.That(_Hash(file.PixelData, file.Bitpix), Is.EqualTo(sha256));
  }

  [Test]
  [Category("Integration")]
  public void Fixture_HeaderIsRestored() {
    var file = FitsReader.FromFile(new FileInfo(_Fixture("i16_rice_t16")));

    Assert.That(file.Width, Is.EqualTo(53));
    Assert.That(file.Height, Is.EqualTo(37));
    Assert.That(file.Compression!.TileWidth, Is.EqualTo(16));
    Assert.That(file.Compression.TileHeight, Is.EqualTo(16));
    Assert.That(file.Keywords.Single(k => k.Name == "OBJECT").Value, Is.EqualTo("synthetic"));
    Assert.That(file.Keywords.Any(k => k.Name.StartsWith('Z') || k.Name.StartsWith("TFORM", StringComparison.Ordinal)), Is.False);
    Assert.That(file.Keywords.Any(k => k.Name == "EXTNAME"), Is.False);
  }

  [Test]
  [Category("Integration")]
  public void Fixture_ColourCubeKeepsItsPlanes() {
    var file = FitsReader.FromFile(new FileInfo(_Fixture("cube_rice")));

    Assert.That(file.Channels, Is.EqualTo(3));
    Assert.That(FitsFile.ToRawImage(file).Format, Is.EqualTo(PixelFormat.Rgb48));
  }

  [Test]
  [Category("Integration")]
  public void Document_ExposesTheCompressedImageAndKeepsTheTable() {
    var bytes = File.ReadAllBytes(_Fixture("i16_hcomp"));
    var document = FitsDocumentReader.FromSpan(bytes);

    Assert.That(FitsDocumentFile.ImageCount(document), Is.EqualTo(1));
    Assert.That(document.Hdus[1].IsCompressedImage, Is.True);
    var plane = FitsDocumentFile.ToRawImage(document, 0);
    var direct = FitsFile.ToRawImage(FitsReader.FromBytes(bytes));
    Assert.That(plane.PixelData, Is.EqualTo(direct.PixelData));

    // Writing the document back keeps the BINTABLE and with it the compression.
    var again = FitsDocumentReader.FromSpan(FitsDocumentWriter.ToBytes(document));
    Assert.That(again.Hdus[1].IsCompressedImage, Is.True);
    Assert.That(FitsDocumentFile.ToRawImage(again, 0).PixelData, Is.EqualTo(direct.PixelData));
  }

  [TestCase(FitsCompressionAlgorithm.Rice, FitsBitpix.Int16)]
  [TestCase(FitsCompressionAlgorithm.Rice, FitsBitpix.UInt8)]
  [TestCase(FitsCompressionAlgorithm.Rice, FitsBitpix.Int32)]
  [TestCase(FitsCompressionAlgorithm.Gzip1, FitsBitpix.Int16)]
  [TestCase(FitsCompressionAlgorithm.Gzip2, FitsBitpix.Int32)]
  [TestCase(FitsCompressionAlgorithm.Gzip1, FitsBitpix.Float32)]
  [TestCase(FitsCompressionAlgorithm.Gzip2, FitsBitpix.Float64)]
  [TestCase(FitsCompressionAlgorithm.Hcompress, FitsBitpix.Int16)]
  [TestCase(FitsCompressionAlgorithm.Hcompress, FitsBitpix.UInt8)]
  [TestCase(FitsCompressionAlgorithm.Hcompress, FitsBitpix.Int32)]
  [TestCase(FitsCompressionAlgorithm.Plio, FitsBitpix.UInt8)]
  [TestCase(FitsCompressionAlgorithm.Plio, FitsBitpix.Int32)]
  [Category("Unit")]
  public void Writer_RoundTripsLosslessly(FitsCompressionAlgorithm algorithm, FitsBitpix bitpix) {
    var original = _Synthetic(29, 23, bitpix, nonNegative: algorithm == FitsCompressionAlgorithm.Plio);
    var compressed = original with { Compression = new FitsCompression(algorithm) { TileWidth = 10, TileHeight = algorithm == FitsCompressionAlgorithm.Hcompress ? 8 : 3 } };

    var bytes = FitsWriter.ToBytes(compressed);
    var back = FitsReader.FromBytes(bytes);

    Assert.That(Encoding.ASCII.GetString(bytes, 0, 6), Is.EqualTo("SIMPLE"));
    Assert.That(back.Compression!.Algorithm, Is.EqualTo(algorithm));
    Assert.That(back.Width, Is.EqualTo(29));
    Assert.That(back.Height, Is.EqualTo(23));
    Assert.That(back.Bitpix, Is.EqualTo(bitpix));
    Assert.That(back.PixelData, Is.EqualTo(original.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Writer_Unsigned16BitPlioIsOffsetLikeCfitsio() {
    var image = new RawImage { Width = 8, Height = 4, Format = PixelFormat.Gray16, PixelData = Enumerable.Range(0, 64).Select(i => (byte)(i * 37)).ToArray() };
    var file = FitsFile.FromRawImage(image) with { Compression = new FitsCompression(FitsCompressionAlgorithm.Plio) };

    var back = FitsReader.FromBytes(FitsWriter.ToBytes(file));

    Assert.That(back.PixelData, Is.EqualTo(file.PixelData));
    Assert.That(FitsFile.ToRawImage(back).PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Writer_StringKeywordsAreQuotedAgain() {
    var file = FitsReader.FromFile(new FileInfo(_Fixture("i16_rice")));
    var back = FitsReader.FromBytes(FitsWriter.ToBytes(file));

    Assert.That(back.Keywords.Single(k => k.Name == "OBSERVER").Value, Is.EqualTo("O'Hara"));
    Assert.That(back.PixelData, Is.EqualTo(file.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void Writer_RiceMatchesFpackByteForByte() {
    // RICE_1 is deterministic, so coding the decoded tiles again must give fpack's heap exactly.
    var original = File.ReadAllBytes(_Fixture("i16_rice_t16"));
    var file = FitsReader.FromBytes(original);

    var written = FitsWriter.ToBytes(file);

    Assert.That(_Heap(written), Is.EqualTo(_Heap(original)));
  }

  [TestCase("i16_hcomp")]
  [TestCase("i32_hcomp")]
  [TestCase("u8_plio")]
  [TestCase("mask_plio")]
  [TestCase("u16_plio")]
  [Category("Unit")]
  public void Writer_HcompressAndPlioMatchFpackByteForByte(string name) {
    var original = File.ReadAllBytes(_Fixture(name));
    var file = FitsReader.FromBytes(original);

    var written = FitsWriter.ToBytes(file);

    Assert.That(_Heap(written), Is.EqualTo(_Heap(original)));
  }

  [Test]
  [Category("Unit")]
  public void Writer_LossyOrQuantisedRequestsAreRefused() {
    var floats = _Synthetic(8, 8, FitsBitpix.Float32, nonNegative: false);
    Assert.Throws<NotSupportedException>(() => FitsWriter.ToBytes(floats with { Compression = new FitsCompression(FitsCompressionAlgorithm.Rice) }));

    var ints = _Synthetic(8, 8, FitsBitpix.Int16, nonNegative: false);
    Assert.Throws<NotSupportedException>(() => FitsWriter.ToBytes(ints with { Compression = new FitsCompression(FitsCompressionAlgorithm.Hcompress) { HcompressScale = 2 } }));
    Assert.Throws<NotSupportedException>(() => FitsWriter.ToBytes(ints with { Compression = new FitsCompression(FitsCompressionAlgorithm.NoCompress) }));
    Assert.Throws<NotSupportedException>(() => FitsWriter.ToBytes(ints with { Compression = new FitsCompression(FitsCompressionAlgorithm.Plio) }));
  }

  [Test]
  [Category("Unit")]
  public void PlainWriterStaysTheDefault() {
    var file = FitsFile.FromRawImage(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Gray8, PixelData = new byte[16] });

    Assert.That(file.Compression, Is.Null);
    var bytes = FitsWriter.ToBytes(file);
    Assert.That(Encoding.ASCII.GetString(bytes).Contains("ZIMAGE"), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void DitherSequence_MatchesTheConvention() {
    // Park-Miller from seed 1: the first value is 16807 / (2^31 - 1); the generator itself checks
    // the convention's control value, the 10000th seed 1043618065.
    Assert.That(FitsDither.Values.Length, Is.EqualTo(10000));
    Assert.That(FitsDither.Values[0], Is.EqualTo((float)(16807.0 / 2147483647.0)));
    Assert.That(FitsDither.Values[1], Is.EqualTo((float)(282475249.0 / 2147483647.0)));
  }

  [Test]
  [Category("Unit")]
  public void Rice_KnownVectors() {
    // An all-equal block is the 'zero split' code: the first pixel raw, then FS code 0 (3 bits for bytes).
    Assert.That(FitsRiceCodec.Encode([7, 7, 7, 7], 32, 1), Is.EqualTo(new byte[] { 7, 0 }));
    var decoded = new long[4];
    FitsRiceCodec.Decode([7, 0], decoded, 32, 1);
    Assert.That(decoded, Is.EqualTo(new long[] { 7, 7, 7, 7 }));

    long[] ramp = [-5, -3, -1, 1, 3, 5000, -32768, 32767];
    var packed = FitsRiceCodec.Encode(ramp, 4, 2);
    var back = new long[ramp.Length];
    FitsRiceCodec.Decode(packed, back, 4, 2);
    Assert.That(back, Is.EqualTo(ramp));
  }

  [Test]
  [Category("Unit")]
  public void Plio_KnownVectors() {
    long[] pixels = [0, 0, 0, 5, 5, 5, 5, 0, 9, 70000, 70000, 0];
    var list = FitsPlioCodec.Encode(pixels);
    Assert.That(list[..3], Is.EqualTo(new short[] { 0, 7, -100 }));
    Assert.That(list[3], Is.EqualTo(list.Length));
    var back = new long[pixels.Length];
    FitsPlioCodec.Decode(list, back);
    Assert.That(back, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = File.ReadAllBytes(_Fixture("i16_rice"));
    var cut = bytes[..(bytes.Length - 2880 - 1000)];

    Assert.Throws<InvalidDataException>(() => FitsReader.FromBytes(cut));
  }

  [Test]
  [Category("Unit")]
  public void CorruptTile_IsRefused() {
    var bytes = File.ReadAllBytes(_Fixture("i16_hcomp"));
    var heap = _HeapOffset(bytes);
    bytes[heap] ^= 0xFF; // the DD 99 magic of the first tile

    Assert.Throws<InvalidDataException>(() => FitsReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdImageSize_IsRefusedBeforeAllocating() {
    var bytes = File.ReadAllBytes(_Fixture("i16_hcomp"));
    var text = Encoding.ASCII.GetString(bytes);
    // One 53x37 tile; claiming a 2^30 x 37 image needs millions of tiles the table has not got.
    var at = text.IndexOf("ZNAXIS1 =", StringComparison.Ordinal);
    Encoding.ASCII.GetBytes("ZNAXIS1 =           1073741824").CopyTo(bytes, at);

    Assert.Throws<InvalidDataException>(() => FitsReader.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void RandomBitFlips_NeverHangOrEscapeAsUnexpectedExceptions() {
    var original = File.ReadAllBytes(_Fixture("f32_rice_d2"));
    var random = new Random(704);
    for (var i = 0; i < 300; ++i) {
      var bytes = (byte[])original.Clone();
      bytes[random.Next(bytes.Length)] ^= (byte)(1 << random.Next(8));
      try {
        FitsReader.FromBytes(bytes);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or InvalidOperationException or OverflowException) {
      }
    }
  }

  [Test]
  [Category("Integration")]
  public void Writer_OutputIsReadByFunpack() {
    var file = _Synthetic(31, 17, FitsBitpix.Int16, nonNegative: false);
    var directory = Path.Combine(Path.GetTempPath(), "fits-funpack-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      foreach (var algorithm in new[] { FitsCompressionAlgorithm.Rice, FitsCompressionAlgorithm.Gzip1, FitsCompressionAlgorithm.Gzip2, FitsCompressionAlgorithm.Hcompress }) {
        var source = Path.Combine(directory, algorithm + ".fz");
        var target = Path.Combine(directory, algorithm + ".fits");
        File.WriteAllBytes(source, FitsWriter.ToBytes(file with { Compression = new FitsCompression(algorithm) { TileHeight = 5 } }));
        using var funpack = ExternalTool.StartOrIgnore("funpack", $"-O \"{target}\" \"{source}\"");
        funpack.WaitForExit();
        Assert.That(funpack.ExitCode, Is.Zero, funpack.StandardError.ReadToEnd());
        var plain = FitsReader.FromFile(new FileInfo(target));
        Assert.That(plain.Compression, Is.Null);
        Assert.That(plain.PixelData, Is.EqualTo(file.PixelData), algorithm.ToString());
      }
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private static FitsFile _Synthetic(int width, int height, FitsBitpix bitpix, bool nonNegative) {
    var random = new Random(width * 31 + height);
    var bytesPerSample = Math.Abs((int)bitpix) / 8;
    var data = new byte[width * height * bytesPerSample];
    for (var i = 0; i < width * height; ++i) {
      var smooth = 500 * Math.Sin(i % width / 3.0) + random.Next(-40, 40);
      var span = data.AsSpan(i * bytesPerSample);
      switch (bitpix) {
        case FitsBitpix.UInt8: span[0] = (byte)(128 + smooth / 5); break;
        case FitsBitpix.Int16: BinaryPrimitives.WriteInt16BigEndian(span, (short)(nonNegative ? Math.Abs(smooth) : smooth * 30)); break;
        case FitsBitpix.Int32: BinaryPrimitives.WriteInt32BigEndian(span, (int)(nonNegative ? Math.Abs(smooth) * 1000 : smooth * 1_000_000)); break;
        case FitsBitpix.Float32: BinaryPrimitives.WriteSingleBigEndian(span, (float)(smooth / 7)); break;
        default: BinaryPrimitives.WriteDoubleBigEndian(span, smooth / 7); break;
      }
    }

    return new FitsFile { Width = width, Height = height, Channels = 1, Bitpix = bitpix, Keywords = [], PixelData = data };
  }

  /// <summary>SHA-256 of the samples with every NaN replaced by numpy's NaN, so the bit pattern of a null does not matter.</summary>
  private static string _Hash(byte[] data, FitsBitpix bitpix) {
    var copy = (byte[])data.Clone();
    if (bitpix == FitsBitpix.Float32)
      for (var i = 0; i + 4 <= copy.Length; i += 4) {
        if (float.IsNaN(BinaryPrimitives.ReadSingleBigEndian(copy.AsSpan(i))))
          BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(i), 0x7FC00000);
      }
    else if (bitpix == FitsBitpix.Float64)
      for (var i = 0; i + 8 <= copy.Length; i += 8) {
        if (double.IsNaN(BinaryPrimitives.ReadDoubleBigEndian(copy.AsSpan(i))))
          BinaryPrimitives.WriteUInt64BigEndian(copy.AsSpan(i), 0x7FF8000000000000);
      }
    return Convert.ToHexString(SHA256.HashData(copy)).ToLowerInvariant();
  }

  /// <summary>The heap of the compressed table: the compressed tiles in order.</summary>
  private static byte[] _Heap(byte[] file) {
    var start = _HeapOffset(file);
    var text = Encoding.ASCII.GetString(file);
    var pcount = int.Parse(text.Substring(text.IndexOf("PCOUNT  =", StringComparison.Ordinal) + 10, 20).Trim());
    return file[start..(start + pcount)];
  }

  private static int _HeapOffset(byte[] file) {
    var text = Encoding.ASCII.GetString(file);
    var table = text.IndexOf("XTENSION= 'BINTABLE'", StringComparison.Ordinal);
    var end = table;
    while (!text.Substring(end, 80).StartsWith("END     ", StringComparison.Ordinal))
      end += 80;
    var dataStart = (end / 2880 + 1) * 2880;
    int Value(string key) => int.Parse(text.Substring(text.IndexOf(key, table, StringComparison.Ordinal) + 10, 20).Trim());
    return dataStart + Value("NAXIS1  =") * Value("NAXIS2  =");
  }
}
