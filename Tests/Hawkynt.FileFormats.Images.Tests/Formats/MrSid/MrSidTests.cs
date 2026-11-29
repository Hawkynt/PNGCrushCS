using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.MrSid.Tests;

/// <summary>Header, metadata and georeferencing of MrSID files, and the refusal to decode their pixels.</summary>
/// <remarks>
/// The two fixtures are GDAL's own MrSID test files. Every expectation marked as GDAL's is what GDAL's
/// <c>autotest/gdrivers/mrsid.py</c> asserts for them with the MrSID Decode SDK linked in, so these hold the reader to
/// the vendor decoder's answers without running it. The synthetic generation 4 file is built from the layout recorded
/// in <c>SPEC.md</c>, which was read off a GeoExpress 10 file; <see cref="DecodesTheCorpus"/> checks that file itself.
/// </remarks>
[TestFixture]
public sealed class MrSidTests {

  private static readonly double[] _GdalMercatorGeoTransform = [-15436.385771224039, 60.0, 0.0, 3321987.8617962394, 0.0, -60.0];

  /// <summary>GDAL's expected coordinate system for <c>mercator_new.sid</c> (test_mrsid_4).</summary>
  private const string _GDAL_MERCATOR_NEW_WKT = """
    PROJCS["MER         E000",
        GEOGCS["NAD27",
            DATUM["North_American_Datum_1927",
                SPHEROID["Clarke 1866",6378206.4,294.9786982138982,
                    AUTHORITY["EPSG","7008"]],
                AUTHORITY["EPSG","6267"]],
            PRIMEM["Greenwich",0],
            UNIT["degree",0.0174532925199433],
            AUTHORITY["EPSG","4267"]],
        PROJECTION["Mercator_1SP"],
        PARAMETER["latitude_of_origin",33.76446202777777],
        PARAMETER["central_meridian",-117.4745428888889],
        PARAMETER["scale_factor",1],
        PARAMETER["false_easting",0],
        PARAMETER["false_northing",0],
        UNIT["metre",1,
            AUTHORITY["EPSG","9001"]]]
    """;

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "MrSid", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [Test]
  [Category("Unit")]
  public void Mg2_HeaderAgreesWithGdal() {
    var file = MrSidReader.FromBytes(_Fixture("mercator.sid"));
    Assert.Multiple(() => {
      Assert.That(file.Generation, Is.EqualTo(MrSidGeneration.Mg2));
      Assert.That((file.Width, file.Height, file.BandCount), Is.EqualTo((515, 515, 1)));
      Assert.That(file.LevelCount, Is.EqualTo(4), "GDAL reports four overviews (test_mrsid_3)");
      Assert.That(file.BitsPerSample, Is.EqualTo(8));
      Assert.That(file.TileCount, Is.EqualTo(1));
      Assert.That(file.HasUnreadMetadata, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void Mg2_GeoTransformAgreesWithGdal()
    => Assert.That(MrSidReader.FromBytes(_Fixture("mercator.sid")).Georeference!.Value.ToGeoTransform(),
      Is.EqualTo(_GdalMercatorGeoTransform).Within(1e-9));

  [Test]
  [Category("Unit")]
  public void Mg2_MetadataRecordsAreRead() {
    var file = MrSidReader.FromBytes(_Fixture("mercator.sid"));
    Assert.Multiple(() => {
      Assert.That(file.Metadata, Has.Count.EqualTo(48));
      // GDAL's coordinate system for this file is named after this citation (test_mrsid_1).
      Assert.That(file.Find("GEOTIFF_NUM::1026::GTCitationGeoKey")!.Strings, Is.EqualTo(new[] { "MER         E000|" }));
      Assert.That(file.Find("GEOTIFF_NUM::2048::GeographicTypeGeoKey")!.Numbers, Is.EqualTo(new[] { 4267.0 }));
      Assert.That(file.Find("IMAGE::NO_DATA_VALUE")!.Numbers, Is.EqualTo(new[] { 0.0, 0.0, 0.0 }));
      Assert.That(file.Find("IMAGE::TARGET_COMPRESSION_RATIO")!.Numbers[0], Is.EqualTo(15.0).Within(1e-5));
      Assert.That(file.Find("IMAGE::COMPRESSION_NLEV")!.Numbers, Is.EqualTo(new[] { 4.0 }));
      Assert.That(file.Find("IMAGE::COMPRESSION_VERSION")!.Numbers, Is.EqualTo(new[] { 1.0, 4.0, 1.0 }));
      Assert.That(file.Find("IMAGE::CREATION_DATE")!.Strings[0], Does.StartWith("Fri May 02 08:26:46 2003"));
      Assert.That(file.Metadata[^1].Key, Is.EqualTo("IMAGE::EOM"));
    });
  }

  [Test]
  [Category("Unit")]
  public void Mg3_HeaderGeoTransformAndCoordinateSystemAgreeWithGdal() {
    var file = MrSidReader.FromBytes(_Fixture("mercator_new.sid"));
    static string Squeeze(string text) => string.Concat(text.Where(static c => !char.IsWhiteSpace(c)));
    Assert.Multiple(() => {
      Assert.That(file.Generation, Is.EqualTo(MrSidGeneration.Mg3));
      Assert.That((file.Width, file.Height, file.BandCount, file.BitsPerSample), Is.EqualTo((515, 515, 1, 8)));
      Assert.That(file.LevelCount, Is.EqualTo(5));
      Assert.That(file.TileCount, Is.Null);
      Assert.That(file.Georeference!.Value.ToGeoTransform(), Is.EqualTo(_GdalMercatorGeoTransform).Within(1e-9));
      Assert.That(Squeeze(file.Wkt!), Is.EqualTo(Squeeze(_GDAL_MERCATOR_NEW_WKT)));
      Assert.That(file.Find("IMAGE::DYNAMIC_RANGE_WINDOW")!.Numbers, Is.EqualTo(new[] { 256.0 }));
      Assert.That(file.Metadata[^1].Key, Is.EqualTo("IMAGE::EOM"));
    });
  }

  [TestCase("mercator.sid", "MrSID MG2 wavelet")]
  [TestCase("mercator_new.sid", "MrSID MG3 wavelet")]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithTheFullRead(string name, string compression) {
    var data = _Fixture(name);
    var info = MrSidFile.ReadImageInfo(data.AsSpan(0, 64));
    var file = MrSidReader.FromBytes(data);
    Assert.That(info, Is.EqualTo(new ImageInfo(file.Width, file.Height, file.BandCount * file.BitsPerSample, "Grey", compression)));
  }

  /// <summary>
  /// <c>mercator.sid</c> decoded at full size and at its overviews. GDAL's statistics with the Decode SDK linked in
  /// (test_mrsid_2/3) are matched: full size 0, 255, 103.319, 55.153; overview 2, which GDAL takes its approximate
  /// statistics from, 2, 243, 103.131, 43.978; overview 3, asserted there to 10⁻⁴, 11, 230, 103.42607897153351,
  /// 39.952592422557757. GDAL's overview k is the synthesis stopped k + 1 levels early. The hashes are the output of
  /// the double-precision reference model this decoder was converted from (Python, not in the repository); the decoder
  /// must reproduce it bit for bit.
  /// </summary>
  [TestCase(0, 515, 0, 255, 103.319, 55.153, 5e-4, "4CC249D12CB0656411655B153E4DBEC41355C5828AE295965A8AB0DC77B7EF3F")]
  [TestCase(3, 65, 2, 243, 103.131, 43.978, 5e-4, "C10A15303E925057046536DE56F0D3FB8ABAD83C2C6B9B1BE5B0421A56564C86")]
  [TestCase(4, 33, 11, 230, 103.42607897153351, 39.952592422557757, 1e-9, "7FEFA26E9A12AA631F306AF0B8CC39DCA991E2A716E8CFB59F56310507FCB07E")]
  [Category("Unit")]
  public void Mg2_DecodeAgreesWithGdalStatistics(int reduction, int size, int min, int max, double mean, double deviation, double tolerance, string sha256) {
    var file = MrSidReader.FromBytes(_Fixture("mercator.sid"));
    var pixels = reduction == 0
      ? MrSidFile.ToRawImage(file).PixelData
      : MrSidMg2Decoder.Decode(file.Codestream!, file.Width, file.Height, file.LevelCount, 1, reduction);
    var samples = pixels.Select(static b => (double)b).ToArray();
    var average = samples.Average();
    Assert.Multiple(() => {
      Assert.That(samples, Has.Length.EqualTo(size * size));
      Assert.That((samples.Min(), samples.Max()), Is.EqualTo(((double)min, (double)max)));
      Assert.That(average, Is.EqualTo(mean).Within(tolerance));
      Assert.That(Math.Sqrt(samples.Select(v => (v - average) * (v - average)).Average()), Is.EqualTo(deviation).Within(tolerance));
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels)), Is.EqualTo(sha256));
    });
  }

  /// <summary>
  /// GDAL's <c>GDALChecksumImage</c> (<c>alg/gdalchecksum.cpp</c>, MIT): the sum of each sample modulo the primes 7, 11,
  /// 13, …, 43 in turn, the prime index running on across rows, the sum kept to 16 bits after every sample.
  /// </summary>
  internal static int GdalChecksum(ReadOnlySpan<byte> samples, int width, int height) {
    ReadOnlySpan<int> primes = [7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43];
    int checksum = 0, prime = 0;
    for (var i = 0; i < width * height; ++i) {
      checksum += samples[i] % primes[prime++];
      if (prime > 10)
        prime = 0;
      checksum &= 0xFFFF;
    }
    return checksum;
  }

  /// <summary>The checksum helper against the definition written out longhand, including the 16-bit wrap.</summary>
  [Test]
  [Category("Unit")]
  public void GdalChecksum_FollowsGdalsDefinition() {
    // 0..21 over two rows of 11: each prime sees its index and its index + 11.
    var samples = Enumerable.Range(0, 22).Select(static i => (byte)i).ToArray();
    int[] primes = [7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43];
    var expected = Enumerable.Range(0, 22).Sum(i => i % primes[i % 11]);
    Assert.That(GdalChecksum(samples, 11, 2), Is.EqualTo(expected));
    Assert.That(GdalChecksum(Enumerable.Repeat((byte)255, 70000).ToArray(), 700, 100), Is.EqualTo(_ChecksumByLongHand(255, 70000)));
  }

  private static int _ChecksumByLongHand(int value, int count) {
    int[] primes = [7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43];
    long sum = 0;
    for (var i = 0; i < count; ++i)
      sum += value % primes[i % 11];
    return (int)(sum & 0xFFFF);
  }

  /// <summary>
  /// The checksums GDAL's autotest asserted for <c>mercator.sid</c> with the Decode SDK linked in, from its first
  /// revision (2005) until commit 14e4956 ("cleanup .aux.xmls, avoid checksums", November 2007): 12816 for overview 3,
  /// 54132 for the full picture. The 33×33 overview, synthesis stopped five levels early, matches exactly. The full
  /// picture does not: this decoder gives 54174 (54165 with the exact synthesis taps), the ±1 at rounding ties that the
  /// published decodes show too (see <c>SPEC.md</c>, "The rounding ties" and "What was excluded"). Its value is held
  /// here so that a change to the arithmetic shows, and 54132 is what a decoder that reproduces the SDK's tie behaviour
  /// must give.
  /// </summary>
  [TestCase(4, 33, 12816)]
  [TestCase(0, 515, 54174)]
  [Category("Unit")]
  public void Mg2_DecodeAgreesWithGdalChecksums(int reduction, int size, int checksum) {
    var file = MrSidReader.FromBytes(_Fixture("mercator.sid"));
    var pixels = MrSidMg2Decoder.Decode(file.Codestream!, file.Width, file.Height, file.LevelCount, 1, reduction);
    Assert.That(GdalChecksum(pixels, size, size), Is.EqualTo(checksum));
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesMg2AsGrey() {
    var image = MrSidFile.ToRawImage(MrSidReader.FromBytes(_Fixture("mercator.sid")));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((515, 515, PixelFormat.Gray8)));
  }

  [TestCase(5, 8, "this file has 5 band(s)")]
  [TestCase(2, 8, "this file has 2 band(s)")]
  [TestCase(1, 16, "16-bit bands")]
  [Category("Unit")]
  public void ToRawImage_RefusesMg2ItDoesNotCover(int bands, int bits, string reason) {
    var file = MrSidReader.FromBytes(_Fixture("mercator.sid")) with { BandCount = bands, BitsPerSample = bits };
    var refusal = Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file));
    Assert.That(refusal!.Message, Does.Contain("MrSID MG2").And.Contain(reason));
  }

  /// <summary>Damage past the header ends in a descriptive exception or a picture, never in anything else.</summary>
  [Test]
  [Category("Unit")]
  public void Mg2_DamagedCodestreamFailsDescriptively() {
    var original = _Fixture("mercator.sid");
    var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(23));
    var random = new Random(2626);
    for (var trial = 0; trial < 400; ++trial) {
      var data = (byte[])original.Clone();
      for (var flips = random.Next(1, 4); flips > 0; --flips)
        data[random.Next(headerLength, data.Length)] = (byte)random.Next(256);
      try {
        var image = MrSidFile.ToRawImage(MrSidReader.FromBytes(data));
        Assert.That(image.PixelData, Has.Length.EqualTo(515 * 515));
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      }
    }
  }

  /// <summary>
  /// A three-level single-band file of 9×7 built here with every index zero: the decode is then the dither alone,
  /// synthesised, so it holds the table, the per-subband offsets, the bin widths and the subband geometry of odd sizes
  /// together. The expected samples are the reference model's decode of the same file.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Mg2_SyntheticFileOfDitherOnlyDecodes() {
    var data = _SyntheticMg2(9, 7, 3, 40f);
    var file = MrSidReader.FromBytes(data);
    var image = MrSidFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((9, 7, PixelFormat.Gray8)));
      Assert.That(Convert.ToHexString(image.PixelData), Is.EqualTo(_SYNTHETIC_MG2_PIXELS));
    });
  }

  /// <summary>
  /// A band offset of 0 in the low-pass tile directory marks the band absent from that tile, as the colour bands of a
  /// grey picture stored in three bands are (BNSC's <c>cd1ga08i01.sid</c>): it is read, and decodes as zeros with no
  /// dither, so only the detail subbands' dither is left.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Mg2_AbsentLowPassBandIsReadAsZeros() {
    var withLowPass = MrSidFile.ToRawImage(MrSidReader.FromBytes(_SyntheticMg2(9, 7, 3, 40f)));
    var without = MrSidFile.ToRawImage(MrSidReader.FromBytes(_SyntheticMg2(9, 7, 3, 40f, absentLowPass: true)));
    Assert.That(without.PixelData, Is.Not.EqualTo(withLowPass.PixelData));
  }

  /// <summary>
  /// The four-band (CMYK) colour step on chosen band values, each worked by hand from the model in <c>SPEC.md</c>
  /// ("Colour"): <c>ink + K = 2·(255 − v)</c> per colour from the YIQ inverse <c>v</c> of bands 0–2, band 3 the least
  /// ink, K the least sum less band 3, and the light <c>(255 − ink)·(255 − K)/255</c> on the 8-bit values.
  /// </summary>
  [TestCase(255.0, 0.0, 0.0, 0.0, 255, 255, 255, TestName = "Mg2Cmyk_NoInkIsWhite")]
  [TestCase(200.0, 0.0, 0.0, 10.0, 149, 149, 149, TestName = "Mg2Cmyk_SumsSplitIntoInkAndBlack")]
  [TestCase(200.0, 0.0, 0.0, -30.0, 145, 145, 145, TestName = "Mg2Cmyk_NegativeLeastInkIsClampedFirst")]
  [TestCase(250.0, 0.0, 0.0, 40.0, 245, 245, 245, TestName = "Mg2Cmyk_BlackNeverGoesBelowZero")]
  [TestCase(-20.0, 0.0, 0.0, 0.0, 0, 0, 0, TestName = "Mg2Cmyk_BlackNeverGoesAbove255")]
  [TestCase(200.0, 0.0, 0.0, 9.5, 148, 148, 148, TestName = "Mg2Cmyk_TiesRoundHalfUp")]
  [TestCase(200.0, 10.0, 0.0, 5.0, 166, 149, 139, TestName = "Mg2Cmyk_ChromaGivesEachColourItsOwnInk")]
  [Category("Unit")]
  public void Mg2_FourBandColourStep(double luma, double inPhase, double quadrature, double leastInk, int red, int green, int blue) {
    var rgb = MrSidMg2Decoder.CmykToRgb([[luma], [inPhase], [quadrature], [leastInk]]);
    Assert.That(rgb, Is.EqualTo(new[] { (byte)red, (byte)green, (byte)blue }));
  }

  /// <summary>
  /// A four-band file built here, 6×5 over two levels with only the coarsest LL coded, one index per band: it reads as
  /// four bands and decodes to RGB through the CMYK step; the pinned samples are a separate evaluation of the model in
  /// <c>SPEC.md</c> on the same planes (bands 1–3 constant at 6.12, −4.12 and 12.12; band 0 about 202 with its dither).
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Mg2_SyntheticFourBandFileDecodesAsCmyk() {
    var data = _SyntheticFourBandMg2(6, 5, 2, [45, 3, -2, 6], [18f, 8f, 8f, 8f]);
    var file = MrSidReader.FromBytes(data);
    var image = MrSidFile.ToRawImage(file);
    var planes = MrSidMg2Decoder.DecodePlanes(file.Codestream!, 6, 5, 2, 4);
    Assert.Multiple(() => {
      Assert.That(file.BandCount, Is.EqualTo(4));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((6, 5, PixelFormat.Rgb24)));
      Assert.That(image.PixelData, Is.EqualTo(MrSidMg2Decoder.CmykToRgb(planes)));
      Assert.That(Convert.ToHexString(image.PixelData), Is.EqualTo(_SYNTHETIC_FOUR_BAND_PIXELS));
    });
  }

  private const string _SYNTHETIC_FOUR_BAND_PIXELS =
    "A4A18DA3A08CA19E8BA09D8A9F9C899F9C89A3A08CA29F8BA19E8BA09D8AA09D8A9F9C89A19E8BA19E8BA09D8AA09D8AA09D8AA09D8A"
    + "A09D8AA09D8AA09D8AA09D8AA09D8AA09D8A9F9C899F9C899F9C89A09D8AA09D8AA09D8A";

  /// <summary>
  /// Writes a four-band generation 2 file whose coarsest LL is one block, one subblock per band, each coded with a
  /// one-symbol Huffman table for the index given; every detail subband is absent.
  /// </summary>
  private static byte[] _SyntheticFourBandMg2(int width, int height, int levels, int[] indices, float[] binWidths) {
    var output = new List<byte>();
    void Int(int value) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); output.AddRange(b); }
    void Patch(int at, int value) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); for (var i = 0; i < 4; ++i) output[at + i] = b[i]; }

    output.AddRange("msid"u8.ToArray());
    output.AddRange([1, 0, 0]);
    Int(4); Int(levels); Int(width); Int(height);
    var headerLengthAt = output.Count;
    Int(0);
    for (var i = 0; i < 3 * levels; ++i)
      Int(0);
    Patch(headerLengthAt, output.Count);

    var (columns, rows) = (width, height);
    for (var level = 0; level < levels; ++level)
      (columns, rows) = ((columns + 1) / 2, (rows + 1) / 2);

    output.AddRange([0xFF, 0xAC, 0, 0]);
    Int(1);
    var bandsAt = output.Count;
    for (var band = 0; band < 4; ++band)
      Int(0);
    Int(0); Int(0); Int(columns - 1); Int(rows - 1);
    for (var band = 0; band < 4; ++band) {
      Patch(bandsAt + 4 * band, output.Count);
      output.AddRange([0xFF, 0xAA]);
      output.AddRange([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)(180 + indices[band])]);
      var q = new byte[4];
      BinaryPrimitives.WriteSingleBigEndian(q, binWidths[band]);
      output.AddRange(q);
      Int(128); Int(128);
      Int(output.Count + 4);
      output.AddRange([0xFF, 0xA3, 0x00, 0x00, 0x00]);
    }

    output.AddRange([0xFF, 0xA1]);
    return [.. output];
  }

  private const string _SYNTHETIC_MG2_PIXELS =
    "0003000000090800000900050505000300040000080500000400000200000000000100050800000C0200030001000906080B04030004030002000400050000";

  /// <summary>
  /// Writes a single-band generation 2 file whose every subband is one block, one subblock, coded with a one-symbol
  /// Huffman table (the code <c>0</c> for a single zero). Subband dither offsets are (3·k, 5·k) for directory k.
  /// </summary>
  private static byte[] _SyntheticMg2(int width, int height, int levels, float binWidth, bool absentLowPass = false) {
    var output = new List<byte>();
    void Int(int value) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); output.AddRange(b); }
    void Patch(int at, int value) { var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); for (var i = 0; i < 4; ++i) output[at + i] = b[i]; }

    output.AddRange("msid"u8.ToArray());
    output.AddRange([1, 0, 0]);
    Int(1); Int(levels); Int(width); Int(height);
    var headerLengthAt = output.Count;
    Int(0);
    var tableAt = output.Count;
    for (var i = 0; i < 3 * levels; ++i)
      Int(0);
    Patch(headerLengthAt, output.Count);

    var sizes = new (int Width, int Height)[levels + 1];
    sizes[0] = (width, height);
    for (var level = 1; level <= levels; ++level)
      sizes[level] = ((sizes[level - 1].Width + 1) / 2, (sizes[level - 1].Height + 1) / 2);

    void Directory(int k, int columns, int rows) {
      output.AddRange([0xFF, 0xAC, (byte)(3 * k), (byte)(5 * k)]);
      Int(1);
      var bandAt = output.Count;
      Int(0);
      Int(0); Int(0); Int(columns - 1); Int(rows - 1);
      if (!(absentLowPass && k == 0))
        Patch(bandAt, output.Count);
      output.AddRange([0xFF, 0xAA]);
      output.AddRange([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1]);
      var q = new byte[4];
      BinaryPrimitives.WriteSingleBigEndian(q, binWidth);
      output.AddRange(q);
      Int(128); Int(128);
      Int(output.Count + 4);
      output.AddRange([0xFF, 0xA3, 0x00, 0x00, 0x00]);
    }

    Directory(0, sizes[levels].Width, sizes[levels].Height);
    for (var level = levels; level >= 1; --level) {
      var (w, h) = sizes[level - 1];
      var entry = 3 * (levels - level);
      (int Columns, int Rows)[] subbands = [(w / 2, (h + 1) / 2), ((w + 1) / 2, h / 2), (w / 2, h / 2)];
      for (var j = 0; j < 3; ++j) {
        Patch(tableAt + 4 * (entry + j), output.Count);
        Directory(1 + entry + j, subbands[j].Columns, subbands[j].Rows);
      }
    }

    output.AddRange([0xFF, 0xA1]);
    return [.. output];
  }

  /// <summary>
  /// <c>mercator_new.sid</c> is a lossy MG3 file, and GDAL's autotest published what the vendor's decoder made of it:
  /// statistics 0, 255, 103.112, 52.477 (still asserted), and from 2005 to November 2007 the checksum 26456. Cut
  /// bit-planes filled with (2^p − 1)/2, rounded down at even and up at odd positions of each block's raster order,
  /// reproduce all of them: the checksum exactly and the statistics to every printed digit (103.1124, 52.4770). The
  /// hash pins this decoder's output, which is therefore the SDK's. The 65×65 overview GDAL takes its approximate
  /// statistics from (0, 255, 102.684, 51.614) comes out the same from these coefficients (see <c>SPEC.md</c>,
  /// "Reconstruction").
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesLossyMg3() {
    var image = MrSidFile.ToRawImage(MrSidReader.FromBytes(_Fixture("mercator_new.sid")));
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((515, 515, PixelFormat.Gray8)));
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.PixelData)),
        Is.EqualTo("0D8DE55E33E08AC1E0A31C867F192919C1467105910B041D9EBD4B4FABA18533"));
      var samples = image.PixelData.Select(static b => (double)b).ToArray();
      var mean = samples.Average();
      var deviation = Math.Sqrt(samples.Select(v => (v - mean) * (v - mean)).Average());
      Assert.That((samples.Min(), samples.Max()), Is.EqualTo((0.0, 255.0)));
      Assert.That(mean, Is.EqualTo(103.112).Within(5e-4));
      Assert.That(deviation, Is.EqualTo(52.477).Within(5e-4));
      Assert.That(GdalChecksum(image.PixelData, 515, 515), Is.EqualTo(26456));
    });
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_RefusesMg3OfOtherBandCounts() {
    foreach (var bands in new[] { 2, 4 }) {
      var file = MrSidReader.FromBytes(_Fixture("mercator_new.sid")) with { BandCount = bands };
      Assert.That(Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file))!.Message, Does.Contain("three 8-bit colour bands"));
    }
  }

  /// <summary>
  /// Coefficient triplets of <c>995935_sw.sid</c> (CT ECO 2016, the three-band MG3 tile) against the 5/3 coefficients of
  /// its source GeoTIFF at the same position, both lossless there, given as (R, G, B) → (Y, C₁, C₂) with G shifted to
  /// 100, which the transform carries into Y alone. The first five lie within 10⁻⁴ of a rounding tie in the last
  /// lifting step: the factors rounded to 2⁻¹⁴ get them right, the exact ones do not.
  /// </summary>
  [TestCase(48, 100, 110, 85, -68, -16)]
  [TestCase(52, 100, 118, 87, -68, -9)]
  [TestCase(60, 100, 133, 91, -68, 4)]
  [TestCase(59, 100, 132, 91, -68, 3)]
  [TestCase(151, 100, 88, 115, 68, 14)]
  [TestCase(103, 100, 100, 101, 4, 2)]
  [TestCase(102, 100, 100, 101, 2, 0)]
  [TestCase(117, 100, 77, 103, 35, -7)]
  [TestCase(100, 100, 100, 100, 0, 0)]
  [Category("Unit")]
  public void ColourTransform_ReproducesTheThreeBandOracle(int r, int g, int b, int y, int first, int second)
    => Assert.That(_ForwardColour(r, g, b), Is.EqualTo((y, first, second)));

  /// <summary>
  /// A lossless three-band MG3 file built here (every plane raw, the layout of <c>SPEC.md</c>) from a picture with
  /// saturated colours must decode to that picture exactly, so the decoder's colour step is the exact inverse of the
  /// transform <see cref="ColourTransform_ReproducesTheThreeBandOracle"/> pins.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALosslessThreeBandMg3ToItsSource() {
    const int width = 48, height = 40, levels = 2;
    var random = new Random(626);
    var source = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = 3 * (y * width + x);
        if (x < 16) {
          source[at] = (byte)(y * 6);
          source[at + 1] = (byte)(255 - x * 15);
          source[at + 2] = (byte)((x + y) % 2 == 0 ? 0 : 255);
        } else
          for (var c = 0; c < 3; ++c)
            source[at + c] = (byte)random.Next(256);
      }

    var file = MrSidReader.FromBytes(_SyntheticThreeBandMg3(source, width, height, levels));
    var image = MrSidFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((file.Generation, file.BandCount), Is.EqualTo((MrSidGeneration.Mg3, 3)));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, PixelFormat.Rgb24)));
      Assert.That(image.PixelData, Is.EqualTo(source));
    });
  }

  /// <summary>A picture with saturated corners and noise, <paramref name="bands"/> samples a pixel.</summary>
  private static byte[] _TestPicture(int width, int height, int bands, int seed) {
    var random = new Random(seed);
    var samples = new byte[width * height * bands];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var band = 0; band < bands; ++band)
          samples[bands * (y * width + x) + band] = x < 16
            ? (byte)((band switch { 0 => y * 6, 1 => 255 - x * 15, 2 => (x + y) % 2 == 0 ? 0 : 255, _ => 40 * band + x * y }) & 0xFF)
            : (byte)random.Next(256);
    return samples;
  }

  private static byte[] _Channels(byte[] samples, int bands, params int[] keep) {
    var pixels = samples.Length / bands;
    var result = new byte[pixels * keep.Length];
    for (var i = 0; i < pixels; ++i)
      for (var c = 0; c < keep.Length; ++c)
        result[i * keep.Length + c] = samples[i * bands + keep[c]];
    return result;
  }

  /// <summary>
  /// The five-band MG4 layout of the CT ECO 2016 tile (header bytes 0x32–0x33 <c>05 01</c>): R, G, B, near infrared and
  /// alpha, coded without colour transform. A lossless file built here must decode to its R, G, B and alpha exactly;
  /// the near-infrared band is not part of the <see cref="PixelFormat.Rgba32"/> result.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALosslessFiveBandMg4ToRgbAndAlpha() {
    const int width = 48, height = 40, levels = 2;
    var source = _TestPicture(width, height, 5, 4);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, 5, colour: false, width, height, levels, mg4: true, MrSidFile.UNTRANSFORMED_BANDS));
    var image = MrSidFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((file.Generation, file.BandCount), Is.EqualTo((MrSidGeneration.Mg4, 5)));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, PixelFormat.Rgba32)));
      Assert.That(image.PixelData, Is.EqualTo(_Channels(source, 5, 0, 1, 2, 4)));
    });
  }

  /// <summary>
  /// The five-band MG4 layout at 16 bits, as New Jersey's 2015 and 2020 orthophoto tiles carry it: the same coding as at
  /// 8 bits, on the unshifted 16-bit samples (every kept bit of both tiles equals the 5/3 transform of their 16-bit
  /// source rasters). A lossless file built here must decode to its R, G, B and alpha exactly, as
  /// <see cref="PixelFormat.Rgba64"/>, big-endian.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALosslessSixteenBitFiveBandMg4ToRgba64() {
    const int width = 48, height = 40, levels = 2;
    var random = new Random(9);
    var source = new int[width * height * 5];
    for (var i = 0; i < source.Length; ++i)
      source[i] = i % 5 == 4 ? 65535 : (i / 5) % 7 == 0 ? random.Next(2) * 65535 : random.Next(65536);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, 16, 5, colour: false, width, height, levels, mg4: true, MrSidFile.UNTRANSFORMED_BANDS));
    var image = MrSidFile.ToRawImage(file);
    var expected = new byte[width * height * 8];
    int[] bands = [0, 1, 2, 4];
    for (var pixel = 0; pixel < width * height; ++pixel)
      for (var channel = 0; channel < 4; ++channel)
        BinaryPrimitives.WriteUInt16BigEndian(expected.AsSpan(8 * pixel + 2 * channel), (ushort)source[5 * pixel + bands[channel]]);
    Assert.Multiple(() => {
      Assert.That((file.BitsPerSample, image.Width, image.Height, image.Format), Is.EqualTo((16, width, height, PixelFormat.Rgba64)));
      Assert.That(image.PixelData, Is.EqualTo(expected));
    });
  }

  /// <summary>16-bit bands in any other layout are refused by name: no such file has been seen.</summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_RefusesSixteenBitColourTransformedMg4() {
    var source = new int[16 * 16 * 4];
    Array.Fill(source, 30000);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, 16, 4, colour: true, 16, 16, 1, mg4: true, MrSidFile.COLOUR_TRANSFORMED_BANDS));
    Assert.That(Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file))!.Message, Does.Contain("16-bit bands"));
  }

  /// <summary>
  /// The four-band MG4 layout of LizardTech's UAE samples (header bytes <c>08 0A</c>): the colour transform on bands
  /// 0–2, then alpha. A lossless file built here must decode to its source exactly.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALosslessColourAndAlphaMg4ToItsSource() {
    const int width = 48, height = 40, levels = 2;
    var source = _TestPicture(width, height, 4, 5);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, 4, colour: true, width, height, levels, mg4: true, MrSidFile.COLOUR_TRANSFORMED_BANDS));
    var image = MrSidFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, PixelFormat.Rgba32)));
      Assert.That(image.PixelData, Is.EqualTo(source));
    });
  }

  /// <summary>
  /// The five-band MG4 layout of Indiana's orthophoto tiles of 2021 on (header bytes <c>08 0A</c>, like the four-band
  /// colour files): the colour transform on bands 0–2, then near infrared and alpha. A lossless file built here must
  /// decode to its R, G, B and alpha exactly; the near-infrared band is not part of the
  /// <see cref="PixelFormat.Rgba32"/> result.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALosslessColourInfraredAndAlphaMg4ToRgbAndAlpha() {
    const int width = 48, height = 40, levels = 2;
    var source = _TestPicture(width, height, 5, 8);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, 5, colour: true, width, height, levels, mg4: true, MrSidFile.COLOUR_TRANSFORMED_BANDS));
    var image = MrSidFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That((file.Generation, file.BandCount, file.BandCoding), Is.EqualTo((MrSidGeneration.Mg4, 5, MrSidFile.COLOUR_TRANSFORMED_BANDS)));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, PixelFormat.Rgba32)));
      Assert.That(image.PixelData, Is.EqualTo(_Channels(source, 5, 0, 1, 2, 4)));
    });
  }

  /// <summary>
  /// A lossy MG4 file: the lowest three planes cut from every block but the coarsest LL. Each coefficient comes back within half the cut
  /// interval of its true value, so a smooth picture comes back close to its source, and an alpha band that is 255
  /// throughout — what the real files carry — still decodes to 255.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void ToRawImage_DecodesALossyMg4NearItsSource() {
    const int width = 60, height = 52, levels = 3;
    var source = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = 4 * (y * width + x);
        source[at] = (byte)(60 + 2 * x);
        source[at + 1] = (byte)(40 + 3 * y);
        source[at + 2] = (byte)(100 + x + y);
        source[at + 3] = 255;
      }

    var lossless = MrSidFile.ToRawImage(MrSidReader.FromBytes(
      _SyntheticMg3Or4(source, 4, colour: true, width, height, levels, mg4: true, MrSidFile.COLOUR_TRANSFORMED_BANDS)));
    var lossy = MrSidFile.ToRawImage(MrSidReader.FromBytes(
      _SyntheticMg3Or4(source, 4, colour: true, width, height, levels, mg4: true, MrSidFile.COLOUR_TRANSFORMED_BANDS, lowestPlane: 3)));
    var errors = lossy.PixelData.Select((value, i) => Math.Abs(value - source[i])).ToArray();
    Assert.Multiple(() => {
      Assert.That(lossless.PixelData, Is.EqualTo(source));
      Assert.That(lossy.PixelData, Is.Not.EqualTo(source));
      Assert.That(Math.Sqrt(errors.Average(static e => (double)e * e)), Is.LessThan(4.0));
      Assert.That(lossy.PixelData.Where(static (_, i) => i % 4 == 3), Is.All.EqualTo((byte)255));
    });
  }

  /// <summary>MG4 band layouts no file has shown are refused by name: wrong band count for the header bytes, or other bytes.</summary>
  [TestCase(4, MrSidFile.UNTRANSFORMED_BANDS)]
  [TestCase(6, MrSidFile.COLOUR_TRANSFORMED_BANDS)]
  [TestCase(3, MrSidFile.COLOUR_TRANSFORMED_BANDS)]
  [TestCase(1, (ushort)0x0101)]
  [TestCase(4, (ushort)0x0000)]
  [Category("Unit")]
  public void ToRawImage_RefusesOtherMg4BandLayouts(int bands, ushort bandCoding) {
    var source = _TestPicture(16, 16, bands, 6);
    var file = MrSidReader.FromBytes(_SyntheticMg3Or4(source, bands, colour: bands >= 3, 16, 16, 1, mg4: true, bandCoding));
    Assert.That(Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file))!.Message,
      Does.Contain("MrSID MG4 pixel decoding covers").And.Contain("a layout no file has shown"));
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_RefusesACoarsestLowPassOverOneBlock() {
    var data = _SyntheticMg3Or4(_TestPicture(16, 16, 5, 7), 5, colour: false, 16, 16, 1, mg4: true, MrSidFile.UNTRANSFORMED_BANDS);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1A), 1000);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1E), 1000);
    var file = MrSidReader.FromBytes(data);
    Assert.That(Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file))!.Message, Does.Contain("more than one 64x64 block"));
  }

  [Test]
  [Category("Unit")]
  public void ToRawImage_DamagedMg3PlaneDataFailsDescriptively() {
    var original = _Fixture("mercator_new.sid");
    var random = new Random(3);
    for (var trial = 0; trial < 200; ++trial) {
      var data = (byte[])original.Clone();
      data[random.Next(1240, data.Length)] = (byte)random.Next(256);
      MrSidFile file;
      try {
        file = MrSidReader.FromBytes(data);
      } catch (InvalidDataException) {
        continue;
      }

      try {
        Assert.That(MrSidFile.ToRawImage(file).PixelData, Has.Length.EqualTo(515 * 515));
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void Registry_DetectsAndDecodesMg2AndMg3() {
    var entry = FormatRegistry.GetEntry(ImageFormat.MrSid)!;
    Assert.Multiple(() => {
      foreach (var name in new[] { "mercator.sid", "mercator_new.sid" }) {
        var data = _Fixture(name);
        Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.MrSid), name);
        Assert.That(entry.ReadImageInfo!(data)!.Value.Width, Is.EqualTo(515), name);
      }

      Assert.That(entry.LoadRawImageFromBytes(_Fixture("mercator.sid"))!.Width, Is.EqualTo(515));
      Assert.That(entry.LoadRawImageFromBytes(_Fixture("mercator_new.sid"))!.Width, Is.EqualTo(515));
    });
  }

  /// <summary>
  /// Decodes the lossless MG3 files of https://download.osgeo.org/gdal/data/mrsid/lossless-mg3/ and compares them with
  /// the PCI GeoTIFF samples they were encoded from (https://download.osgeo.org/geotiff/samples/pci_eg/), which must
  /// come out exactly; the lossy siblings in <c>lossy-mg3/</c> beside them must decode at the same size. Neither set
  /// is redistributable here. <c>MRSID_MG3_ORACLE</c> names a directory holding <c>lossless-mg3/</c>,
  /// <c>lossy-mg3/</c> and <c>pci_eg/</c>.
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG3_ORACLE pointing at the OSGeo lossless/lossy MG3 files and their PCI GeoTIFF sources.")]
  [Category("Integration")]
  public void Mg3_LosslessFilesDecodeToTheirSources() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG3_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG3_ORACLE is not set to an existing directory.");

    var tiff = FormatRegistry.GetEntry(ImageFormat.Tiff)!;
    var exact = 0;
    foreach (var path in Directory.EnumerateFiles(Path.Combine(directory!, "lossless-mg3"), "*.sid")) {
      var name = Path.GetFileNameWithoutExtension(path);
      var decoded = MrSidFile.ToRawImage(MrSidReader.FromBytes(File.ReadAllBytes(path)));
      var source = tiff.LoadRawImageFromBytes(File.ReadAllBytes(Path.Combine(directory!, "pci_eg", name + ".tif")))!.EnsureFormat(PixelFormat.Gray8);
      Assert.That((decoded.Width, decoded.Height), Is.EqualTo((source.Width, source.Height)), name);
      Assert.That(decoded.PixelData, Is.EqualTo(source.PixelData), name);

      var lossy = MrSidFile.ToRawImage(MrSidReader.FromBytes(File.ReadAllBytes(Path.Combine(directory!, "lossy-mg3", name + ".sid"))));
      Assert.That((lossy.Width, lossy.Height), Is.EqualTo((source.Width, source.Height)), name);
      ++exact;
    }

    Assert.That(exact, Is.EqualTo(24));
  }

  /// <summary>
  /// Decodes MG2 files against the decodes published beside them: discmaster.textfiles.com shows each MrSID file it
  /// indexes next to a PNG that dexvert made with the vendor's <c>mrsiddecode</c>. Neither is redistributable here.
  /// <c>MRSID_MG2_ORACLE</c> names a directory searched recursively for <c>name.sid</c> beside <c>name.sid.png</c>.
  /// Every one- and three-band file must be exact on at least 99.990% of its samples, the rest off by 1 (rounding
  /// ties, see <c>SPEC.md</c>): the worst of the 82 files measured is 99.9905% (99.9845% with the exact synthesis taps).
  /// Optionally <c>MRSID_MG2_MODEL</c> names a text file of lines <c>name sha256-prefix …</c> written by a reference
  /// model of the same arithmetic; the decode of each file listed there must hash the same.
  /// </summary>
  private const double _MG2_EXACT_AT_LEAST = 0.99990;

  [Test]
  [Explicit("Needs MRSID_MG2_ORACLE pointing at MG2 files with the PNGs published beside them.")]
  [Category("Integration")]
  public void Mg2_FilesDecodeLikeTheirPublishedDecodes() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG2_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG2_ORACLE is not set to an existing directory.");

    var model = new Dictionary<string, string>(StringComparer.Ordinal);
    if (Environment.GetEnvironmentVariable("MRSID_MG2_MODEL") is { Length: > 0 } modelPath)
      foreach (var line in File.ReadAllLines(modelPath))
        if (line.Split(' ') is [var name, var digest, ..] && digest.Length == 16)
          model[name] = digest;

    var png = FormatRegistry.GetEntry(ImageFormat.Png)!;
    var (files, agreeing, samplesTotal, mismatchesTotal) = (0, 0, 0L, 0L);
    var worst = 1.0;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    foreach (var path in Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)) {
      if (!path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) || !File.Exists(path + ".png") || new FileInfo(path + ".png").Length == 0)
        continue;

      var name = Path.GetFileName(path);
      var file = MrSidReader.FromBytes(File.ReadAllBytes(path));
      if (file.Generation != MrSidGeneration.Mg2)
        continue;
      if (file.BandCount == 4)
        continue; // CMYK, held to its own bound by Mg2_FourBandFileDecodesLikeItsPublishedDecode
      if (file.BandCount is not (1 or 3)) {
        Assert.Throws<NotSupportedException>(() => MrSidFile.ToRawImage(file), name);
        continue;
      }

      var started = clock.Elapsed;
      var decoded = MrSidFile.ToRawImage(file);
      var seconds = (clock.Elapsed - started).TotalSeconds;
      var published = png.LoadRawImageFromBytes(File.ReadAllBytes(path + ".png"))!.EnsureFormat(PixelFormat.Rgb24);
      Assert.That((published.Width, published.Height), Is.EqualTo((decoded.Width, decoded.Height)), name);

      var bands = file.BandCount;
      var (mismatches, largest) = (0L, 0);
      for (var i = 0L; i < decoded.PixelData.LongLength; ++i) {
        var difference = Math.Abs(decoded.PixelData[i] - published.PixelData[bands == 3 ? i : 3 * i]);
        largest = Math.Max(largest, difference);
        mismatches += difference == 0 ? 0 : 1;
      }

      var exact = 1 - (double)mismatches / decoded.PixelData.LongLength;
      var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(decoded.PixelData))[..16].ToLowerInvariant();
      TestContext.Out.WriteLine($"{name} {hash} {bands}b {decoded.Width}x{decoded.Height}: {mismatches} of {decoded.PixelData.LongLength} differ by 1, exact {exact:P4}, {seconds:0.00} s");
      Assert.That(largest, Is.LessThanOrEqualTo(1), name);
      Assert.That(exact, Is.GreaterThanOrEqualTo(_MG2_EXACT_AT_LEAST), name);
      if (model.TryGetValue(name, out var want)) {
        Assert.That(hash, Is.EqualTo(want), $"{name}: decode differs from the reference model's");
        ++agreeing;
      }

      worst = Math.Min(worst, exact);
      samplesTotal += decoded.PixelData.LongLength;
      mismatchesTotal += mismatches;
      ++files;
    }

    TestContext.Out.WriteLine($"{files} files, {samplesTotal} samples, {mismatchesTotal} off by 1, worst file {worst:P4} exact; "
      + $"{agreeing} identical to the reference model; {clock.Elapsed.TotalSeconds:0.0} s");
    Assert.That(files, Is.GreaterThan(0), "No MG2 file with its published PNG found in the oracle directory.");
    if (model.Count > 0)
      Assert.That(agreeing, Is.EqualTo(model.Count), "Not every file the reference model decoded was found.");
  }

  /// <summary>
  /// The four-band (CMYK) MG2 files under <c>MRSID_MG2_ORACLE</c> against their published decodes, which dexvert made
  /// with <c>mrsiddecode</c> to a TIFF and ImageMagick's <c>convert … -alpha off</c> to PNG. The one such file seen,
  /// <c>Three MrSID Women.sid</c> (3423×2687, <c>IMAGE::COLOR_SCHEME</c> 2), is exact on 99.9894% of its samples; the
  /// rest are off by 1, each at a rounding tie in an ink or K (see <c>SPEC.md</c>, "Colour").
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG2_ORACLE pointing at four-band MG2 files with the PNGs published beside them.")]
  [Category("Integration")]
  public void Mg2_FourBandFileDecodesLikeItsPublishedDecode() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG2_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG2_ORACLE is not set to an existing directory.");

    var png = FormatRegistry.GetEntry(ImageFormat.Png)!;
    var files = 0;
    foreach (var path in Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)) {
      if (!path.EndsWith(".sid", StringComparison.OrdinalIgnoreCase) || !File.Exists(path + ".png") || new FileInfo(path + ".png").Length == 0)
        continue;

      var name = Path.GetFileName(path);
      var file = MrSidReader.FromBytes(File.ReadAllBytes(path));
      if (file is not { Generation: MrSidGeneration.Mg2, BandCount: 4 })
        continue;

      var decoded = MrSidFile.ToRawImage(file);
      var published = png.LoadRawImageFromBytes(File.ReadAllBytes(path + ".png"))!.EnsureFormat(PixelFormat.Rgb24);
      Assert.That((decoded.Format, published.Width, published.Height), Is.EqualTo((PixelFormat.Rgb24, decoded.Width, decoded.Height)), name);

      var (mismatches, largest) = (0L, 0);
      for (var i = 0L; i < decoded.PixelData.LongLength; ++i) {
        var difference = Math.Abs(decoded.PixelData[i] - published.PixelData[i]);
        largest = Math.Max(largest, difference);
        mismatches += difference == 0 ? 0 : 1;
      }

      var exact = 1 - (double)mismatches / decoded.PixelData.LongLength;
      TestContext.Out.WriteLine($"{name} {decoded.Width}x{decoded.Height}: {mismatches} of {decoded.PixelData.LongLength} differ by 1, exact {exact:P4}");
      Assert.That(largest, Is.LessThanOrEqualTo(1), name);
      Assert.That(exact, Is.GreaterThanOrEqualTo(0.99989), name);
      ++files;
    }

    Assert.That(files, Is.GreaterThan(0), "No four-band MG2 file with its published PNG found in the oracle directory.");
  }

  /// <summary>
  /// Decodes the lossy MG4 files that come with their source rasters and holds the result to them. They are not
  /// redistributable. <c>MRSID_MG4_ORACLE</c> names a directory holding any of:
  /// <list type="bullet">
  ///   <item><c>995935_sw.sid</c> (CT ECO 2016, the five-band MG4 tile, from <c>cteco.uconn.edu</c> <c>tiles/sid4</c>)
  ///   and <c>995935_sw.tif</c>, its four-band GeoTIFF source: every kept bit of that file equals the source's transform,
  ///   so the decode differs from the source only by the cut planes;</item>
  ///   <item><c>UAE_crop1_{10,20,100}to1.sid</c> (LizardTech's samples) and <c>UAE_crop1.tif</c>, the 23316×16298 GeoTIFF
  ///   they were cropped from at (5823, 4927). At 10:1 the 5/3 LL2–LL4 of the decode agree with the source's for 99.2% or more
  ///   of their samples, so this source too is what was encoded.</item>
  /// </list>
  /// The bounds are about 1.5 times the errors this decoder measured (see <c>SPEC.md</c>, "MG4 pixels").
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG4_ORACLE pointing at the CT ECO 2016 and UAE MG4 files and their GeoTIFF sources.")]
  [Category("Integration")]
  public void Mg4_LossyFilesDecodeNearTheirSources() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG4_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG4_ORACLE is not set to an existing directory.");

    var tiff = FormatRegistry.GetEntry(ImageFormat.Tiff)!;
    var checkedFiles = 0;
    void Compare(string sid, string tif, int sourceBands, int left, int top, double rmsBound) {
      var sidPath = Path.Combine(directory!, sid);
      var tifPath = Path.Combine(directory!, tif);
      if (!File.Exists(sidPath) || !File.Exists(tifPath))
        return;

      var decoded = MrSidFile.ToRawImage(MrSidReader.FromBytes(File.ReadAllBytes(sidPath)));
      var source = tiff.LoadRawImageFromBytes(File.ReadAllBytes(tifPath))!;
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Rgba32), sid);
      var (width, height) = (decoded.Width, decoded.Height);
      var squares = new double[3];
      var sums = new double[3];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = 4 * ((long)y * width + x);
          var from = sourceBands * ((long)(y + top) * source.Width + x + left);
          Assert.That(decoded.PixelData[at + 3], Is.EqualTo((byte)255), $"{sid}: alpha at ({x}, {y})");
          for (var c = 0; c < 3; ++c) {
            var error = decoded.PixelData[at + c] - source.PixelData[from + c];
            sums[c] += error;
            squares[c] += (double)error * error;
          }
        }

      var count = (double)width * height;
      for (var c = 0; c < 3; ++c) {
        TestContext.Out.WriteLine($"{sid} band {c}: bias {sums[c] / count:+0.000;-0.000}, rms {Math.Sqrt(squares[c] / count):0.000}");
        Assert.That(Math.Sqrt(squares[c] / count), Is.LessThan(rmsBound), $"{sid} band {c} rms");
        Assert.That(Math.Abs(sums[c] / count), Is.LessThan(0.5), $"{sid} band {c} bias");
      }
      ++checkedFiles;
    }

    Compare("995935_sw.sid", "995935_sw.tif", 4, 0, 0, 9.0);
    Compare("UAE_crop1_10to1.sid", "UAE_crop1.tif", 3, 5823, 4927, 1.7);
    Compare("UAE_crop1_20to1.sid", "UAE_crop1.tif", 3, 5823, 4927, 3.0);
    Compare("UAE_crop1_100to1.sid", "UAE_crop1.tif", 3, 5823, 4927, 8.5);
    Assert.That(checkedFiles, Is.GreaterThan(0), "No MG4 file with its source found in the oracle directory.");
  }

  /// <summary>
  /// 16-bit MG4 files against their sources: New Jersey's 2015 and 2020 orthophoto tile A15B12 (5000×5000, five 16-bit
  /// bands, 11 levels, GeoExpress 9.5), published at <c>s3://njogis-imagery/2015/sid/nj2015ortho_A15B12.zip</c> and
  /// <c>2020/MG4/A15B12.zip</c>, with the four-band 16-bit deflate GeoTIFFs of the same tiles at <c>2015/cog/A15B12.tif</c>
  /// and <c>2020/cog/A15B12.tif</c>. Every kept bit of every coded block of bands 0–3 of both files equals the 5/3
  /// transform of these sources, so the decode differs from the source only by the cut planes.
  /// <c>MRSID_MG4_16_ORACLE</c> names a directory holding <c>nj2015_A15B12.sid</c>, <c>nj2015_A15B12.tif</c>,
  /// <c>nj2020_A15B12.sid</c> and <c>nj2020_A15B12.tif</c>, or any one pair. The bounds are about 1.5 times the errors
  /// this decoder measured (rms 938–940 and 596–628 in 16-bit units).
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG4_16_ORACLE pointing at New Jersey's 16-bit MG4 tiles and their GeoTIFF sources.")]
  [Category("Integration")]
  public void Mg4_SixteenBitFilesDecodeNearTheirSources() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG4_16_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG4_16_ORACLE is not set to an existing directory.");

    var checkedFiles = 0;
    foreach (var (name, rmsBound) in new[] { ("nj2015_A15B12", 1400.0), ("nj2020_A15B12", 950.0) }) {
      var sidPath = Path.Combine(directory!, name + ".sid");
      var tifPath = Path.Combine(directory!, name + ".tif");
      if (!File.Exists(sidPath) || !File.Exists(tifPath))
        continue;

      var decoded = MrSidFile.ToRawImage(MrSidReader.FromBytes(File.ReadAllBytes(sidPath)));
      var (source, width, height, bands) = _ReadDeflateTiledUInt16Tiff(File.ReadAllBytes(tifPath));
      Assert.That((decoded.Format, decoded.Width, decoded.Height, bands), Is.EqualTo((PixelFormat.Rgba64, width, height, 4)), name);
      var squares = new double[3];
      var sums = new double[3];
      var opaque = true;
      for (var i = 0L; i < (long)width * height; ++i) {
        opaque &= BinaryPrimitives.ReadUInt16BigEndian(decoded.PixelData.AsSpan((int)(8 * i + 6))) == 65535;
        for (var c = 0; c < 3; ++c) {
          var error = BinaryPrimitives.ReadUInt16BigEndian(decoded.PixelData.AsSpan((int)(8 * i + 2 * c))) - source[4 * i + c];
          sums[c] += error;
          squares[c] += (double)error * error;
        }
      }

      Assert.That(opaque, Is.True, $"{name}: alpha");
      var count = (double)width * height;
      for (var c = 0; c < 3; ++c) {
        TestContext.Out.WriteLine($"{name} band {c}: bias {sums[c] / count:+0.00;-0.00}, rms {Math.Sqrt(squares[c] / count):0.0}");
        Assert.That(Math.Sqrt(squares[c] / count), Is.LessThan(rmsBound), $"{name} band {c} rms");
        Assert.That(Math.Abs(sums[c] / count), Is.LessThan(2.0), $"{name} band {c} bias");
      }
      ++checkedFiles;
    }
    Assert.That(checkedFiles, Is.GreaterThan(0), "No 16-bit MG4 file with its source found in the oracle directory.");
  }

  /// <summary>
  /// Indiana's five-band MG4 tiles against their sources. IGIO publishes its 2021-and-later orthophoto tiles as 20:1
  /// MG4 (<c>s3://gisimageryingov/imagerymrsid/statewide/&lt;year&gt;/</c>) beside the uncompressed four-band (R, G, B,
  /// near infrared) GeoTIFFs whose byte size each file's <c>IMAGE::INPUT_FILE_SIZE</c> names
  /// (<c>imageryraw/statewide/&lt;year&gt;/</c>). The files carry the colour transform on bands 0–2 (header bytes
  /// <c>08 0A</c>), the near infrared as band 3 and alpha as band 4, and every kept bit of every coded block of both
  /// tiles named here equals the transform of its source. <c>MRSID_MG4_IN_ORACLE</c> names a directory holding
  /// <c>IN2021_00701998_06.sid</c> and <c>.tif</c> (2021, SPE/06in) and <c>in2026_28222356_03.sid</c> and <c>.tif</c>
  /// (2026, SPW/03in), or one pair. The 2026 file's alpha is not opaque: its encoder made the 22 pixels whose four
  /// source samples are all 255 transparent (<c>IMAGE::MODIFICATIONS</c> <c>INTERPRETED-ALPHA</c>). The rms bounds are
  /// about 1.5 times the errors this decoder measured (rms 5.7, 6.2, 8.1 and 4.5, 4.2, 5.2).
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG4_IN_ORACLE pointing at Indiana's five-band MG4 tiles and their GeoTIFF sources.")]
  [Category("Integration")]
  public void Mg4_ColourInfraredAndAlphaFilesDecodeNearTheirSources() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG4_IN_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG4_IN_ORACLE is not set to an existing directory.");

    var checkedFiles = 0;
    foreach (var (name, rmsBound, interpretedAlpha) in new[] { ("IN2021_00701998_06", 12.0, false), ("in2026_28222356_03", 8.0, true) }) {
      var sidPath = Path.Combine(directory!, name + ".sid");
      var tifPath = Path.Combine(directory!, name + ".tif");
      if (!File.Exists(sidPath) || !File.Exists(tifPath))
        continue;

      var file = MrSidReader.FromBytes(File.ReadAllBytes(sidPath));
      Assert.That((file.Generation, file.BandCount, file.BandCoding), Is.EqualTo((MrSidGeneration.Mg4, 5, MrSidFile.COLOUR_TRANSFORMED_BANDS)), name);
      var decoded = MrSidFile.ToRawImage(file);
      var (source, width, height) = _ReadUncompressedFourSampleTiff(File.ReadAllBytes(tifPath));
      Assert.That((decoded.Format, decoded.Width, decoded.Height), Is.EqualTo((PixelFormat.Rgba32, width, height)), name);
      var squares = new double[3];
      var sums = new double[3];
      var alphaWrong = 0;
      for (var i = 0L; i < (long)width * height; ++i) {
        var white = source[4 * i] == 255 && source[4 * i + 1] == 255 && source[4 * i + 2] == 255 && source[4 * i + 3] == 255;
        if (decoded.PixelData[4 * i + 3] != (interpretedAlpha && white ? 0 : 255))
          ++alphaWrong;
        for (var c = 0; c < 3; ++c) {
          var error = decoded.PixelData[4 * i + c] - source[4 * i + c];
          sums[c] += error;
          squares[c] += (double)error * error;
        }
      }

      Assert.That(alphaWrong, Is.Zero, $"{name}: alpha");
      var count = (double)width * height;
      for (var c = 0; c < 3; ++c) {
        TestContext.Out.WriteLine($"{name} band {c}: bias {sums[c] / count:+0.000;-0.000}, rms {Math.Sqrt(squares[c] / count):0.000}");
        Assert.That(Math.Sqrt(squares[c] / count), Is.LessThan(rmsBound), $"{name} band {c} rms");
        Assert.That(Math.Abs(sums[c] / count), Is.LessThan(0.5), $"{name} band {c} bias");
      }
      ++checkedFiles;
    }
    Assert.That(checkedFiles, Is.GreaterThan(0), "No Indiana MG4 tile with its source found in the oracle directory.");
  }

  /// <summary>The pixels of an uncompressed, stripped, 8-bit, four-sample TIFF, chunky or planar, as Indiana's sources are; chunky order out.</summary>
  private static (byte[] Samples, int Width, int Height) _ReadUncompressedFourSampleTiff(byte[] file) {
    var little = file[0] == 'I';
    ushort U16(long at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan((int)at));
    uint U32(long at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)at));
    var ifd = U32(4);
    int width = 0, height = 0, samples = 0, planar = 1, compression = 1;
    var offsets = new List<long>();
    for (var i = 0; i < U16(ifd); ++i) {
      var entry = ifd + 2 + 12 * i;
      var (tag, type, count) = (U16(entry), U16(entry + 2), U32(entry + 4));
      uint Value(int k) => type == 3
        ? count * 2 <= 4 ? U16(entry + 8 + 2 * k) : U16(U32(entry + 8) + 2 * k)
        : count <= 1 ? U32(entry + 8) : U32(U32(entry + 8) + 4 * k);
      switch (tag) {
        case 256: width = (int)Value(0); break;
        case 257: height = (int)Value(0); break;
        case 259: compression = (int)Value(0); break;
        case 273: for (var k = 0; k < count; ++k) offsets.Add(Value(k)); break;
        case 277: samples = (int)Value(0); break;
        case 284: planar = (int)Value(0); break;
      }
    }

    Assert.That((compression, samples), Is.EqualTo((1, 4)), "uncompressed four-sample TIFF");
    var plane = (long)width * height;
    var result = new byte[plane * 4];
    if (planar == 1) {
      // The strips of these files follow each other without a gap, so the first offset starts the whole raster.
      file.AsSpan((int)offsets[0], result.Length).CopyTo(result);
      return (result, width, height);
    }

    Assert.That(offsets, Has.Count.EqualTo(4), "one strip per plane");
    for (var c = 0; c < 4; ++c)
      for (var i = 0L; i < plane; ++i)
        result[4 * i + c] = file[offsets[c] + i];
    return (result, width, height);
  }

  /// <summary>
  /// Lossy MG3 files against the vendor's decodes of them. North Carolina publishes its 1995–2009 orthophoto tiles as
  /// MrSID beside cloud-optimised GeoTIFFs that GDAL made from those very files (their GDAL metadata carries the
  /// <c>.sid</c>'s own <c>IMAGE__*</c> records), at <c>s3://dit-cgia-gis-data/orthoimagery-program/tiles/&lt;year&gt;/{sids,cogs}/</c>.
  /// The COGs are JPEG-compressed (quality 85, 4:2:0), so they are not compared directly: these decodes, re-encoded
  /// with the COGs' own quantisation tables (libjpeg via Pillow), give every quantised coefficient of every interior
  /// tile checked in the three COGs, 193,069,056 of them, where the midpoint fill this decoder used before matched 92%
  /// of the luminance coefficients of <c>070701</c> and 96% of <c>c2005_0607_005</c>. That comparison needs a JPEG
  /// encoder bit-exact with libjpeg, so the hashes of the decodes it confirmed are held here instead.
  /// <c>MRSID_MG3_VENDOR_ORACLE</c> names a directory holding any of <c>2008/sids/orange/070701.sid</c>,
  /// <c>2007/sids/dare/0505.sid</c> and <c>2005/sids/wake/c2005_0607_005.sid</c>, under their file names.
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG3_VENDOR_ORACLE pointing at North Carolina MG3 tiles.")]
  [Category("Integration")]
  public void Mg3_LossyFilesDecodeLikeTheVendor() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG3_VENDOR_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG3_VENDOR_ORACLE is not set to an existing directory.");

    var checkedFiles = 0;
    foreach (var (name, size, sha256) in new[] {
      ("070701.sid", 10000, "C53AA7C2F14DFB18302C3E854B7661CF62F0A53F1A23F57BFC20C0FB4633D748"),
      ("0505.sid", 10000, "F1DBD30F869C434EDD231905FE5F13369D7DA6D5BFDF759845DA712042A6015E"),
      ("c2005_0607_005.sid", 5000, "A86104B4D3C073004BA6F57C9C0A82859A9857997F4B2620BDF2F12EE0980F50"),
    }) {
      var path = Path.Combine(directory!, name);
      if (!File.Exists(path))
        continue;

      var image = MrSidFile.ToRawImage(MrSidReader.FromBytes(File.ReadAllBytes(path)));
      Assert.That((image.Format, image.Width, image.Height), Is.EqualTo((PixelFormat.Rgb24, size, size)), name);
      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image.PixelData)), Is.EqualTo(sha256), name);
      ++checkedFiles;
    }
    Assert.That(checkedFiles, Is.GreaterThan(0), "No North Carolina MG3 tile found in the oracle directory.");
  }

  /// <summary>
  /// Lossy MG4 (and MG3) files against the vendor's decodes of them. The City of Brampton's ArcGIS Image Server 11.5
  /// (<c>maps1.brampton.ca/image/rest/services/Imagery/BRAM&lt;year&gt;&lt;season&gt;_SID_MOSAIC/ImageServer</c>)
  /// serves mosaics of its 0.1 m orthophoto tiles straight from the <c>.sid</c> files, and its <c>Download</c>
  /// capability hands out those same files (<c>/download?rasterIds=</c>, <c>/file?id=</c>). Rendered with
  /// <c>exportImage</c> in the tile's own EPSG:26917 grid at 0.1 m, nearest neighbour, the raster locked by id, as PNG,
  /// every sample of all three tiles named here, 75,135,060 each, equals this decoder's output, at zero offset from the
  /// georeference stored in the file. The hashes are of those renderings' RGB samples (alpha, where present, is 255
  /// in both). The fall 2024 files are MG4, four bands with the colour transform and alpha (header bytes
  /// <c>08 0A</c>), 7 levels, about 27:1; with the midpoint fill 2^(p−1) this decoder used before, only 44–46% of
  /// their samples agree, with the fill's parity taken from the column instead of the raster index 93–94%. The fall
  /// 2025 file is MG3, three bands, 11 levels. <c>MRSID_MG4_VENDOR_ORACLE</c> names a directory holding any of them
  /// under the server's own paths: <c>2024/Fall/ORTH176000483802024AQM.sid</c>,
  /// <c>2024/Fall/ORTH175935484002024AQM.sid</c> and <c>2025/Fall/ORTH176000483802025AQM.sid</c>.
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_MG4_VENDOR_ORACLE pointing at the City of Brampton's MG4 and MG3 tiles.")]
  [Category("Integration")]
  public void Mg4_LossyFilesDecodeLikeTheVendor() {
    var directory = Environment.GetEnvironmentVariable("MRSID_MG4_VENDOR_ORACLE");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_MG4_VENDOR_ORACLE is not set to an existing directory.");

    var checkedFiles = 0;
    foreach (var (name, generation, sha256) in new[] {
      ("2024/Fall/ORTH176000483802024AQM.sid", MrSidGeneration.Mg4, "7CC3688EF1EEF668F3CEB4C90F66A3B9C8D29C22E248B96E993E356BFA705EE0"),
      ("2024/Fall/ORTH175935484002024AQM.sid", MrSidGeneration.Mg4, "C753E8879AD75EBB18E6A2089278DD412439AC4A30DD5B8E0FF36DF5FCAC211E"),
      ("2025/Fall/ORTH176000483802025AQM.sid", MrSidGeneration.Mg3, "64276C17817F1AD42AE024FC3DBA74B8173D19D513F58AEA9F62C07F73252EF6"),
    }) {
      var path = Path.Combine(directory!, name);
      if (!File.Exists(path))
        continue;

      var file = MrSidReader.FromBytes(File.ReadAllBytes(path));
      Assert.That(file.Generation, Is.EqualTo(generation), name);
      var image = MrSidFile.ToRawImage(file);
      Assert.That((image.Width, image.Height), Is.EqualTo((5004, 5005)), name);
      byte[] rgb;
      if (image.Format == PixelFormat.Rgba32) {
        rgb = new byte[image.PixelData.Length / 4 * 3];
        var opaque = true;
        for (int i = 0, o = 0; i < image.PixelData.Length; i += 4, o += 3) {
          (rgb[o], rgb[o + 1], rgb[o + 2]) = (image.PixelData[i], image.PixelData[i + 1], image.PixelData[i + 2]);
          opaque &= image.PixelData[i + 3] == 255;
        }
        Assert.That(opaque, Is.True, $"{name}: alpha");
      } else {
        Assert.That(image.Format, Is.EqualTo(PixelFormat.Rgb24), name);
        rgb = image.PixelData;
      }

      Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(rgb)), Is.EqualTo(sha256), name);
      ++checkedFiles;
    }
    Assert.That(checkedFiles, Is.GreaterThan(0), "No Brampton tile found in the oracle directory.");
  }

  /// <summary>The full-resolution image of a little-endian, tiled, deflate, chunky 16-bit TIFF, as the New Jersey COGs are.</summary>
  private static (ushort[] Samples, int Width, int Height, int Bands) _ReadDeflateTiledUInt16Tiff(byte[] file) {
    Assert.That(file[0] == 'I' && file[1] == 'I' && BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(2)) == 42, Is.True, "little-endian TIFF");
    var ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
    var tags = new Dictionary<int, long[]>();
    for (int i = 0, count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd)); i < count; ++i) {
      var entry = ifd + 2 + 12 * i;
      var tag = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(entry));
      var type = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(entry + 2));
      var values = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry + 4));
      var size = type switch { 3 => 2, 4 => 4, 16 => 8, _ => 0 };
      if (size == 0)
        continue;
      var at = size * values <= 4 ? entry + 8 : (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(entry + 8));
      tags[tag] = [.. Enumerable.Range(0, values).Select(k => size switch {
        2 => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at + 2 * k)),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4 * k)),
        _ => (long)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(at + 8 * k)),
      })];
    }
    int width = (int)tags[256][0], height = (int)tags[257][0], bands = (int)tags[277][0];
    int tileWidth = (int)tags[322][0], tileHeight = (int)tags[323][0];
    Assert.That((tags[259][0], tags[258][0], tags[284][0]), Is.EqualTo((8L, 16L, 1L)), "deflate, 16-bit, chunky");
    var samples = new ushort[(long)width * height * bands];
    var tilesAcross = (width + tileWidth - 1) / tileWidth;
    var tile = new byte[tileWidth * tileHeight * bands * 2];
    for (var k = 0; k < tags[324].Length; ++k) {
      using (var inflater = new System.IO.Compression.ZLibStream(new MemoryStream(file, (int)tags[324][k], (int)tags[325][k]), System.IO.Compression.CompressionMode.Decompress))
        inflater.ReadExactly(tile);
      var (top, left) = (k / tilesAcross * tileHeight, k % tilesAcross * tileWidth);
      for (var y = 0; y < tileHeight && top + y < height; ++y)
        for (var x = 0; x < tileWidth && left + x < width; ++x)
          for (var c = 0; c < bands; ++c)
            samples[((long)(top + y) * width + left + x) * bands + c] = BinaryPrimitives.ReadUInt16LittleEndian(tile.AsSpan(2 * ((y * tileWidth + x) * bands + c)));
    }
    return (samples, width, height, bands);
  }

  [Test]
  [Category("Unit")]
  public void OtherPicturesNamedSid_AreRefused() {
    byte[][] others = [
      [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01],
      [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, (byte)'I', (byte)'H', (byte)'D', (byte)'R'],
      [(byte)'B', (byte)'M', 0x46, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x36, 0x00, 0x00, 0x00, 0x28, 0x00],
    ];
    foreach (var other in others) {
      var padded = other.Concat(new byte[256]).ToArray();
      Assert.Multiple(() => {
        Assert.Throws<InvalidDataException>(() => MrSidReader.FromBytes(padded));
        Assert.That(MrSidFile.ReadImageInfo(padded), Is.Null);
        Assert.That(FormatRegistry.DetectFromBytes(padded), Is.Not.EqualTo(ImageFormat.MrSid));
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void Mg4_SyntheticLayoutIsRead() {
    var file = MrSidReader.FromBytes(_SyntheticMg4());
    Assert.Multiple(() => {
      Assert.That(file.Generation, Is.EqualTo(MrSidGeneration.Mg4));
      Assert.That((file.Width, file.Height, file.BandCount, file.BitsPerSample, file.LevelCount), Is.EqualTo((8065, 7297, 4, 8, 7)));
      Assert.That(file.Find("IMAGE::ENCODING_APPLICATION")!.Strings, Is.EqualTo(new[] { "GeoExpress 10.0.1.5035" }));
      Assert.That(file.Georeference, Is.EqualTo(new MrSidGeoreference(311773.6408052709, 2779399.375153821, 0.15, -0.15)));
      Assert.That(MrSidFile.ReadImageInfo(_SyntheticMg4())!.Value.ColorMode, Is.EqualTo("4 bands"));
    });
  }

  [Test]
  [Category("Unit")]
  public void Lidar_IsRefusedByName() {
    var data = "msid"u8.ToArray().Concat(new byte[] { 4, 0, 0, 2 }).Concat(new byte[120]).ToArray();
    var refusal = Assert.Throws<NotSupportedException>(() => MrSidReader.FromBytes(data));
    Assert.Multiple(() => {
      Assert.That(refusal!.Message, Does.Contain("MG4 LiDAR"));
      Assert.That(MrSidFile.ReadImageInfo(data), Is.Null);
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.MrSid));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownVersionByte_IsRefusedByName() {
    var data = _Fixture("mercator.sid");
    data[4] = 2;
    Assert.That(Assert.Throws<NotSupportedException>(() => MrSidReader.FromBytes(data))!.Message, Does.Contain("version byte 2"));
  }

  [Test]
  [Category("Unit")]
  public void Mg3_EveryTruncationIsRefused() {
    var data = _Fixture("mercator_new.sid");
    for (var length = 0; length < data.Length; ++length) {
      Assert.Throws<InvalidDataException>(() => MrSidReader.FromSpan(data.AsSpan(0, length)), $"prefix of {length} bytes");
      Assert.DoesNotThrow(() => MrSidFile.ReadImageInfo(data.AsSpan(0, length)));
    }
  }

  [Test]
  [Category("Unit")]
  public void Mg2_EveryTruncationBeforeTheMetadataEndIsRefused() {
    var data = _Fixture("mercator.sid");
    var metadataEnd = data.Length - 4; // FF D2 closes the metadata, FF A1 closes the file
    Assert.That(data[metadataEnd..], Is.EqualTo(new byte[] { 0xFF, 0xD2, 0xFF, 0xA1 }));
    for (var length = 0; length < metadataEnd; ++length) {
      Assert.Throws<InvalidDataException>(() => MrSidReader.FromSpan(data.AsSpan(0, length)), $"prefix of {length} bytes");
      Assert.DoesNotThrow(() => MrSidFile.ReadImageInfo(data.AsSpan(0, length)));
    }
  }

  [TestCase("mercator.sid")]
  [TestCase("mercator_new.sid")]
  [Category("Unit")]
  public void CorruptBytes_FailWithADescriptiveExceptionOrReadAHeader(string name) {
    var original = _Fixture(name);
    var random = new Random(626);
    for (var trial = 0; trial < 3000; ++trial) {
      var data = (byte[])original.Clone();
      for (var flips = random.Next(1, 4); flips > 0; --flips)
        data[random.Next(Math.Min(data.Length, trial % 2 == 0 ? 128 : data.Length))] = (byte)random.Next(256);
      try {
        MrSidReader.FromBytes(data);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      }
      Assert.DoesNotThrow(() => MrSidFile.ReadImageInfo(data));
    }
  }

  [Test]
  [Category("Unit")]
  public void OversizedDimensions_AreRefused() {
    var data = _Fixture("mercator.sid");
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(15), 0xFFFFFFFF);
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => MrSidReader.FromBytes(data));
      Assert.That(MrSidFile.ReadImageInfo(data), Is.Null);
    });

    var mg3 = _Fixture("mercator_new.sid");
    BinaryPrimitives.WriteUInt32BigEndian(mg3.AsSpan(0x1E), 0x80000000);
    Assert.Throws<InvalidDataException>(() => MrSidReader.FromBytes(mg3));
  }

  /// <summary>
  /// A record of two dimensions states a length 4 larger than its key needs, as <c>IMAGE::INPUT_LUT</c> (3×256) of the
  /// USGS <c>atl_grd8bit.sid</c> does: the key still ends at its NUL. Here <c>IMAGE::NO_DATA_VALUE</c> of
  /// <c>mercator.sid</c>, whose metadata ends the file, is rewritten as a 3×1 array.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void TwoDimensionalMetadataRecord_IsRead() {
    var original = _Fixture("mercator.sid");
    var key = Encoding.ASCII.GetString(original).IndexOf("IMAGE::NO_DATA_VALUE", StringComparison.Ordinal);
    var fields = key + "IMAGE::NO_DATA_VALUE".Length + 1;
    var data = new List<byte>(original);
    data.InsertRange(fields + 16, new byte[] { 0, 0, 0, 1 });
    var bytes = data.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(key - 4), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(key - 4)) + 4);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(fields + 8), 2);
    var file = MrSidReader.FromBytes(bytes);
    Assert.Multiple(() => {
      Assert.That(file.Metadata, Has.Count.EqualTo(48));
      Assert.That(file.Find("IMAGE::NO_DATA_VALUE")!.Dimensions, Is.EqualTo(new[] { 3, 1 }));
      Assert.That(file.Find("IMAGE::NO_DATA_VALUE")!.Numbers, Is.EqualTo(new[] { 0.0, 0.0, 0.0 }));
      Assert.That(file.Metadata[^1].Key, Is.EqualTo("IMAGE::EOM"));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownMetadataType_StopsTheWalkAndSaysSo() {
    var data = _Fixture("mercator_new.sid");
    var at = Encoding.ASCII.GetString(data).IndexOf("IMAGE::HEIGHT", StringComparison.Ordinal) + "IMAGE::HEIGHT".Length + 1;
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), 99);
    var file = MrSidReader.FromBytes(data);
    Assert.Multiple(() => {
      Assert.That(file.HasUnreadMetadata, Is.True);
      Assert.That(file.Metadata.Select(static r => r.Key), Does.Not.Contain("IMAGE::HEIGHT").And.Contain("IMAGE::DYNAMIC_RANGE_WINDOW"));
    });
  }

  /// <summary>
  /// Reads every <c>.sid</c> in the directory named by <c>MRSID_CORPUS</c>. The files are not redistributable: the
  /// generation 2 and 3 pictures and the LiDAR file of https://sembiance.com/fileFormatSamples/image/mrSIDImage/, and
  /// <c>UAE_crop1_100to1.sid</c> from LizardTech's sample page, which Extensis' GeoExpress 10.0.1 wrote. GDAL, built
  /// against the Decode SDK, wrote the <c>.aux.xml</c> beside that one; its geotransform is asserted here.
  /// </summary>
  [Test]
  [Explicit("Needs MRSID_CORPUS pointing at a directory of .sid files.")]
  [Category("Integration")]
  public void DecodesTheCorpus() {
    var directory = Environment.GetEnvironmentVariable("MRSID_CORPUS");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("MRSID_CORPUS is not set to an existing directory.");

    var expected = new Dictionary<string, (MrSidGeneration Generation, int Width, int Height, int Bands, int Levels)>(StringComparer.OrdinalIgnoreCase) {
      ["ABACUS.SID"] = (MrSidGeneration.Mg2, 1748, 1472, 3, 3),
      ["cd2cos07i01.sid"] = (MrSidGeneration.Mg2, 431, 338, 3, 4),
      ["EXCHANGE.sid"] = (MrSidGeneration.Mg2, 3180, 4000, 1, 4),
      ["oxford.sid"] = (MrSidGeneration.Mg2, 4942, 5441, 3, 4),
      ["spurn.sid"] = (MrSidGeneration.Mg2, 3811, 2485, 3, 4),
      ["Test.sid"] = (MrSidGeneration.Mg2, 1400, 1400, 3, 4),
      ["U.SID"] = (MrSidGeneration.Mg2, 8305, 5632, 3, 5),
      ["WEST.SID"] = (MrSidGeneration.Mg2, 8400, 6000, 3, 5),
      ["meg_cr20.sid"] = (MrSidGeneration.Mg3, 640, 480, 3, 4),
      ["UAE_crop1_100to1.sid"] = (MrSidGeneration.Mg4, 8065, 7297, 4, 7),
    };

    var seen = 0;
    foreach (var path in Directory.EnumerateFiles(directory!)) {
      var name = Path.GetFileName(path);
      if (!name.EndsWith(".sid", StringComparison.OrdinalIgnoreCase))
        continue;

      var data = File.ReadAllBytes(path);
      if (name.StartsWith("Tetons", StringComparison.OrdinalIgnoreCase)) {
        Assert.Throws<NotSupportedException>(() => MrSidReader.FromBytes(data), name);
        ++seen;
        continue;
      }

      var file = MrSidReader.FromBytes(data);
      var info = MrSidFile.ReadImageInfo(data)!.Value;
      Assert.That((info.Width, info.Height), Is.EqualTo((file.Width, file.Height)), name);
      if (expected.TryGetValue(name, out var want))
        Assert.That((file.Generation, file.Width, file.Height, file.BandCount, file.LevelCount), Is.EqualTo(want), name);
      if (name.Equals("UAE_crop1_100to1.sid", StringComparison.OrdinalIgnoreCase)) {
        Assert.That(file.Georeference!.Value.ToGeoTransform(),
          Is.EqualTo(new[] { 3.1177356580527086e+05, 1.5000000000000099e-01, 0, 2.7793994501538211e+06, 0, -1.5000000000001143e-01 }).Within(1e-6));
        Assert.That(file.Find("IMAGE::FORMAT")!.Strings, Is.EqualTo(new[] { "MrSID/MG4" }));
      }
      ++seen;
    }

    Assert.That(seen, Is.GreaterThan(0), "No .sid file found in the corpus directory.");
    TestContext.Out.WriteLine($"{seen} MrSID files read.");
  }

  /// <summary>The encoder's colour transform: US 7,454,084's lifting factorisation of the YIQ matrix, factors in units of 2⁻¹⁴.</summary>
  private static (int Y, int First, int Second) _ForwardColour(int r, int g, int b) {
    static int Round(long numerator) => (int)((numerator + 8192) >> 14);
    int dr = r - b, dg = g - b;
    var y0 = b + Round(-11469L * dr + 3574L * dg);
    var y1 = dr + Round(6256L * dg);
    var z = dg + Round(-19309L * y1);
    return (y0 + y1, -z, Round(-19637L * z) - y1);
  }

  private static int _RoundHalfEven(int numerator, int denominator) {
    var quotient = (int)Math.Floor((double)numerator / denominator);
    var twice = 2 * (numerator - quotient * denominator);
    return twice > denominator || (twice == denominator && (quotient & 1) != 0) ? quotient + 1 : quotient;
  }

  /// <summary>Forward reversible 5/3 on one line: low samples first, then high, both lifting steps rounding half to even.</summary>
  private static int[] _Forward53(int[] x) {
    var n = x.Length;
    if (n == 1)
      return [x[0]];
    int low = (n + 1) / 2, high = n / 2;
    var d = new int[high];
    for (var i = 0; i < high; ++i)
      d[i] = x[2 * i + 1] - _RoundHalfEven(x[2 * i] + x[2 * i + 2 < n ? 2 * i + 2 : 2 * i], 2);
    var result = new int[n];
    for (var i = 0; i < low; ++i)
      result[i] = x[2 * i] + _RoundHalfEven(d[i > 0 ? i - 1 : 0] + d[i < high ? i : high - 1], 4);
    d.CopyTo(result, low);
    return result;
  }

  /// <summary>
  /// Encodes a lossless MG3 file of three 8-bit bands with every bit-plane raw. It handles only pictures under 128 rows
  /// whose subbands each fit one 64×64 block, so that the block order is the coarsest LL and then, per level from the
  /// coarsest, one LL placeholder, HL, LH and HH.
  /// </summary>
  private static byte[] _SyntheticThreeBandMg3(byte[] rgb, int width, int height, int levels)
    => _SyntheticMg3Or4(rgb, 3, colour: true, width, height, levels, mg4: false, bandCoding: 0);

  /// <summary>
  /// Encodes an MG3 or MG4 file of <paramref name="bands"/> interleaved 8-bit bands with every bit-plane raw, under the
  /// limits of <see cref="_SyntheticThreeBandMg3"/>. <paramref name="colour"/> applies the colour transform to bands
  /// 0–2; <paramref name="bandCoding"/> goes to header bytes 0x32–0x33. Planes below <paramref name="lowestPlane"/>
  /// are cut from every block but the coarsest LL, as a lossy encode cuts them.
  /// </summary>
  private static byte[] _SyntheticMg3Or4(byte[] samples, int bands, bool colour, int width, int height, int levels, bool mg4, ushort bandCoding, int lowestPlane = 0)
    => _SyntheticMg3Or4([.. samples.Select(static b => (int)b)], 8, bands, colour, width, height, levels, mg4, bandCoding, lowestPlane);

  /// <summary>As above, for samples of <paramref name="bitsPerSample"/> bits, coded unshifted as the 16-bit files code them.</summary>
  private static byte[] _SyntheticMg3Or4(int[] samples, int bitsPerSample, int bands, bool colour, int width, int height, int levels, bool mg4, ushort bandCoding, int lowestPlane = 0) {
    // Each band transformed in place, rows first, then columns, per level; then the colour transform per coefficient.
    var coefficients = new int[bands][,];
    for (var band = 0; band < bands; ++band) {
      var a = new int[height, width];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          a[y, x] = samples[bands * (y * width + x) + band];
      for (int level = 0, h = height, w = width; level < levels; ++level, h = (h + 1) / 2, w = (w + 1) / 2) {
        for (var y = 0; y < h; ++y) {
          var line = _Forward53([.. Enumerable.Range(0, w).Select(x => a[y, x])]);
          for (var x = 0; x < w; ++x)
            a[y, x] = line[x];
        }
        for (var x = 0; x < w; ++x) {
          var line = _Forward53([.. Enumerable.Range(0, h).Select(y => a[y, x])]);
          for (var y = 0; y < h; ++y)
            a[y, x] = line[y];
        }
      }
      coefficients[band] = a;
    }

    if (colour)
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          (coefficients[0][y, x], coefficients[1][y, x], coefficients[2][y, x])
            = _ForwardColour(coefficients[0][y, x], coefficients[1][y, x], coefficients[2][y, x]);

    // Block slots as (top, left, rows, columns) in the in-place layout; null for an LL placeholder.
    var inputs = new List<(int Rows, int Columns)>();
    for (int level = 0, h = height, w = width; level < levels; ++level, h = (h + 1) / 2, w = (w + 1) / 2)
      inputs.Add((h, w));
    var slots = new List<(int Top, int Left, int Rows, int Columns)?> { (0, 0, (inputs[^1].Rows + 1) / 2, (inputs[^1].Columns + 1) / 2) };
    for (var level = levels; level >= 1; --level) {
      var (h, w) = inputs[level - 1];
      int lowRows = (h + 1) / 2, lowColumns = (w + 1) / 2;
      slots.Add(null);
      slots.Add((0, lowColumns, lowRows, w / 2));
      slots.Add((lowRows, 0, h / 2, lowColumns));
      slots.Add((lowRows, lowColumns, h / 2, w / 2));
    }

    var data = new List<byte>();
    var index = new List<byte>();
    var planeCount = 0;
    var skip = 0;
    void Number(int flags, int value) {
      index.Add((byte)(flags | (value & 0x1F) | (value >= 32 ? 0x20 : 0)));
      for (value >>= 5; value > 0; value >>= 7)
        index.Add((byte)((value & 0x7F) | (value >= 128 ? 0x80 : 0)));
    }

    foreach (var slot in slots)
      for (var band = 0; band < bands; ++band) {
        if (slot is not { } block) {
          skip += 32;
          continue;
        }

        var magnitude = new int[block.Rows, block.Columns];
        var negative = new bool[block.Rows, block.Columns];
        var largest = 0;
        for (var y = 0; y < block.Rows; ++y)
          for (var x = 0; x < block.Columns; ++x) {
            var value = coefficients[band][block.Top + y, block.Left + x];
            magnitude[y, x] = Math.Abs(value);
            negative[y, x] = value < 0;
            largest = Math.Max(largest, magnitude[y, x]);
          }

        var top = largest == 0 ? -1 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)largest);
        // The coarsest LL, the only block at (0, 0), stays lossless, as it does in every lossy file seen.
        var bottom = block is { Top: 0, Left: 0 } ? 0 : Math.Min(lowestPlane, top + 1);
        skip += 31 - top;
        var significant = new bool[block.Rows, block.Columns];
        int Sign(int y, int x) => y < 0 || x < 0 || y >= block.Rows || x >= block.Columns || !significant[y, x] ? 0 : negative[y, x] ? -1 : 1;
        for (var bit = top; bit >= bottom; --bit) {
          var decisions = new List<bool>();
          for (var y = 0; y < block.Rows; ++y)
            for (var x = 0; x < block.Columns; ++x) {
              var set = ((magnitude[y, x] >> bit) & 1) != 0;
              decisions.Add(set);
              if (significant[y, x] || !set)
                continue;

              // The sign is stored XORed with the prediction of T.800 Table D.3.
              var horizontal = Math.Sign(Sign(y, x - 1) + Sign(y, x + 1));
              var vertical = Math.Sign(Sign(y - 1, x) + Sign(y + 1, x));
              decisions.Add(negative[y, x] ^ (horizontal < 0 || (horizontal == 0 && vertical < 0)));
              significant[y, x] = true;
            }

          var bytes = new byte[(decisions.Count + 7) / 8];
          for (var i = 0; i < decisions.Count; ++i)
            if (decisions[i])
              bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
          if (skip > 0)
            Number(0, skip);
          skip = 0;
          Number(0xC0, bytes.Length);
          data.AddRange([0, 0]);
          data.AddRange(bytes);
          ++planeCount;
        }
        skip += bottom;
      }
    if (skip > 0)
      Number(0, skip);

    var field = new byte[8];
    var payload = new List<byte> { 1, 2 };
    BinaryPrimitives.WriteUInt64BigEndian(field, (ulong)planeCount);
    payload.AddRange(field);
    BinaryPrimitives.WriteUInt64BigEndian(field, (ulong)(18 + data.Count));
    payload.AddRange(field);
    payload.AddRange(data);
    payload.AddRange(index);

    var header = new byte[0x3A];
    "msid"u8.CopyTo(header);
    header[4] = 3;
    header[5] = (byte)(mg4 ? 4 : 0);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x1A), (uint)width);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x1E), (uint)height);
    header[0x22] = (byte)levels;
    header[0x24] = (byte)bands;
    header[0x28] = (byte)bitsPerSample;
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x32), bandCoding);

    // MG3 files seen use a 04 03 codestream box, MG4 files 44 03 00 01; both end in a 64-bit payload length.
    byte[] box = mg4 ? [0x44, 0x03, 0x00, 0x01, 0, 0, 0, 0, 0, 0, 0, 0] : [0x04, 0x03, 0, 0, 0, 0, 0, 0, 0, 0];
    BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(box.Length - 8), (ulong)payload.Count);
    return [.. header, .. box, .. payload];
  }

  /// <summary>A generation 4 file in the layout GeoExpress 10 writes: header, codestream box, metadata box, georeference box.</summary>
  private static byte[] _SyntheticMg4() {
    var bytes = new List<byte>();
    var header = new byte[0x3A];
    "msid"u8.CopyTo(header);
    header[4] = 3;
    header[5] = 4;
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x1A), 8065);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0x1E), 7297);
    header[0x22] = 7;
    header[0x24] = 4;
    header[0x28] = 8;
    bytes.AddRange(header);

    void U32(uint value) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, value); bytes.AddRange(b); }
    void U64(ulong value) { var b = new byte[8]; BinaryPrimitives.WriteUInt64BigEndian(b, value); bytes.AddRange(b); }
    void F64(double value) { var b = new byte[8]; BinaryPrimitives.WriteDoubleBigEndian(b, value); bytes.AddRange(b); }

    bytes.AddRange([0x44, 0x03, 0x00, 0x01]);
    U64(4);
    bytes.AddRange([1, 2, 3, 4]);

    var records = new List<byte>();
    void Record(string key, uint type, byte[] value, uint count = 1) {
      var b = new byte[4];
      BinaryPrimitives.WriteUInt32BigEndian(b, (uint)key.Length + 16);
      records.AddRange(b);
      records.AddRange(Encoding.ASCII.GetBytes(key));
      records.Add(0);
      foreach (var field in new[] { type, count, 1u, count }) {
        BinaryPrimitives.WriteUInt32BigEndian(b, field);
        records.AddRange(b);
      }
      records.AddRange(value);
    }

    Record("IMAGE::SOM", 2, [0, 1]);
    Record("IMAGE::ENCODING_APPLICATION", 5, [.. Encoding.ASCII.GetBytes("GeoExpress 10.0.1.5035"), 0]);
    Record("IMAGE::FORMAT", 5, [.. Encoding.ASCII.GetBytes("MrSID/MG4"), 0]);
    Record("IMAGE::EOM", 2, [0, 1]);
    records.AddRange([0xFF, 0xFF, 0xFF, 0xFF]);

    bytes.AddRange([0x02, 0x43, 0x01]);
    U64((ulong)records.Count + 8);
    U32((uint)records.Count + 4);
    bytes.AddRange([0x00, 0x01, 0x00, 0x00]);
    bytes.AddRange(records);

    bytes.AddRange([0x02, 0x43, 0x03]);
    U64(53);
    U32(49);
    bytes.Add(1);
    foreach (var value in new[] { 311773.6408052709, 2779399.375153821, 312983.2408052709, 2778304.975153821, 0.15, -0.15 })
      F64(value);

    return [.. bytes];
  }
}
