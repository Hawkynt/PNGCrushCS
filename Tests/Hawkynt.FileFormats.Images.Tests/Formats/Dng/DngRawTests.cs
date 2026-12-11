using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.CameraRaw;
using FileFormat.CameraRaw.Tests;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.JpegXl;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Dng.Tests;

/// <summary>
/// Compressed, tiled and LinearRaw DNG: every compression the specification defines, the levels and
/// geometry tags, the opcode lists, and the raw writer — each against LibRaw where LibRaw can say.
/// </summary>
/// <remarks>
/// Fixtures are assembled here: the writer produces uncompressed and lossless-JPEG files, and the
/// compressions the writer does not produce (Deflate integer and floating point, lossy JPEG,
/// JPEG XL) are built tile by tile with <see cref="RawTiffBuilder"/>. LibRaw's <c>unprocessed_raw</c>
/// checks every colour-filter file sample for sample. Real camera files are compared by the
/// explicit corpus test.
/// </remarks>
[TestFixture]
public sealed class DngRawTests {

  /// <summary>A Bayer mosaic with structure in every direction and values over the whole 12-bit range.</summary>
  private static CameraRawSensor _Bayer(int width, int height, int bits = 12, byte[]? pattern = null) {
    var samples = new ushort[width * height];
    var max = (1 << bits) - 1;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        samples[y * width + x] = (ushort)((x * 37 + y * 101 + (x * y) % 61 + (x ^ y) * 7) % (max + 1));

    return new() {
      Width = width,
      Height = height,
      Samples = samples,
      BitsPerSample = bits,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = pattern ?? [0, 1, 1, 2],
      BlackLevels = [64, 65, 66, 67],
      WhiteLevel = max,
      WhiteBalance = [2.0f, 1.0f, 1.5f],
    };
  }

  private static DngFile _Read(byte[] bytes) => DngReader.FromBytes(bytes);

  // ============================================================================================
  // Writer round trips, checked by LibRaw
  // ============================================================================================

  [TestCase(DngCompression.Uncompressed, 64, 48)]
  [TestCase(DngCompression.LosslessJpeg, 64, 48)]
  [TestCase(DngCompression.LosslessJpeg, 301, 203)]
  [TestCase(DngCompression.LosslessJpeg, 1, 1)]
  [TestCase(DngCompression.Uncompressed, 3, 5)]
  [Category("Unit")]
  public void Writer_ColourFilter_ReadsBackExactly(DngCompression compression, int width, int height) {
    var sensor = _Bayer(width, height);
    var bytes = DngWriter.ToBytes(DngFile.FromSensor(sensor, compression, "Test Camera"));
    var read = _Read(bytes);

    Assert.That(read.Sensor, Is.Not.Null);
    Assert.That(read.Sensor!.Samples, Is.EqualTo(sensor.Samples));
    Assert.That(read.Sensor.CfaPattern, Is.EqualTo(sensor.CfaPattern));
    Assert.That(read.Sensor.BlackLevels, Is.EqualTo(sensor.BlackLevels));
    Assert.That(read.Sensor.WhiteLevel, Is.EqualTo(sensor.WhiteLevel));
    Assert.That(read.SourceCompression, Is.EqualTo(compression == DngCompression.Uncompressed ? 1 : 7));
    Assert.That(read.CameraModel, Is.EqualTo("Test Camera"));
  }

  [TestCase(DngCompression.Uncompressed)]
  [TestCase(DngCompression.LosslessJpeg)]
  [Category("Conformance")]
  public void Writer_ColourFilter_LibRawReadsTheSameSamples(DngCompression compression) {
    var sensor = _Bayer(301, 203, 14, [1, 2, 0, 1]);
    var bytes = DngWriter.ToBytes(DngFile.FromSensor(sensor, compression, "Test Camera"));

    var theirs = LibRawOracle.Unprocessed(bytes, ".dng");
    if (theirs == null)
      Assert.Inconclusive("LibRaw would not decode the file.");

    Assert.That(theirs!.Value.Width, Is.EqualTo(sensor.Width));
    Assert.That(theirs.Value.Height, Is.EqualTo(sensor.Height));
    Assert.That(theirs.Value.Samples, Is.EqualTo(sensor.Samples));
  }

