using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace FileFormat.MrSid;

/// <summary>Decodes the pixels of an 8-bit MrSID generation 2 file of one band (grey), three (YIQ colour) or four (CMYK).</summary>
/// <remarks>
/// <para>
/// The coding was recovered from the files against decoded output others published (see <c>SPEC.md</c>, "MG2 coding"):
/// WSQ, the FBI fingerprint scheme, with a tiled block layout, a dither in the luminance coefficients and a colour
/// transform. In outline:
/// </para>
/// <list type="bullet">
///   <item>per subband a block directory (<c>FF AC</c>, a 16-bit dither offset, the blocks with one Huffman block
///   offset per band and an inclusive rectangle); each Huffman block (<c>FF AA</c>) a JPEG-style canonical table, a
///   float32 bin width and 128×128 subblocks of WSQ symbols with JPEG byte stuffing;</item>
///   <item>dequantisation <c>(p + 0.06·sign p + n)·Q</c>, with the dither <c>n</c> taken from a 128×128 table of
///   <c>0.25 − 0.5·drand48()</c> after <c>srand48(0)</c>, in band 0 only;</item>
///   <item>the CDF 9/7 synthesis with orthonormal scaling as a convolution, its taps rounded to seven significant
///   digits and held as float32, whole-sample symmetric extension, columns before rows at each level;</item>
///   <item>for three bands the exact inverse of the encoder's two-decimal YIQ matrix, then rounding half up and
///   clamping to 0–255;</item>
///   <item>for four bands (CMYK) the same inverse on bands 0–2, which gives <c>255 − (ink + K)/2</c> per colour, and
///   band 3, which is the least of the three inks; K, then the inks, are recovered from those, rounded to 8 bits, and
///   turned into the light they leave, <c>(255 − ink)·(255 − K)/255</c>.</item>
/// </list>
/// <para>
/// Everything is computed in double precision. Against the published decodes this is exact on at least 99.9905% of
/// the samples of each of the 82 files tried; the rest differ by 1, always on a sample near a rounding tie, where the
/// vendor's own floating-point evaluation, which is not known, rounds the other way. The one four-band file seen is
/// exact on 99.9894% of its samples, every other one off by 1 at a tie in the rounding of an ink or K.
/// </para>
/// </remarks>
internal static class MrSidMg2Decoder {

  private const ushort _DIRECTORY_MARKER = 0xFFAC;
  private const ushort _HUFFMAN_MARKER = 0xFFAA;
  private const ushort _SUBBLOCK_MARKER = 0xFFA3;

  /// <summary>Generation 2: <c>msid</c>, version, two bytes, five 32-bit fields, then the subband offset table.</summary>
  private const int _OFFSET_TABLE = 27;

  private const int _HEADER_LENGTH_FIELD = 23;

  /// <summary>The dead-zone offset: each nonzero index is moved this far away from zero before scaling.</summary>
  private const double _ZONE_OFFSET = 0.06;

  private const int _DITHER_SIZE = 128;

  /// <summary>The CDF 9/7 scaling constant K (ITU-T T.800, Table F.4).</summary>
  private const double _K = 1.230174104914001;

  /// <summary>The low-pass gain of the orthonormal (WSQ) scaling, <c>K/√2</c>: what a line of one sample is multiplied by.</summary>
  private static readonly double _LowGain = _K / Math.Sqrt(2);

  // Inverse of the encoder's YIQ matrix (0.30, 0.60, 0.10; 0.60, −0.28, −0.32; 0.21, −0.53, 0.32), exactly.
  private const double _RED_I = 1225.0 / 1296;
  private const double _RED_Q = 205.0 / 324;
  private const double _GREEN_I = -125.0 / 432;
  private const double _GREEN_Q = -65.0 / 108;
  private const double _BLUE_I = -475.0 / 432;
  private const double _BLUE_Q = 185.0 / 108;

  /// <summary>
  /// The dither table <c>T[y·128 + x] = 0.25 − 0.5·drand48()</c>, the generator seeded with <c>srand48(0)</c>: the POSIX
  /// 48-bit LCG <c>X ← (0x5DEECE66D·X + 0xB) mod 2⁴⁸</c> from <c>X = 0x330E</c>, and <c>drand48() = X / 2⁴⁸</c>.
  /// </summary>
  private static readonly double[] _Dither = _BuildDither();

  private static double[] _BuildDither() {
    const ulong multiplier = 0x5DEECE66D, increment = 0xB, mask = (1UL << 48) - 1;
    var table = new double[_DITHER_SIZE * _DITHER_SIZE];
    var x = 0x330EUL;
    for (var i = 0; i < table.Length; ++i) {
      x = (multiplier * x + increment) & mask;
      table[i] = 0.25 - 0.5 * (x / (double)(1UL << 48));
    }
    return table;
  }

  /// <summary>One block of a subband directory: a Huffman block offset per band (0 = band absent) and its rectangle.</summary>
  private readonly record struct Block(int[] BandOffsets, int Left, int Top, int Right, int Bottom);

  /// <summary>A subband directory: the dither offset (<c>ox</c>, <c>oy</c>) and the blocks.</summary>
  private readonly record struct Directory(int DitherX, int DitherY, Block[] Blocks);

  /// <summary>
  /// Decodes a whole generation 2 file of <paramref name="bandCount"/> bands, 1, 3 or 4, into 8-bit grey or RGB samples
  /// (a four-band, CMYK, file as the RGB its inks leave).
  /// With <paramref name="reduction"/> above 0, the finest that many levels are not synthesised and the picture comes
  /// out at 1/2^<paramref name="reduction"/> of its size, as the vendor's overviews do.
  /// </summary>
  public static byte[] Decode(byte[] data, int width, int height, int levels, int bandCount, int reduction = 0) {
    if (bandCount is not (1 or 3 or 4))
      throw new ArgumentOutOfRangeException(nameof(bandCount), bandCount, "MrSID MG2 decoding covers one, three or four bands.");
    if (reduction < 0 || reduction > levels)
      throw new ArgumentOutOfRangeException(nameof(reduction), reduction, "MrSID MG2 reduction must lie between 0 and the level count.");

    var planes = DecodePlanes(data, width, height, levels, bandCount, reduction);
    var samples = planes[0].Length;
    if (bandCount == 4)
      return CmykToRgb(planes);

    var pixels = new byte[(long)samples * bandCount];
    if (bandCount == 1) {
      var grey = planes[0];
      for (var i = 0; i < samples; ++i)
        pixels[i] = _ToByte(grey[i]);
      return pixels;
    }

    var (luma, inPhase, quadrature) = (planes[0], planes[1], planes[2]);
    for (var i = 0; i < samples; ++i) {
      double y = luma[i], c1 = inPhase[i], c2 = quadrature[i];
      pixels[3 * i] = _ToByte(y + _RED_I * c1 + _RED_Q * c2);
      pixels[3 * i + 1] = _ToByte(y + _GREEN_I * c1 + _GREEN_Q * c2);
      pixels[3 * i + 2] = _ToByte(y + _BLUE_I * c1 + _BLUE_Q * c2);
    }
    return pixels;
  }