  [Test]
  [Category("Unit")]
  public void Writer_LinearRaw_LosslessJpeg_ReadsBackExactly() {
    const int width = 70, height = 33;
    var samples = new ushort[width * height * 3];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (ushort)(i * 977 % 16384);

    var sensor = new CameraRawSensor { Width = width, Height = height, Channels = 3, Samples = samples, BitsPerSample = 14, BlackLevels = [10, 11, 12], WhiteLevel = 16383 };
    var read = _Read(DngWriter.ToBytes(DngFile.FromSensor(sensor)));

    Assert.That(read.Photometric, Is.EqualTo(DngPhotometric.LinearRaw));
    Assert.That(read.Sensor!.Channels, Is.EqualTo(3));
    Assert.That(read.Sensor.Samples, Is.EqualTo(samples));
    Assert.That(read.Sensor.BlackLevels, Is.EqualTo(new[] { 10, 11, 12 }));
  }

  [Test]
  [Category("Unit")]
  public void Writer_ActiveArea_RoundTripsAsTheCrop() {
    var sensor = _Bayer(40, 30);
    sensor = new() {
      Width = sensor.Width, Height = sensor.Height, Samples = sensor.Samples, BitsPerSample = 12,
      CfaWidth = 2, CfaHeight = 2, CfaPattern = sensor.CfaPattern, BlackLevels = [64], WhiteLevel = 4095,
      CropLeft = 4, CropTop = 2, CropWidth = 31, CropHeight = 25,
    };

    var read = _Read(DngWriter.ToBytes(DngFile.FromSensor(sensor)));

    Assert.That(read.Sensor!.Crop, Is.EqualTo((4, 2, 31, 25)));
    Assert.That((read.Width, read.Height), Is.EqualTo((31, 25)));
  }

  [Test]
  [Category("Unit")]
  public void Cfa16Picture_SavesAsAColourFilterDng() {
    var sensor = _Bayer(16, 12);
    var pixels = new byte[sensor.Samples.Length * 2];
    for (var i = 0; i < sensor.Samples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i * 2), sensor.Samples[i]);

    var picture = new RawImage { Width = 16, Height = 12, Format = PixelFormat.Cfa16, PixelData = pixels, CfaInfo = new(RawCfaPattern.Grbg, 12) };
    var read = _Read(DngWriter.ToBytes(DngFile.FromRawImage(picture)));