  /// <summary>Synthesises every band of a whole file, unrounded, before any colour step.</summary>
  internal static double[][] DecodePlanes(byte[] data, int width, int height, int levels, int bandCount, int reduction = 0) {
    var widths = _LevelSizes(width, levels);
    var heights = _LevelSizes(height, levels);
    var headerLength = _Int(data, _HEADER_LENGTH_FIELD);
    var directories = new Directory[1 + 3 * levels];
    directories[0] = _ReadDirectory(data, headerLength, bandCount);
    for (var i = 0; i < 3 * levels; ++i) {
      var offset = _Int(data, _OFFSET_TABLE + 4 * i);
      directories[1 + i] = offset == 0 ? new(0, 0, []) : _ReadDirectory(data, offset, bandCount);
    }

    // The bands are independent until the colour step, so they are synthesised side by side; each one's arithmetic
    // is the same whichever thread runs it.
    var planes = new double[bandCount][];
    try {
      Parallel.For(0, bandCount, band => planes[band] = _Plane(data, directories, band, widths, heights, levels, reduction));
    } catch (AggregateException aggregate) when (aggregate.InnerExceptions.Count > 0) {
      ExceptionDispatchInfo.Capture(aggregate.InnerExceptions[0]).Throw();
    }
    return planes;
  }

  /// <summary>
  /// The four-band (CMYK) colour step. Bands 0–2 through the YIQ inverse give, per colour, <c>v = 255 − (ink + K)/2</c>,
  /// so <c>ink + K = 2·(255 − v)</c>; band 3 is the least ink of the three. K is therefore the least of the three sums
  /// less band 3 (band 3 clamped to 0–255 first), clamped to 0–255, and each ink its sum less that K. K and the inks are
  /// rounded half up to 8 bits, then each colour is <c>(255 − ink)·(255 − K)/255</c> rounded, the conversion ImageMagick
  /// applies to an 8-bit CMYK raster. See <c>SPEC.md</c>, "Colour".
  /// </summary>
  internal static byte[] CmykToRgb(double[][] planes) {
    var samples = planes[0].Length;
    var (luma, inPhase, quadrature, least) = (planes[0], planes[1], planes[2], planes[3]);
    var pixels = new byte[(long)samples * 3];
    Span<double> sums = stackalloc double[3];
    for (var i = 0; i < samples; ++i) {
      double y = luma[i], c1 = inPhase[i], c2 = quadrature[i];
      sums[0] = 2 * (255 - (y + _RED_I * c1 + _RED_Q * c2));
      sums[1] = 2 * (255 - (y + _GREEN_I * c1 + _GREEN_Q * c2));
      sums[2] = 2 * (255 - (y + _BLUE_I * c1 + _BLUE_Q * c2));
      var black = Math.Clamp(Math.Min(sums[0], Math.Min(sums[1], sums[2])) - Math.Clamp(least[i], 0, 255), 0, 255);
      var white = 255 - _ToByte(black);
      for (var c = 0; c < 3; ++c)
        pixels[3 * i + c] = (byte)(((255 - _ToByte(sums[c] - black)) * white + 127) / 255);
    }
    return pixels;
  }

  /// <summary>Synthesises one band from its coarsest LL up to the level <paramref name="reduction"/> leaves out.</summary>
  private static double[] _Plane(byte[] data, Directory[] directories, int band, int[] widths, int[] heights, int levels, int reduction) {
    var dither = band == 0;
    var current = _Subband(data, directories[0], band, widths[levels], heights[levels], dither);
    for (var level = levels; level > reduction; --level) {
      int levelWidth = widths[level - 1], levelHeight = heights[level - 1];
      int lowWidth = (levelWidth + 1) / 2, highWidth = levelWidth / 2;
      int lowHeight = (levelHeight + 1) / 2, highHeight = levelHeight / 2;
      var entry = 1 + 3 * (levels - level);
      var hl = _Subband(data, directories[entry], band, highWidth, lowHeight, dither);
      var lh = _Subband(data, directories[entry + 1], band, lowWidth, highHeight, dither);
      var hh = _Subband(data, directories[entry + 2], band, highWidth, highHeight, dither);
      current = _Synthesize(current, hl, lh, hh, levelWidth, levelHeight);
    }

    if (reduction > 0) {
      var scale = 1.0 / (1 << reduction);
      for (var i = 0; i < current.Length; ++i)
        current[i] *= scale;
    }
    return current;
  }

  /// <summary>Rounds half up and clamps to 0–255.</summary>
  private static byte _ToByte(double value) => (byte)Math.Clamp(Math.Floor(value + 0.5), 0, 255);

  /// <summary>The input size of each level: <c>sizes[0]</c> is the picture, <c>sizes[k]</c> = ⌈sizes[k−1]/2⌉.</summary>
  private static int[] _LevelSizes(int size, int levels) {
    var sizes = new int[levels + 1];
    sizes[0] = size;
    for (var level = 1; level <= levels; ++level)
      sizes[level] = (sizes[level - 1] + 1) / 2;
    return sizes;
  }

  private static int _Int(byte[] data, int offset) {
    if (offset < 0 || offset > data.Length - 4)
      throw new InvalidDataException($"MrSID MG2 field at {offset} lies past the end of the file.");
    var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
    if (value > int.MaxValue)
      throw new InvalidDataException($"MrSID MG2 value {value} at {offset} is out of range.");
    return (int)value;
  }

  private static ushort _Marker(byte[] data, int offset)
    => offset >= 0 && offset <= data.Length - 2 ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset)) : (ushort)0;

  /// <summary>Reads a block directory: <c>FF AC</c>, the dither offset (high byte <c>ox</c>, low byte <c>oy</c>), the block count, the blocks.</summary>
  private static Directory _ReadDirectory(byte[] data, int offset, int bandCount) {
    if (_Marker(data, offset) != _DIRECTORY_MARKER)
      throw new InvalidDataException($"MrSID MG2 block directory at {offset} does not start with FF AC.");

    var count = _Int(data, offset + 4);
    var fields = bandCount + 4;
    if ((long)offset + 8 + (long)count * fields * 4 > data.Length)
      throw new InvalidDataException($"MrSID MG2 block directory at {offset} of {count} blocks runs past the end of the file.");

    var blocks = new Block[count];
    for (var block = 0; block < count; ++block) {
      var at = offset + 8 + block * fields * 4;
      var bands = new int[bandCount];
      for (var band = 0; band < bandCount; ++band)
        bands[band] = _Int(data, at + 4 * band);
      at += 4 * bandCount;
      blocks[block] = new(bands, _Int(data, at), _Int(data, at + 4), _Int(data, at + 8), _Int(data, at + 12));
    }
    return new(data[offset + 2], data[offset + 3], blocks);
  }

  /// <summary>
  /// Decodes and dequantises one band of one subband of <paramref name="width"/>×<paramref name="height"/>
  /// coefficients. A band no block codes is all zeros and gets no dither; inside a coded band, an uncoded block is zero.
  /// </summary>
  private static double[] _Subband(byte[] data, Directory directory, int band, int width, int height, bool dither) {
    var coefficients = new double[width * height];
    var coded = false;
    foreach (var block in directory.Blocks)
      coded |= block.BandOffsets[band] != 0;
    if (!coded)
      return coefficients;

    var indices = new int[width * height];
    var widths = new float[width * height];
    foreach (var block in directory.Blocks) {
      var offset = block.BandOffsets[band];
      if (offset == 0)
        continue;
      if (block.Left > block.Right || block.Top > block.Bottom || block.Right >= width || block.Bottom >= height)
        throw new InvalidDataException(
          $"MrSID MG2 block ({block.Left}, {block.Top})–({block.Right}, {block.Bottom}) does not fit its {width}x{height} subband.");
      _DecodeHuffmanBlock(data, offset, indices, widths, width, block);
    }

    var (ditherX, ditherY) = (directory.DitherX, directory.DitherY);
    for (var y = 0; y < height; ++y) {
      var row = y * width;
      var ditherRow = ((y + ditherY) & (_DITHER_SIZE - 1)) * _DITHER_SIZE;
      for (var x = 0; x < width; ++x) {
        var index = indices[row + x];
        var value = index == 0 ? 0.0 : index + (index > 0 ? _ZONE_OFFSET : -_ZONE_OFFSET);
        if (dither)
          value += _Dither[ditherRow + ((x + ditherX) & (_DITHER_SIZE - 1))];
        coefficients[row + x] = value * widths[row + x];
      }
    }
    return coefficients;
  }

  /// <summary>
  /// Decodes an <c>FF AA</c> Huffman block into its rectangle of the subband: 16 code-length counts and the symbols
  /// (JPEG's DHT layout), the float32 bin width, the subblock width and height, one offset per subblock in raster order.
  /// </summary>
  private static void _DecodeHuffmanBlock(byte[] data, int offset, int[] indices, float[] widths, int stride, Block block) {
    if (_Marker(data, offset) != _HUFFMAN_MARKER)
      throw new InvalidDataException($"MrSID MG2 Huffman block at {offset} does not start with FF AA.");
    if (offset > data.Length - 18)
      throw new InvalidDataException($"MrSID MG2 Huffman block at {offset} is truncated.");

    var table = new HuffmanTable(data.AsSpan(offset + 2, 16), data, offset + 18, out var position);
    if (position > data.Length - 12)
      throw new InvalidDataException($"MrSID MG2 Huffman block at {offset} is truncated.");

    var binWidth = BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(position));
    var subblockWidth = _Int(data, position + 4);
    var subblockHeight = _Int(data, position + 8);
    position += 12;
    if (subblockWidth == 0 || subblockHeight == 0)
      throw new InvalidDataException($"MrSID MG2 Huffman block at {offset} states {subblockWidth}x{subblockHeight} subblocks.");

    int blockWidth = block.Right - block.Left + 1, blockHeight = block.Bottom - block.Top + 1;
    for (var top = 0; top < blockHeight; top += subblockHeight)
      for (var left = 0; left < blockWidth; left += subblockWidth, position += 4) {
        var subblock = _Int(data, position);
        if (_Marker(data, subblock) != _SUBBLOCK_MARKER)
          throw new InvalidDataException($"MrSID MG2 subblock at {subblock} does not start with FF A3.");

        int width = Math.Min(subblockWidth, blockWidth - left), height = Math.Min(subblockHeight, blockHeight - top);
        var origin = (block.Top + top) * stride + block.Left + left;
        _DecodeSubblock(data, subblock + 2, table, indices, origin, stride, width, height);
        for (var y = 0; y < height; ++y)
          widths.AsSpan(origin + y * stride, width).Fill(binWidth);
      }
  }

  /// <summary>
  /// Decodes WSQ symbols (NBIS <c>huff_decode_data</c>) into a <paramref name="width"/>×<paramref name="height"/>
  /// raster: 1–100 a run of that many zeros; 101/102 an 8-bit positive/negative index; 103/104 a 16-bit one;
  /// 105/106 an 8-/16-bit zero run; 107–254 the index <c>symbol − 180</c>.
  /// </summary>
  private static void _DecodeSubblock(byte[] data, int position, HuffmanTable table, int[] indices, int origin, int stride, int width, int height) {
    var reader = new BitReader(data, position);
    var total = width * height;
    var filled = 0;
    while (filled < total) {
      var symbol = table.Decode(ref reader);
      int value, run;
      switch (symbol) {
        case >= 1 and <= 100: (value, run) = (0, symbol); break;
        case 101: (value, run) = (reader.Read(8), 1); break;
        case 102: (value, run) = (-reader.Read(8), 1); break;
        case 103: (value, run) = (reader.Read(16), 1); break;
        case 104: (value, run) = (-reader.Read(16), 1); break;
        case 105: (value, run) = (0, reader.Read(8)); break;
        case 106: (value, run) = (0, reader.Read(16)); break;
        case >= 107 and <= 254: (value, run) = (symbol - 180, 1); break;
        default: throw new InvalidDataException($"MrSID MG2 subblock holds symbol {symbol}, which WSQ does not define.");
      }

      if (run > total - filled)
        throw new InvalidDataException($"MrSID MG2 subblock codes a run of {run} with {total - filled} coefficients left.");
      if (value != 0)
        indices[origin + filled / width * stride + filled % width] = value;
      filled += run;
    }
  }

  /// <summary>A canonical Huffman table as JPEG assigns it: codes of each length consecutive, shorter ones first.</summary>
  private sealed class HuffmanTable {

    private const int _MAX_LENGTH = 16;

    private readonly int[] _maxCode = new int[_MAX_LENGTH + 1];
    private readonly int[] _firstIndex = new int[_MAX_LENGTH + 1];
    private readonly int[] _firstCode = new int[_MAX_LENGTH + 1];
    private readonly byte[] _symbols;

    public HuffmanTable(ReadOnlySpan<byte> counts, byte[] data, int symbolsAt, out int end) {
      var total = 0;
      foreach (var count in counts)
        total += count;
      if (symbolsAt > data.Length - total)
        throw new InvalidDataException("MrSID MG2 Huffman table runs past the end of the file.");

      this._symbols = data.AsSpan(symbolsAt, total).ToArray();
      end = symbolsAt + total;
      var code = 0;
      var index = 0;
      for (var length = 1; length <= _MAX_LENGTH; ++length) {
        int count = counts[length - 1];
        this._firstCode[length] = code;
        this._firstIndex[length] = index;
        this._maxCode[length] = count == 0 ? -1 : code + count - 1;
        code = (code + count) << 1;
        index += count;
      }
    }

    public int Decode(ref BitReader reader) {
      var code = 0;
      for (var length = 1; length <= _MAX_LENGTH; ++length) {
        code = (code << 1) | reader.Read(1);
        if (code <= this._maxCode[length])
          return this._symbols[this._firstIndex[length] + code - this._firstCode[length]];
      }
      throw new InvalidDataException("MrSID MG2 subblock holds a code that is not in its Huffman table.");
    }
  }

  /// <summary>MSB-first bits with JPEG byte stuffing: 0xFF 0x00 is a data byte 0xFF, 0xFF and anything else a marker.</summary>
  private struct BitReader(byte[] data, int position) {

    private int _position = position;
    private int _buffer;
    private int _available;

    public int Read(int count) {
      var value = 0;
      while (count > 0) {
        if (this._available == 0)
          this._Fill();
        var take = Math.Min(count, this._available);
        this._available -= take;
        value = (value << take) | ((this._buffer >> this._available) & ((1 << take) - 1));
        count -= take;
      }
      return value;
    }

    private void _Fill() {
      if (this._position >= data.Length)
        throw new InvalidDataException("MrSID MG2 subblock runs past the end of the file.");
      var next = data[this._position++];
      if (next == 0xFF) {
        if (this._position >= data.Length || data[this._position] != 0)
          throw new InvalidDataException($"MrSID MG2 subblock ends at a marker at {this._position - 1} before all its coefficients.");
        ++this._position;
      }
      this._buffer = next;
      this._available = 8;
    }
  }

  /// <summary>
  /// The synthesis taps for an even (low-phase) output, at offsets −3…3 of the interleaved line: the low-pass taps
  /// 0.7884856 and −0.04068942 on the even neighbours, the high-pass taps −0.3774029 and 0.02384947 on the odd ones.
  /// </summary>
  /// <remarks>
  /// These are the WSQ / CDF 9/7 synthesis taps rounded to seven significant digits and then held as float32, which is
  /// what the vendor's output fits: against exact taps its decodes show a bias of 2–6·10⁻⁷ of the value that depends
  /// on the parity of row and column, and these taps remove it (see <c>SPEC.md</c>, "The synthesis taps").
  /// </remarks>
  private static readonly double[] _EvenTaps = [0.02384947f, -0.04068942f, -0.3774029f, 0.7884856f, -0.3774029f, -0.04068942f, 0.02384947f];

  /// <summary>The synthesis taps for an odd (high-phase) output, at offsets −4…4; see <see cref="_EvenTaps"/>.</summary>
  private static readonly double[] _OddTaps = [0.03782846f, -0.06453888f, -0.1106244f, 0.4180923f, 0.8526987f, 0.4180923f, -0.1106244f, -0.06453888f, 0.03782846f];

  /// <summary>
  /// One synthesis level: <paramref name="low"/> (the LL of the level below), HL, LH and HH into a
  /// <paramref name="width"/>×<paramref name="height"/> LL. The columns first: even rows take LL | HL and odd rows
  /// LH | HH, and every column is convolved with the synthesis taps at once, a row at a time. Then each row alike, its
  /// low half on the even samples and its high half on the odd ones.
  /// </summary>
  private static double[] _Synthesize(double[] low, double[] hl, double[] lh, double[] hh, int width, int height) {
    int lowWidth = (width + 1) / 2, highWidth = width / 2;
    var input = new double[width * height];
    for (var y = 0; y < height; ++y) {
      var (left, right) = (y & 1) == 0 ? (low, hl) : (lh, hh);
      var source = y / 2;
      var target = input.AsSpan(y * width, width);
      left.AsSpan(source * lowWidth, lowWidth).CopyTo(target);
      right.AsSpan(source * highWidth, highWidth).CopyTo(target[lowWidth..]);
    }

    var output = new double[width * height];
    _ConvolveColumns(input, output, width, height);

    Parallel.For(0, height, () => new double[width], (y, _, line) => {
      var row = output.AsSpan(y * width, width);
      for (var x = 0; x < lowWidth; ++x)
        line[2 * x] = row[x];
      for (var x = 0; x < highWidth; ++x)
        line[2 * x + 1] = row[lowWidth + x];
      _ConvolveLine(line, row);
      return line;
    }, static _ => { });
    return output;
  }

  /// <summary>Mirrors an index into 0…<paramref name="length"/>−1 about both end samples (whole-sample symmetric).</summary>
  private static int _Mirror(int index, int length) {
    while (index < 0 || index >= length)
      index = index < 0 ? -index : 2 * (length - 1) - index;
    return index;
  }

  /// <summary>
  /// Synthesises one interleaved line (low-pass samples at even positions, high-pass at odd) into
  /// <paramref name="target"/>, the taps summed from the leftmost. A line of one sample is the low-pass sample times
  /// the low-pass gain.
  /// </summary>
  private static void _ConvolveLine(ReadOnlySpan<double> line, Span<double> target) {
    var n = line.Length;
    if (n < 2) {
      target[0] = line[0] * _LowGain;
      return;
    }

    for (var i = 0; i < n; ++i) {
      var (taps, reach) = (i & 1) == 0 ? (_EvenTaps, 3) : (_OddTaps, 4);
      var sum = 0.0;
      if (i >= reach && i + reach < n)
        for (var j = -reach; j <= reach; ++j)
          sum += taps[j + reach] * line[i + j];
      else
        for (var j = -reach; j <= reach; ++j)
          sum += taps[j + reach] * line[_Mirror(i + j, n)];
      target[i] = sum;
    }
  }

  /// <summary>The convolution of <see cref="_ConvolveLine"/> down every column of a row-major buffer, a row at a time.</summary>
  private static void _ConvolveColumns(double[] input, double[] output, int width, int height) {
    if (height < 2) {
      for (var x = 0; x < width; ++x)
        output[x] = input[x] * _LowGain;
      return;
    }

    Parallel.For(0, height, y => {
      var (taps, reach) = (y & 1) == 0 ? (_EvenTaps, 3) : (_OddTaps, 4);
      var target = output.AsSpan(y * width, width);
      for (var j = -reach; j <= reach; ++j) {
        var tap = taps[j + reach];
        var source = input.AsSpan(_Mirror(y + j, height) * width, width);
        for (var x = 0; x < width; ++x)
          target[x] += tap * source[x];
      }
    });
  }
}