    Assert.That(read.Sensor!.Samples, Is.EqualTo(sensor.Samples));
    Assert.That(read.Sensor.CfaPattern, Is.EqualTo(new byte[] { 1, 0, 2, 1 }));
  }

  // ============================================================================================
  // Compressions the writer does not produce
  // ============================================================================================

  /// <summary>A CFA DNG whose raw image is in tiles the caller encodes.</summary>
  private static byte[] _TiledCfa(int width, int height, int tile, int bits, ushort compression, Func<int, int, byte[]> encodeTile,
      ushort predictor = 1, ushort sampleFormat = 1, double whiteLevel = -1, ushort photometric = 32803, int spp = 1) {
    var builder = new RawTiffBuilder();
    var ifd = builder.Add();
    var across = (width + tile - 1) / tile;
    var down = (height + tile - 1) / tile;
    var tiles = new byte[across * down][];
    for (var t = 0; t < tiles.Length; ++t)
      tiles[t] = encodeTile(t % across * tile, t / across * tile);

    // Tiles go after the directory, one after another; the offsets are worked out once the
    // directory's size is known, by building twice.
    byte[] Build(uint[] offsets) {
      var b = new RawTiffBuilder();
      var d = b.Add();
      d.Set(254, new uint[] { 0 })
        .Set(256, new uint[] { (uint)width })
        .Set(257, new uint[] { (uint)height })
        .Set(258, Enumerable.Repeat((ushort)bits, spp).ToArray())
        .Set(259, new[] { compression })
        .Set(262, new[] { photometric })
        .Set(277, new[] { (ushort)spp })
        .Set(317, new[] { predictor })
        .Set(322, new uint[] { (uint)tile })
        .Set(323, new uint[] { (uint)tile })
        .Set(324, offsets)
        .Set(325, tiles.Select(static x => (uint)x.Length).ToArray())
        .Set(339, Enumerable.Repeat(sampleFormat, spp).ToArray())
        .Set(50706, new byte[] { 1, 7, 0, 0 })
        .Set(50708, "Synthetic");
      if (photometric == 32803)
        d.Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 });
      if (whiteLevel >= 0)
        d.Set(50717, new[] { ((uint)Math.Round(whiteLevel * 1000), 1000u) });
      return b.Build();
    }

    var probe = Build(new uint[tiles.Length]);
    var offsets = new uint[tiles.Length];
    var at = (uint)probe.Length;
    for (var t = 0; t < tiles.Length; ++t) {
      offsets[t] = at;
      at += (uint)tiles[t].Length;
    }

    var head = Build(offsets);
    Assert.That(head.Length, Is.EqualTo(probe.Length));
    return head.Concat(tiles.SelectMany(static x => x)).ToArray();
  }

  private static byte[] _Zlib(byte[] raw) {
    using var output = new MemoryStream();
    using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      z.Write(raw);
    return output.ToArray();
  }

  [TestCase((ushort)1)]
  [TestCase((ushort)2)]
  [TestCase((ushort)34892)]
  [TestCase((ushort)34893)]
  [Category("Unit")]
  public void Deflate_IntegerPredictors_DecodeExactly(ushort predictor) {
    var sensor = _Bayer(40, 24, 16);
    const int tile = 16;
    var stride = predictor switch { 2 => 1, 34892 => 2, 34893 => 4, _ => 0 };
    var bytes = _TiledCfa(40, 24, tile, 16, 8, (tx, ty) => {
      var raw = new byte[tile * tile * 2];
      for (var y = 0; y < tile; ++y) {
        var row = new int[tile];
        for (var x = 0; x < tile; ++x)
          row[x] = sensor.Samples[Math.Min(ty + y, 23) * 40 + Math.Min(tx + x, 39)];
        for (var x = tile - 1; x >= stride && stride > 0; --x)
          row[x] = (row[x] - row[x - stride]) & 0xFFFF;
        for (var x = 0; x < tile; ++x)
          BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan((y * tile + x) * 2), (ushort)row[x]);
      }
      return _Zlib(raw);
    }, predictor);

    var read = _Read(bytes);
    Assert.That(read.Sensor!.Samples, Is.EqualTo(sensor.Samples));
    Assert.That(read.Sensor.Codec, Does.Contain("Deflate"));
  }

  [TestCase(32, (ushort)34894)]
  [TestCase(32, (ushort)34895)]
  [TestCase(16, (ushort)34894)]
  [TestCase(24, (ushort)3)]
  [Category("Unit")]
  public void Deflate_FloatingPoint_DecodesAgainstTheWhiteLevel(int bits, ushort predictor) {
    const int width = 20, height = 10, tile = 16;
    float Value(int x, int y) => (x * 13 + y * 7) % 64 / 64f;
    var bytesPerSample = bits / 8;
    var factor = predictor switch { 3 => 1, 34894 => 2, _ => 4 };
    var bytes = _TiledCfa(width, height, tile, bits, 8, (tx, ty) => {
      var raw = new byte[tile * tile * bytesPerSample];
      for (var y = 0; y < tile; ++y) {
        var row = new byte[tile * bytesPerSample];
        for (var x = 0; x < tile; ++x) {
          var f = Value(Math.Min(tx + x, width - 1), Math.Min(ty + y, height - 1));
          var be = bits switch {
            16 => BitConverter.GetBytes(BitConverter.HalfToUInt16Bits((Half)f)).Reverse().ToArray(),
            24 => _Float24Bytes(f),
            _ => BitConverter.GetBytes(BitConverter.SingleToInt32Bits(f)).Reverse().ToArray(),
          };
          for (var b = 0; b < bytesPerSample; ++b)
            row[b * tile + x] = be[b]; // byte-shuffled, most significant first
        }
        for (var i = row.Length - 1; i >= factor; --i)
          row[i] = (byte)(row[i] - row[i - factor]);
        row.CopyTo(raw, y * row.Length);
      }
      return _Zlib(raw);
    }, predictor, sampleFormat: 3, whiteLevel: 1.0);

    var read = _Read(bytes);
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        Assert.That(read.Sensor![x, y], Is.EqualTo((ushort)Math.Round(Value(x, y) * 65535)).Within(1), $"({x}, {y})");
    Assert.That(read.Sensor!.WhiteLevel, Is.EqualTo(65535));
  }

  /// <summary>DNG's 24-bit float (sign, 7-bit exponent biased 64, 16-bit mantissa), most significant byte first.</summary>
  private static byte[] _Float24Bytes(float f) {
    if (f == 0)
      return [0, 0, 0];
    var bits = BitConverter.SingleToInt32Bits(f);
    var exponent = ((bits >> 23) & 0xFF) - 127 + 64;
    var mantissa = (bits >> 7) & 0xFFFF;
    var value = (bits >>> 31) << 23 | exponent << 16 | mantissa;
    return [(byte)(value >> 16), (byte)(value >> 8), (byte)value];
  }

  [Test]
  [Category("Unit")]
  public void LossyJpeg_LinearRaw_DecodesWithinJpegTolerance() {
    const int width = 48, height = 32, tile = 16;
    byte Value(int x, int y, int c) => (byte)(64 + (x * 2 + y + c * 20) % 128);
    var bytes = _TiledCfa(width, height, tile, 8, 34892, (tx, ty) => {
      var rgb = new byte[tile * tile * 3];
      for (var y = 0; y < tile; ++y)
        for (var x = 0; x < tile; ++x)
          for (var c = 0; c < 3; ++c)
            rgb[(y * tile + x) * 3 + c] = Value(tx + x, ty + y, c);
      return JpegWriter.LossyEncode(rgb, tile, tile, 98, JpegMode.Baseline, JpegSubsampling.Chroma444, true, false);
    }, photometric: 34892, spp: 3);

    var read = _Read(bytes);
    var worst = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c)
          worst = Math.Max(worst, Math.Abs(read.Sensor!.Samples[(y * width + x) * 3 + c] - Value(x, y, c)));

    Assert.That(worst, Is.LessThanOrEqualTo(6), "quality 98, 4:4:4: a baseline JPEG stays within a few levels");
    Assert.That(read.Sensor!.Codec, Does.Contain("lossy JPEG"));
  }

  [Test]
  [Category("Unit")]
  public void JpegXl_ColourFilter_DecodesExactly() {
    var sensor = _Bayer(40, 24, 16);
    const int tile = 32;
    var bytes = _TiledCfa(40, 24, tile, 16, 52546, (tx, ty) => {
      var pixels = new byte[tile * tile * 2];
      for (var y = 0; y < tile; ++y)
        for (var x = 0; x < tile; ++x)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan((y * tile + x) * 2), sensor.Samples[Math.Min(ty + y, 23) * 40 + Math.Min(tx + x, 39)]);
      return JpegXlWriter.ToBytes(new JpegXlFile { Width = tile, Height = tile, ComponentCount = 1, BitsPerSample = 16, PixelData = pixels });
    });

    var read = _Read(bytes);
    Assert.That(read.Sensor!.Samples, Is.EqualTo(sensor.Samples));
    Assert.That(read.Sensor.Codec, Does.Contain("JPEG XL"));
  }

  // ============================================================================================
  // Levels and geometry
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void LinearizationTable_IsAppliedToTheSamples() {
    var builder = new RawTiffBuilder();
    var strip = new byte[4 * 2];
    for (var i = 0; i < 4; ++i)
      strip[i * 2] = (byte)(i * 2); // 16-bit little-endian samples 0, 2, 4, 6
    builder.Add()
      .Set(254, new uint[] { 0 }).Set(256, new uint[] { 2 }).Set(257, new uint[] { 2 })
      .Set(258, new ushort[] { 16 }).Set(259, new ushort[] { 1 }).Set(262, new ushort[] { 32803 })
      .Set(273, new RawTiffBuilder.Blob(strip)).Set(277, new ushort[] { 1 }).Set(278, new uint[] { 2 })
      .Set(279, new uint[] { 8 }).Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 })
      .Set(50706, new byte[] { 1, 4, 0, 0 }).Set(50708, "Synthetic")
      .Set(50712, new ushort[] { 0, 100, 200, 300, 400, 500, 600 });

    var read = _Read(builder.Build());
    Assert.That(read.Sensor!.Samples, Is.EqualTo(new ushort[] { 0, 200, 400, 600 }));
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheFullDecode() {
    var sensor = _Bayer(301, 203);
    sensor = new() {
      Width = 301, Height = 203, Samples = sensor.Samples, BitsPerSample = 12, CfaWidth = 2, CfaHeight = 2,
      CfaPattern = sensor.CfaPattern, BlackLevels = [64], WhiteLevel = 4095, CropLeft = 3, CropTop = 5, CropWidth = 290, CropHeight = 190,
    };
    var bytes = DngWriter.ToBytes(DngFile.FromSensor(sensor));
    var info = DngFile.ReadImageInfo(bytes);
    var full = _Read(bytes);

    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((full.Width, full.Height)));
    Assert.That(info.Value.Compression, Is.EqualTo(full.Sensor!.Codec));
  }

  [Test]
  [Category("Unit")]
  public void Detection_FindsAWrittenRawDng() {
    var bytes = DngWriter.ToBytes(DngFile.FromSensor(_Bayer(32, 32)));
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Dng));
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Truncated_LosslessJpegDng_IsRefused() {
    var bytes = DngWriter.ToBytes(DngFile.FromSensor(_Bayer(301, 203)));
    var cut = bytes[..(bytes.Length - 2000)];
    Assert.Throws<InvalidDataException>(() => _Read(cut));
  }

  [Test]
  [Category("Unit")]
  public void OversizedDimensions_AreRefusedBeforeAllocating() {
    var builder = new RawTiffBuilder();
    builder.Add()
      .Set(254, new uint[] { 0 }).Set(256, new uint[] { 1_000_000 }).Set(257, new uint[] { 1_000_000 })
      .Set(258, new ushort[] { 16 }).Set(259, new ushort[] { 7 }).Set(262, new ushort[] { 32803 })
      .Set(273, new RawTiffBuilder.Blob(new byte[16])).Set(279, new uint[] { 16 })
      .Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 })
      .Set(50706, new byte[] { 1, 4, 0, 0 });

    var ex = Assert.Throws<InvalidDataException>(() => _Read(builder.Build()));
    Assert.That(ex!.Message, Does.Contain("larger than any sensor"));
  }

  [Test]
  [Category("Unit")]
  public void UnknownNonOptionalOpcode_IsRefusedByName() {
    var list = new byte[4 + 16];
    BinaryPrimitives.WriteUInt32BigEndian(list, 1);
    BinaryPrimitives.WriteUInt32BigEndian(list.AsSpan(4), 99);
    var image = new DngStageImage(new float[4], 2, 2, 1);
    var ex = Assert.Throws<NotSupportedException>(() => DngOpcodes.Apply(list, image));
    Assert.That(ex!.Message, Does.Contain("opcode 99"));
  }

  // ============================================================================================
  // Opcodes
  // ============================================================================================

  /// <summary>Assembles an opcode list from (id, parameters) pairs.</summary>
  private static byte[] _Opcodes(params (uint Id, byte[] Parameters)[] opcodes) {
    using var stream = new MemoryStream();
    void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); stream.Write(b); }
    U32((uint)opcodes.Length);
    foreach (var (id, parameters) in opcodes) {
      U32(id);
      U32(0x01030000);
      U32(0);
      U32((uint)parameters.Length);
      stream.Write(parameters);
    }
    return stream.ToArray();
  }

  private sealed class Params {
    private readonly MemoryStream _stream = new();
    public Params U32(params uint[] values) { foreach (var v in values) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); this._stream.Write(b); } return this; }
    public Params F64(params double[] values) { foreach (var v in values) { var b = new byte[8]; BinaryPrimitives.WriteDoubleBigEndian(b, v); this._stream.Write(b); } return this; }
    public Params F32(params float[] values) { foreach (var v in values) { var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, v); this._stream.Write(b); } return this; }
    public byte[] Bytes => this._stream.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void GainMap_InterpolatesBetweenItsSamples() {
    // A 1x2 map over the whole image: gain 1 at the left edge, 3 at the right.
    var gainMap = new Params()
      .U32(0, 0, 4, 9, 0, 1, 1, 1) // area: top, left, bottom, right, plane, planes, row pitch, column pitch
      .U32(1, 2)                   // map points V, H
      .F64(1, 1, 0, 0)             // spacing V, H; origin V, H
      .U32(1)                      // map planes
      .F32(1f, 3f).Bytes;
    var image = new DngStageImage(Enumerable.Repeat(0.25f, 36).ToArray(), 9, 4, 1);

    DngOpcodes.Apply(_Opcodes((9, gainMap)), image);

    // Pixel centres sit at (x + 0.5) / 9 of the width; the gain rises linearly from 1 to 3.
    for (var x = 0; x < 9; ++x)
      Assert.That(image.At(x, 2, 0), Is.EqualTo(0.25f * (1 + 2 * (x + 0.5f) / 9)).Within(1e-5), $"x = {x}");
  }

  [Test]
  [Category("Unit")]
  public void WarpRectilinear_IdentityLeavesThePictureAlone_AndScalingMovesIt() {
    var pixels = Enumerable.Range(0, 11 * 11).Select(static i => (float)i).ToArray();
    var image = new DngStageImage(pixels.ToArray(), 11, 11, 1);
    DngOpcodes.Apply(_Opcodes((1, new Params().U32(1).F64(1, 0, 0, 0, 0, 0).F64(0.5, 0.5).Bytes)), image);
    Assert.That(image.Pixels, Is.EqualTo(pixels).Within(1e-4));

    // kr0 = 0.5 samples every output pixel from halfway to the centre: a two-fold zoom.
    var zoomed = new DngStageImage(pixels.ToArray(), 11, 11, 1);
    DngOpcodes.Apply(_Opcodes((1, new Params().U32(1).F64(0.5, 0, 0, 0, 0, 0).F64(0.5, 0.5).Bytes)), zoomed);
    Assert.That(zoomed.At(0, 0, 0), Is.EqualTo(2.5f * 11 + 2.5f).Within(1e-3)); // sampled at (2.5, 2.5)
    Assert.That(zoomed.At(5, 5, 0), Is.EqualTo(pixels[5 * 11 + 5]).Within(1e-4));
  }

  [Test]
  [Category("Unit")]
  public void FixBadPixelsList_ReplacesWithSameColourNeighbours() {
    var pixels = Enumerable.Repeat(10f, 49).ToArray();
    pixels[3 * 7 + 3] = 1000f;
    var image = new DngStageImage(pixels, 7, 7, 1);
    DngOpcodes.Apply(_Opcodes((5, new Params().U32(0, 1, 0).U32(3, 3).Bytes)), image);
    Assert.That(image.At(3, 3, 0), Is.EqualTo(10f));
  }

  [Test]
  [Category("Unit")]
  public void MapPolynomial_And_ScalePerRow_Apply() {
    var image = new DngStageImage(Enumerable.Repeat(0.5f, 6).ToArray(), 3, 2, 1);
    DngOpcodes.Apply(_Opcodes(
      (8, new Params().U32(0, 0, 2, 3, 0, 1, 1, 1).U32(2).F64(0.1, 0.5, 1.0).Bytes),  // 0.1 + 0.5v + v²
      (12, new Params().U32(0, 0, 2, 3, 0, 1, 1, 1).U32(2).F32(1f, 2f).Bytes)), image);
    Assert.That(image.At(0, 0, 0), Is.EqualTo(0.6f).Within(1e-6));
    Assert.That(image.At(2, 1, 0), Is.EqualTo(1.2f).Within(1e-6));
  }

  // ============================================================================================
  // Real files
  // ============================================================================================

  /// <summary>
  /// Every DNG in <c>CAMERA_RAW_CORPUS</c>: colour-filter files sample for sample against
  /// <c>unprocessed_raw</c>; LinearRaw files against a harness that dumps LibRaw's color4 image
  /// (<c>LIBRAW_RAWDUMP</c>, a 30-line C program over libraw's public API), exact for lossless and
  /// within JPEG tolerance for lossy.
  /// </summary>
  [Test]
  [Explicit("Needs a corpus of real DNG files in CAMERA_RAW_CORPUS.")]
  [Category("Regression")]
  public void Corpus_MatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".dng").ToList();
    if (files.Count == 0)
      Assert.Inconclusive($"Set {LibRawOracle.CorpusVariable} to a folder of DNG files.");

    var failures = files.Select(_CheckCorpusFile).Where(static f => f != null).ToList();
    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }

  /// <summary>LibRaw's lossy-DNG load curve: 8-bit value to 16 bits through each plane's MapPolynomial, truncated.</summary>
  private static int[][] _LossyCurves(byte[] opcodeList2) {
    var curves = new int[3][];
    for (var c = 0; c < 3; ++c)
      curves[c] = Enumerable.Range(0, 256).ToArray();
    if (opcodeList2.Length < 4)
      return curves;

    var count = BinaryPrimitives.ReadUInt32BigEndian(opcodeList2);
    var at = 4;
    for (var n = 0; n < count && at + 16 <= opcodeList2.Length; ++n) {
      var id = BinaryPrimitives.ReadUInt32BigEndian(opcodeList2.AsSpan(at));
      var size = (int)BinaryPrimitives.ReadUInt32BigEndian(opcodeList2.AsSpan(at + 12));
      var p = opcodeList2.AsSpan(at + 16, size);
      at += 16 + size;
      if (id != 8)
        continue;

      var plane = (int)BinaryPrimitives.ReadUInt32BigEndian(p[16..]);
      var degree = (int)BinaryPrimitives.ReadUInt32BigEndian(p[32..]);
      if (plane > 2)
        continue;
      for (var v = 0; v < 256; ++v) {
        var total = 0.0;
        for (var j = 0; j <= degree; ++j)
          total += BinaryPrimitives.ReadDoubleBigEndian(p[(36 + j * 8)..]) * Math.Pow(v / 255.0, j);
        curves[plane][v] = (ushort)(total * 0xFFFF);
      }
    }
    return curves;
  }

  private static string? _CheckCorpusFile(string path) {
    var name = Path.GetFileName(path);
    DngFile ours;
    try {
      ours = DngReader.FromFile(new FileInfo(path));
    } catch (Exception ex) {
      return $"{name}: {ex.GetType().Name}: {ex.Message}";
    }

    var sensor = ours.Sensor!;
    TestContext.Out.WriteLine($"{name}: {sensor.Codec}, {sensor.Width}x{sensor.Height}, picture {ours.Width}x{ours.Height}");
    if (sensor.Channels == 1) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      return theirs == null ? $"{name}: LibRaw would not decode it" : LibRawOracle.FirstDifference(sensor, theirs.Value) is { } d ? $"{name}: {d}" : null;
    }

    var dump = Environment.GetEnvironmentVariable("LIBRAW_RAWDUMP");
    if (string.IsNullOrEmpty(dump) || !File.Exists(dump))
      return null;

    var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");
    try {
      using (var process = Process.Start(new ProcessStartInfo(dump, $"\"{path}\" \"{output}\"") { RedirectStandardOutput = true })!) {
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
      }

      var raw = File.ReadAllBytes(output);
      int Theirs(int i, int c) => BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan((i * 4 + c) * 2));

      if (ours.SourceCompression != 34892) {
        var worst = 0;
        for (var i = 0; i < sensor.Width * sensor.Height; ++i)
          for (var c = 0; c < 3; ++c)
            worst = Math.Max(worst, Math.Abs(sensor.Samples[i * 3 + c] - Theirs(i, c)));
        TestContext.Out.WriteLine($"  LinearRaw worst difference {worst}");
        return worst == 0 ? null : $"{name}: LinearRaw differs from LibRaw by up to {worst}";
      }

      // Lossy: LibRaw maps the 8-bit JPEG samples through OpcodeList2's MapPolynomial into 16 bits
      // as it loads them, where this reader keeps the stored samples and applies the opcode at
      // stage 2; mapping ours through the same polynomial makes the two comparable. The two JPEG
      // decoders may still round a sample differently, so each sample is matched to the nearest
      // 8-bit step whose mapped value LibRaw has. On the Canon 5D III file from Adobe DNG
      // Converter 66,352,237 of 66,355,200 samples are identical and none is more than two
      // steps apart.
      var curves = _LossyCurves(ours.RawInfo!.OpcodeList2);
      var histogram = new long[256];
      var total = (long)sensor.Width * sensor.Height * 3;
      for (var i = 0; i < sensor.Width * sensor.Height; ++i)
        for (var c = 0; c < 3; ++c) {
          var s = sensor.Samples[i * 3 + c];
          var t = Theirs(i, c);
          var steps = 0;
          while (steps < 255
                 && Math.Abs(curves[c][Math.Clamp(s - steps, 0, 255)] - t) > 1
                 && Math.Abs(curves[c][Math.Clamp(s + steps, 0, 255)] - t) > 1)
            ++steps;
          ++histogram[steps];
        }

      var exact = histogram[0];
      var withinOne = exact + histogram[1];
      var worstSteps = Array.FindLastIndex(histogram, static n => n > 0);
      TestContext.Out.WriteLine($"  Lossy LinearRaw: {exact} of {total} samples identical, {withinOne} within one 8-bit step, worst {worstSteps} steps; histogram {string.Join(",", histogram.Take(worstSteps + 1))}");
      return worstSteps <= 2 && exact * 1000 >= total * 999 ? null : $"{name}: {exact} of {total} lossy samples identical to LibRaw, worst {worstSteps} 8-bit steps apart";
    } finally {
      try { File.Delete(output); } catch { /* best effort */ }
    }
  }
}
