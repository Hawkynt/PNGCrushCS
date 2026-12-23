using System;
using System.IO;

namespace FileFormat.Codecs.Bink;

/// <summary>
/// Decodes the planes of one Bink 1 video packet, every revision from <c>b</c> to <c>k</c>.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/bink.c</c> (Konstantin Shishkov, Peter Ross;
/// LGPL-2.1-or-later — see <c>THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>). What FFmpeg calls a bundle is
/// kept: per plane and per block row, nine streams of values (block types, sub-block types, colours,
/// patterns, two motion components, intra and inter DC, run lengths) are refilled from the bitstream
/// whenever the previous row's supply is used up, and the blocks of the row then draw from them in
/// order. Revision <c>b</c> is a different bitstream with ten fixed-width bundles and its own
/// dequantisation, and decodes in place on the previous picture.
/// <para/>
/// <b>Revision differences.</b> Colours before <c>i</c> are a sign-magnitude byte biased by 128; from
/// <c>h</c> on the two chroma planes come V first; from <c>i</c> on each plane group is preceded by a
/// 32-bit word; <c>k</c> lets a plane be one flat fill and XORs block-type counts with 0xBB.
/// <para/>
/// <b>Planes in memory.</b> Each plane is held a whole number of blocks wide and high plus one block of
/// margin, because a 16x16 scaled block may start in the last block column or row, and FFmpeg's padded
/// frame buffers absorb the overhang the same way.
/// </remarks>
internal sealed class BinkPictureDecoder {

  private const int _SRC_BLOCK_TYPES = 0;
  private const int _SRC_SUB_BLOCK_TYPES = 1;
  private const int _SRC_COLORS = 2;
  private const int _SRC_PATTERN = 3;
  private const int _SRC_X_OFF = 4;
  private const int _SRC_Y_OFF = 5;
  private const int _SRC_INTRA_DC = 6;
  private const int _SRC_INTER_DC = 7;
  private const int _SRC_RUN = 8;
  private const int _SOURCES = 9;

  // Revision b's bundles.
  private const int _B_BLOCK_TYPES = 0;
  private const int _B_COLORS = 1;
  private const int _B_PATTERN = 2;
  private const int _B_X_OFF = 3;
  private const int _B_Y_OFF = 4;
  private const int _B_INTRA_DC = 5;
  private const int _B_INTER_DC = 6;
  private const int _B_INTRA_Q = 7;
  private const int _B_INTER_Q = 8;
  private const int _B_INTER_COEFS = 9;
  private const int _B_SOURCES = 10;

  private static readonly byte[] _B_BUNDLE_BITS = [4, 8, 8, 5, 5, 11, 11, 4, 4, 7];
  private static readonly bool[] _B_BUNDLE_SIGNED = [false, false, false, true, true, false, true, false, false, false];

  private const int _SKIP_BLOCK = 0;
  private const int _SCALED_BLOCK = 1;
  private const int _MOTION_BLOCK = 2;
  private const int _RUN_BLOCK = 3;
  private const int _RESIDUE_BLOCK = 4;
  private const int _INTRA_BLOCK = 5;
  private const int _FILL_BLOCK = 6;
  private const int _INTER_BLOCK = 7;
  private const int _PATTERN_BLOCK = 8;
  private const int _RAW_BLOCK = 9;

  private const int _DC_START_BITS = 11;

  private static readonly int[] _RLE_LENGTHS = [4, 8, 12, 32];

  private static readonly _Vlc[] _TREES = _BuildTrees();
  private static readonly Lazy<(int[] Intra, int[] Inter)> _B_QUANT = new(_BuildBinkBQuant);

  private readonly char _version;
  private readonly int _width;
  private readonly int _height;
  private readonly bool _hasAlpha;
  private readonly bool _swapPlanes;
  private readonly _Bundle[] _bundles;
  private readonly _Tree[] _colorHigh = new _Tree[16];
  private readonly byte[] _scaledPixels = new byte[64];
  private int _colorLast;
  private int _frameNumber;

  /// <summary>The four planes (Y, U, V, alpha) of the picture being built and of the one before it.</summary>
  private Plane[] _current;
  private Plane[] _last;
  private bool _hasLast;

  internal BinkPictureDecoder(char version, int width, int height, bool hasAlpha) {
    this._version = version;
    this._width = width;
    this._height = height;
    this._hasAlpha = hasAlpha;
    this._swapPlanes = version >= 'h';

    var blocks = ((width + 7) >> 3) * ((height + 7) >> 3);
    this._bundles = new _Bundle[_B_SOURCES];
    for (var i = 0; i < _B_SOURCES; ++i)
      this._bundles[i] = new(blocks * 64);
    for (var i = 0; i < 16; ++i)
      this._colorHigh[i] = new();

    this._current = version == 'b' ? _AllocateBinkBPlanes(width, height) : _AllocatePlanes(width, height);
    this._last = version == 'b' ? this._current : _AllocatePlanes(width, height);
  }

  /// <summary>One plane: <see cref="Stride"/> bytes a row, rows of the plane's own block grid plus margin.</summary>
  internal sealed class Plane(int stride, int rows) {
    internal readonly byte[] Pixels = new byte[stride * rows];
    internal readonly int Stride = stride;
  }

  /// <summary>The picture just decoded.</summary>
  internal Plane[] Current => this._current;

  /// <summary>Forgets the previous picture, as after a seek.</summary>
  internal void Reset() {
    this._frameNumber = 0;
    this._hasLast = false;
  }

  private static Plane[] _AllocatePlanes(int width, int height) {
    var lumaBlocksWide = (width + 7) >> 3;
    var lumaBlocksHigh = (height + 7) >> 3;
    var chromaBlocksWide = (width + 15) >> 4;
    var chromaBlocksHigh = (height + 15) >> 4;
    return [
      new((lumaBlocksWide + 2) * 8, (lumaBlocksHigh + 2) * 8),
      new((chromaBlocksWide + 2) * 8, (chromaBlocksHigh + 2) * 8),
      new((chromaBlocksWide + 2) * 8, (chromaBlocksHigh + 2) * 8),
      new((lumaBlocksWide + 2) * 8, (lumaBlocksHigh + 2) * 8),
    ];
  }

  /// <summary>
  /// Planes for revision <c>b</c>, laid out with the row stride FFmpeg's frame pool gives a YUV 4:2:0
  /// picture of this width and no margin.
  /// </summary>
  /// <remarks>
  /// Revision <c>b</c> checks only where a motion reference starts, not that it stays inside the picture,
  /// and RAD's encoder does write vectors whose block reaches past the right edge: what such a block reads
  /// is the start of the next row. The row stride therefore decides the picture, and the stride that
  /// reproduces the reference decoder is FFmpeg's: the width rounded up to 32, then grown by its lowest set
  /// bit until both the luma stride and the halved chroma stride are multiples of 64 (FFmpeg's stride
  /// alignment on x86 builds with AVX-512 enabled; 32 gives the same strides for every width tested).
  /// </remarks>
  private static Plane[] _AllocateBinkBPlanes(int width, int height) {
    var stride = (width + 31) & ~31;
    while (stride % 64 != 0 || ((stride + 1) >> 1) % 64 != 0)
      stride += stride & -stride;

    var lumaRows = (((height + 7) >> 3) + 1) * 8;
    var chromaRows = (((height + 15) >> 4) + 1) * 8;
    return [
      new(stride, lumaRows),
      new(stride >> 1, chromaRows),
      new(stride >> 1, chromaRows),
      new(stride, lumaRows),
    ];
  }

  /// <summary>Decodes one packet into <see cref="Current"/>.</summary>
  internal void Decode(byte[] packet, int length) {
    var reader = new BinkBitReader(packet, length);

    if (this._version > 'b') {
      (this._current, this._last) = (this._last, this._current);
      try {
        this._DecodePlanes(reader);
      } catch {
        // A refused packet leaves the previous picture as the reference, as FFmpeg's does.
        (this._current, this._last) = (this._last, this._current);
        throw;
      }

      this._hasLast = true;
      return;
    }

    this._ClearMargins();
    this._DecodePlanes(reader);
  }

  /// <summary>
  /// Clears every sample of the revision-<c>b</c> planes outside the visible picture before a picture is
  /// decoded over them.
  /// </summary>
  /// <remarks>
  /// Revision <c>b</c> decodes in place, and its motion references may read the margin — the columns and
  /// rows the block grid and the row stride add beyond the picture. FFmpeg carries only the visible picture
  /// from one frame to the next (it copies the frame into a fresh buffer whenever the previous one is still
  /// referenced), so what its margin holds is a fresh buffer's zeros or, later, whatever a recycled buffer
  /// held: two runs of FFmpeg on the same file then disagree from the first picture that reads it (RISE.BIK
  /// from picture 111, DEFENDALL.BIK from picture 2). Clearing the margin is deterministic and reproduces
  /// FFmpeg on every picture its own output is stable for.
  /// </remarks>
  private void _ClearMargins() {
    for (var p = 0; p < 3; ++p) {
      var plane = this._current[p];
      var w = p == 0 ? this._width : (this._width + 1) >> 1;
      var h = p == 0 ? this._height : (this._height + 1) >> 1;
      for (var row = 0; row < plane.Pixels.Length / plane.Stride; ++row)
        if (row >= h)
          plane.Pixels.AsSpan(row * plane.Stride, plane.Stride).Clear();
        else
          plane.Pixels.AsSpan(row * plane.Stride + w, plane.Stride - w).Clear();
    }
  }

  private void _DecodePlanes(BinkBitReader reader) {
    if (this._hasAlpha) {
      if (this._version >= 'i')
        reader.Skip(32);
      this._DecodePlane(reader, 3, isChroma: false);
    }

    if (this._version >= 'i')
      reader.Skip(32);

    ++this._frameNumber;

    for (var plane = 0; plane < 3; ++plane) {
      var index = plane == 0 || !this._swapPlanes ? plane : plane ^ 3;
      if (this._version > 'b')
        this._DecodePlane(reader, index, plane != 0);
      else
        this._DecodeBinkBPlane(reader, index, this._frameNumber == 1, plane != 0);

      if (reader.BitsLeft <= 0)
        break;
    }
  }

  // ==========================================================================================
  // Huffman trees and bundles
  // ==========================================================================================

  /// <summary>One of the sixteen fixed trees, as a lookup on its longest code's worth of bits.</summary>
  private sealed class _Vlc(int bits, byte[] symbols, byte[] lengths) {
    internal readonly int Bits = bits;
    internal readonly byte[] Symbols = symbols;
    internal readonly byte[] Lengths = lengths;
  }

  /// <summary>A bundle's tree choice: one of the sixteen fixed trees and the order its leaves are
  /// mapped to the sixteen values.</summary>
  private sealed class _Tree {
    internal int VlcNumber;
    internal readonly byte[] Symbols = new byte[16];
  }

  private sealed class _Bundle(int capacity) {
    internal int LengthBits;
    internal readonly _Tree Tree = new();
    internal readonly byte[] Data = new byte[capacity];
    internal readonly short[] Words = new short[capacity / 2];
    /// <summary>Where the next value read from the bitstream goes, or -1 once the bundle has said it is
    /// done for this plane.</summary>
    internal int Decoded;
    /// <summary>Where the next value handed to a block comes from.</summary>
    internal int Taken;
  }

  private static _Vlc[] _BuildTrees() {
    var trees = new _Vlc[16];
    for (var t = 0; t < 16; ++t) {
      var bits = BinkTables.TreeLengths[t * 16 + 15];
      var size = 1 << bits;
      var symbols = new byte[size];
      var lengths = new byte[size];
      for (var s = 0; s < 16; ++s) {
        var length = BinkTables.TreeLengths[t * 16 + s];
        var code = BinkTables.TreeBits[t * 16 + s];
        for (var fill = (int)code; fill < size; fill += 1 << length) {
          symbols[fill] = (byte)s;
          lengths[fill] = length;
        }
      }

      trees[t] = new(bits, symbols, lengths);
    }

    return trees;
  }

  private static int _GetHuff(BinkBitReader reader, _Tree tree) {
    var vlc = _TREES[tree.VlcNumber];
    var peek = (int)reader.Peek(vlc.Bits);
    reader.Skip(vlc.Lengths[peek]);
    return tree.Symbols[vlc.Symbols[peek]];
  }

  private static void _Merge(BinkBitReader reader, Span<byte> destination, ReadOnlySpan<byte> source, int size) {
    var first = 0;
    var second = size;
    var size1 = size;
    var size2 = size;
    var at = 0;
    do {
      if (reader.ReadBit() == 0) {
        destination[at++] = source[first++];
        --size1;
      } else {
        destination[at++] = source[second++];
        --size2;
      }
    } while (size1 > 0 && size2 > 0);

    while (size1-- > 0)
      destination[at++] = source[first++];
    while (size2-- > 0)
      destination[at++] = source[second++];
  }

  private static void _ReadTree(BinkBitReader reader, _Tree tree) {
    if (reader.BitsLeft < 4)
      throw new InvalidDataException("A Bink plane ran out of bits while stating a Huffman tree.");

    tree.VlcNumber = (int)reader.Read(4);
    if (tree.VlcNumber == 0) {
      for (var i = 0; i < 16; ++i)
        tree.Symbols[i] = (byte)i;
      return;
    }

    if (reader.ReadBit() != 0) {
      Span<bool> seen = stackalloc bool[16];
      var length = (int)reader.Read(3);
      for (var i = 0; i <= length; ++i) {
        tree.Symbols[i] = (byte)reader.Read(4);
        seen[tree.Symbols[i]] = true;
      }

      for (var i = 0; i < 16 && length < 15; ++i)
        if (!seen[i])
          tree.Symbols[++length] = (byte)i;
      return;
    }

    var passes = (int)reader.Read(2);
    Span<byte> input = stackalloc byte[16];
    Span<byte> output = stackalloc byte[16];
    for (var i = 0; i < 16; ++i)
      input[i] = (byte)i;
    for (var i = 0; i <= passes; ++i) {
      var size = 1 << i;
      for (var t = 0; t < 16; t += size << 1)
        _Merge(reader, output[t..], input[t..], size);
      var swap = input;
      input = output;
      output = swap;
    }

    input.CopyTo(tree.Symbols);
  }

  private static int _Log2(int value) => 31 - int.LeadingZeroCount(value);

  private void _InitLengths(int width, int blocksWide) {
    width = (width + 7) & ~7;
    this._bundles[_SRC_BLOCK_TYPES].LengthBits = _Log2((width >> 3) + 511) + 1;
    this._bundles[_SRC_SUB_BLOCK_TYPES].LengthBits = _Log2((width >> 4) + 511) + 1;
    this._bundles[_SRC_COLORS].LengthBits = _Log2(blocksWide * 64 + 511) + 1;
    this._bundles[_SRC_INTRA_DC].LengthBits =
      this._bundles[_SRC_INTER_DC].LengthBits =
      this._bundles[_SRC_X_OFF].LengthBits =
      this._bundles[_SRC_Y_OFF].LengthBits = _Log2((width >> 3) + 511) + 1;
    this._bundles[_SRC_PATTERN].LengthBits = _Log2((blocksWide << 3) + 511) + 1;
    this._bundles[_SRC_RUN].LengthBits = _Log2(blocksWide * 48 + 511) + 1;
  }

  private void _ReadBundle(BinkBitReader reader, int source) {
    if (source == _SRC_COLORS) {
      for (var i = 0; i < 16; ++i)
        _ReadTree(reader, this._colorHigh[i]);
      this._colorLast = 0;
    }

    if (source != _SRC_INTRA_DC && source != _SRC_INTER_DC)
      _ReadTree(reader, this._bundles[source].Tree);

    this._bundles[source].Decoded = 0;
    this._bundles[source].Taken = 0;
  }

  /// <summary>FFmpeg's <c>CHECK_READ_VAL</c>: answers how many values the bundle refills with now,
  /// or zero where it needs no refill yet or has ended.</summary>
  private static int _CountToRead(BinkBitReader reader, _Bundle bundle) {
    if (bundle.Decoded < 0 || bundle.Decoded > bundle.Taken)
      return 0;

    var count = (int)reader.Read(bundle.LengthBits);
    if (count == 0)
      bundle.Decoded = -1;
    return count;
  }

  private static void _CheckRoom(_Bundle bundle, int count, string what) {
    if (bundle.Decoded + count > bundle.Data.Length)
      throw new InvalidDataException($"A Bink plane states more {what} than its picture has room for.");
  }

  private static void _ReadRuns(BinkBitReader reader, _Bundle bundle) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    _CheckRoom(bundle, count, "run values");
    if (reader.BitsLeft < 1)
      throw new InvalidDataException("A Bink plane ran out of bits in its run values.");

    if (reader.ReadBit() != 0) {
      var value = (byte)reader.Read(4);
      bundle.Data.AsSpan(bundle.Decoded, count).Fill(value);
      bundle.Decoded += count;
      return;
    }

    for (var end = bundle.Decoded + count; bundle.Decoded < end;)
      bundle.Data[bundle.Decoded++] = (byte)_GetHuff(reader, bundle.Tree);
  }

  private static void _ReadMotionValues(BinkBitReader reader, _Bundle bundle) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    _CheckRoom(bundle, count, "motion values");
    if (reader.BitsLeft < 1)
      throw new InvalidDataException("A Bink plane ran out of bits in its motion values.");

    if (reader.ReadBit() != 0) {
      var value = (int)reader.Read(4);
      if (value != 0 && reader.ReadBit() != 0)
        value = -value;
      bundle.Data.AsSpan(bundle.Decoded, count).Fill(unchecked((byte)value));
      bundle.Decoded += count;
      return;
    }

    for (var end = bundle.Decoded + count; bundle.Decoded < end;) {
      var value = _GetHuff(reader, bundle.Tree);
      if (value != 0 && reader.ReadBit() != 0)
        value = -value;
      bundle.Data[bundle.Decoded++] = unchecked((byte)value);
    }
  }

  private void _ReadBlockTypes(BinkBitReader reader, _Bundle bundle) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    if (this._version == 'k') {
      count ^= 0xBB;
      if (count == 0) {
        bundle.Decoded = -1;
        return;
      }
    }

    _CheckRoom(bundle, count, "block types");
    if (reader.BitsLeft < 1)
      throw new InvalidDataException("A Bink plane ran out of bits in its block types.");

    if (reader.ReadBit() != 0) {
      var value = (byte)reader.Read(4);
      bundle.Data.AsSpan(bundle.Decoded, count).Fill(value);
      bundle.Decoded += count;
      return;
    }

    var last = 0;
    for (var end = bundle.Decoded + count; bundle.Decoded < end;) {
      var value = _GetHuff(reader, bundle.Tree);
      if (value < 12) {
        last = value;
        bundle.Data[bundle.Decoded++] = (byte)value;
        continue;
      }

      var run = _RLE_LENGTHS[value - 12];
      if (end - bundle.Decoded < run)
        throw new InvalidDataException("A Bink block-type run reaches past the count its bundle stated.");
      bundle.Data.AsSpan(bundle.Decoded, run).Fill((byte)last);
      bundle.Decoded += run;
    }
  }

  private static void _ReadPatterns(BinkBitReader reader, _Bundle bundle) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    _CheckRoom(bundle, count, "pattern values");

    for (var end = bundle.Decoded + count; bundle.Decoded < end;) {
      if (reader.BitsLeft < 2)
        throw new InvalidDataException("A Bink plane ran out of bits in its pattern values.");
      var value = _GetHuff(reader, bundle.Tree);
      value |= _GetHuff(reader, bundle.Tree) << 4;
      bundle.Data[bundle.Decoded++] = (byte)value;
    }
  }

  private int _ReadColor(BinkBitReader reader, _Bundle bundle) {
    this._colorLast = _GetHuff(reader, this._colorHigh[this._colorLast]);
    var value = this._colorLast << 4 | _GetHuff(reader, bundle.Tree);
    if (this._version < 'i') {
      var sign = (sbyte)value >> 7;
      value = ((value & 0x7F) ^ sign) - sign;
      value += 0x80;
    }

    return value;
  }

  private void _ReadColors(BinkBitReader reader, _Bundle bundle) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    _CheckRoom(bundle, count, "colour values");
    if (reader.BitsLeft < 1)
      throw new InvalidDataException("A Bink plane ran out of bits in its colour values.");

    if (reader.ReadBit() != 0) {
      var value = this._ReadColor(reader, bundle);
      bundle.Data.AsSpan(bundle.Decoded, count).Fill(unchecked((byte)value));
      bundle.Decoded += count;
      return;
    }

    for (var end = bundle.Decoded + count; bundle.Decoded < end;) {
      if (reader.BitsLeft < 2)
        throw new InvalidDataException("A Bink plane ran out of bits in its colour values.");
      bundle.Data[bundle.Decoded++] = unchecked((byte)this._ReadColor(reader, bundle));
    }
  }

  /// <summary>DC values: the first raw, the rest as deltas in groups of eight sharing one bit
  /// width. They are 16-bit, so the bundle counts in its word array.</summary>
  private static void _ReadDcs(BinkBitReader reader, _Bundle bundle, int startBits, bool hasSign) {
    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;
    if (reader.BitsLeft < startBits - (hasSign ? 1 : 0))
      throw new InvalidDataException("A Bink plane ran out of bits in its DC values.");

    var words = bundle.Words;
    var at = bundle.Decoded;
    var value = (int)reader.Read(startBits - (hasSign ? 1 : 0));
    if (value != 0 && hasSign && reader.ReadBit() != 0)
      value = -value;
    if (words.Length - at < 1)
      throw new InvalidDataException("A Bink plane states more DC values than its picture has room for.");
    words[at++] = (short)value;
    --count;

    for (var i = 0; i < count; i += 8) {
      var group = Math.Min(count - i, 8);
      if (words.Length - at < group)
        throw new InvalidDataException("A Bink plane states more DC values than its picture has room for.");

      var size = (int)reader.Read(4);
      if (size == 0) {
        for (var j = 0; j < group; ++j)
          words[at++] = (short)value;
        continue;
      }

      for (var j = 0; j < group; ++j) {
        var delta = (int)reader.Read(size);
        if (delta != 0 && reader.ReadBit() != 0)
          delta = -delta;
        value += delta;
        words[at++] = (short)value;
        if (value is < -32768 or > 32767)
          throw new InvalidDataException($"A Bink DC value went out of range: {value}.");
      }
    }

    bundle.Decoded = at;
  }

  private int _GetValue(int source) {
    var bundle = this._bundles[source];
    if (source is _SRC_INTRA_DC or _SRC_INTER_DC) {
      if (bundle.Taken >= bundle.Words.Length)
        throw new InvalidDataException("A Bink block asked for more DC values than its plane has.");
      return bundle.Words[bundle.Taken++];
    }

    if (bundle.Taken >= bundle.Data.Length)
      throw new InvalidDataException("A Bink block asked for more values than its plane has.");
    var value = bundle.Data[bundle.Taken++];
    return source is _SRC_X_OFF or _SRC_Y_OFF ? (sbyte)value : value;
  }

  // ==========================================================================================
  // DCT coefficients and residue
  // ==========================================================================================

  /// <summary>Reads one block's coefficients by Bink's bit-plane list walk and answers the quantiser
  /// index (read from the stream where <paramref name="quantiser"/> is -1).</summary>
  private int _ReadDctCoefficients(BinkBitReader reader, Span<int> block, Span<int> coefficientIndices, out int coefficientCount, int quantiser) {
    Span<int> coefficientList = stackalloc int[128];
    Span<int> modeList = stackalloc int[128];
    var listStart = 64;
    var listEnd = 64;
    var count = 0;
    var scan = BinkTables.Scan;

    if (reader.BitsLeft < 4)
      throw new InvalidDataException("A Bink plane ran out of bits in a DCT block.");

    coefficientList[listEnd] = 4; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 24; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 44; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 1; modeList[listEnd++] = 3;
    coefficientList[listEnd] = 2; modeList[listEnd++] = 3;
    coefficientList[listEnd] = 3; modeList[listEnd++] = 3;

    for (var bits = (int)reader.Read(4) - 1; bits >= 0; --bits) {
      var position = listStart;
      while (position < listEnd) {
        if ((modeList[position] | coefficientList[position]) == 0 || reader.ReadBit() == 0) {
          ++position;
          continue;
        }

        var coefficient = coefficientList[position];
        var mode = modeList[position];
        switch (mode) {
          case 0:
          case 2:
            if (mode == 0) {
              coefficientList[position] = coefficient + 4;
              modeList[position] = 1;
            } else {
              coefficientList[position] = 0;
              modeList[position++] = 0;
            }

            for (var i = 0; i < 4; ++i, ++coefficient) {
              if (reader.ReadBit() != 0) {
                coefficientList[--listStart] = coefficient;
                modeList[listStart] = 3;
                continue;
              }

              block[scan[coefficient]] = _ReadCoefficient(reader, bits);
              coefficientIndices[count++] = coefficient;
            }

            break;
          case 1:
            modeList[position] = 2;
            for (var i = 0; i < 3; ++i) {
              coefficient += 4;
              coefficientList[listEnd] = coefficient;
              modeList[listEnd++] = 2;
            }

            break;
          case 3:
            block[scan[coefficient]] = _ReadCoefficient(reader, bits);
            coefficientIndices[count++] = coefficient;
            coefficientList[position] = 0;
            modeList[position++] = 0;
            break;
        }
      }
    }

    int index;
    if (quantiser == -1)
      index = (int)reader.Read(4);
    else {
      index = quantiser;
      if ((uint)index > 15)
        throw new InvalidDataException($"A Bink block states quantiser {index}, outside 0..15.");
    }

    coefficientCount = count;
    return index;
  }

  private static int _ReadCoefficient(BinkBitReader reader, int bits) {
    if (bits == 0)
      return 1 - (reader.ReadBit() << 1);

    var value = (int)reader.Read(bits) | 1 << bits;
    return reader.ReadBit() != 0 ? -value : value;
  }

  private static void _Unquantise(Span<int> block, int[] table, int quantiser, int count, ReadOnlySpan<int> indices) {
    var scan = BinkTables.Scan;
    var row = quantiser * 64;
    block[0] = unchecked(block[0] * table[row]) >> 11;
    for (var i = 0; i < count; ++i) {
      var index = indices[i];
      block[scan[index]] = unchecked(block[scan[index]] * table[row + index]) >> 11;
    }
  }

  private static void _ReadResidue(BinkBitReader reader, Span<short> block, int masksCount) {
    Span<int> coefficientList = stackalloc int[128];
    Span<int> modeList = stackalloc int[128];
    Span<int> nonZero = stackalloc int[64];
    var nonZeroCount = 0;
    var listStart = 64;
    var listEnd = 64;
    var scan = BinkTables.Scan;

    coefficientList[listEnd] = 4; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 24; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 44; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 0; modeList[listEnd++] = 2;

    for (var mask = 1 << (int)reader.Read(3); mask != 0; mask >>= 1) {
      for (var i = 0; i < nonZeroCount; ++i) {
        if (reader.ReadBit() == 0)
          continue;
        if (block[nonZero[i]] < 0)
          block[nonZero[i]] -= (short)mask;
        else
          block[nonZero[i]] += (short)mask;
        if (--masksCount < 0)
          return;
      }

      var position = listStart;
      while (position < listEnd) {
        if ((coefficientList[position] | modeList[position]) == 0 || reader.ReadBit() == 0) {
          ++position;
          continue;
        }

        var coefficient = coefficientList[position];
        var mode = modeList[position];
        switch (mode) {
          case 0:
          case 2:
            if (mode == 0) {
              coefficientList[position] = coefficient + 4;
              modeList[position] = 1;
            } else {
              coefficientList[position] = 0;
              modeList[position++] = 0;
            }

            for (var i = 0; i < 4; ++i, ++coefficient) {
              if (reader.ReadBit() != 0) {
                coefficientList[--listStart] = coefficient;
                modeList[listStart] = 3;
                continue;
              }

              nonZero[nonZeroCount++] = scan[coefficient];
              block[scan[coefficient]] = (short)(reader.ReadBit() != 0 ? -mask : mask);
              if (--masksCount < 0)
                return;
            }

            break;
          case 1:
            modeList[position] = 2;
            for (var i = 0; i < 3; ++i) {
              coefficient += 4;
              coefficientList[listEnd] = coefficient;
              modeList[listEnd++] = 2;
            }

            break;
          case 3:
            nonZero[nonZeroCount++] = scan[coefficient];
            block[scan[coefficient]] = (short)(reader.ReadBit() != 0 ? -mask : mask);
            coefficientList[position] = 0;
            modeList[position++] = 0;
            if (--masksCount < 0)
              return;
            break;
        }
      }
    }
  }

  // ==========================================================================================
  // Planes
  // ==========================================================================================

  private static void _Copy8x8(byte[] source, int from, byte[] destination, int to, int stride) {
    for (var row = 0; row < 8; ++row)
      Buffer.BlockCopy(source, from + row * stride, destination, to + row * stride, 8);
  }

  private static void _Fill(byte[] destination, int at, int stride, int size, byte value) {
    for (var row = 0; row < size; ++row)
      destination.AsSpan(at + row * stride, size).Fill(value);
  }

  /// <summary>Copies the block a motion vector names from the previous picture, refused where it would
  /// start outside it as FFmpeg refuses it.</summary>
  private void _PutPixels(byte[] destination, int at, byte[] previous, int previousAt, int stride, int referenceEnd) {
    var x = this._GetValue(_SRC_X_OFF);
    var y = this._GetValue(_SRC_Y_OFF);
    var reference = previousAt + x + y * stride;
    if (reference < 0 || reference > referenceEnd)
      throw new InvalidDataException($"A Bink motion vector ({x}, {y}) points outside the previous picture.");
    _Copy8x8(previous, reference, destination, at, stride);
  }

  private void _RunBlock(BinkBitReader reader, Span<byte> target, int stride, byte[]? plane, int at, ReadOnlySpan<int> coordinates) {
    var scan = BinkTables.Patterns.Slice((int)reader.Read(4) * 64, 64);
    var scanAt = 0;
    var filled = 0;
    do {
      var run = this._GetValue(_SRC_RUN) + 1;
      filled += run;
      if (filled > 64)
        throw new InvalidDataException("A Bink run block's runs cover more than its 64 pixels.");

      if (reader.ReadBit() != 0) {
        var value = (byte)this._GetValue(_SRC_COLORS);
        for (var j = 0; j < run; ++j)
          _Store(target, plane, at, coordinates, scan[scanAt++], value);
      } else {
        for (var j = 0; j < run; ++j)
          _Store(target, plane, at, coordinates, scan[scanAt++], (byte)this._GetValue(_SRC_COLORS));
      }
    } while (filled < 63);

    if (filled == 63)
      _Store(target, plane, at, coordinates, scan[scanAt], (byte)this._GetValue(_SRC_COLORS));
  }

  /// <summary>Stores into either the 8x8 scratch block (when <paramref name="plane"/> is null) or the
  /// plane through the block's coordinate map.</summary>
  private static void _Store(Span<byte> scratch, byte[]? plane, int at, ReadOnlySpan<int> coordinates, int position, byte value) {
    if (plane == null)
      scratch[position] = value;
    else
      plane[at + coordinates[position]] = value;
  }

  private void _DecodePlane(BinkBitReader reader, int planeIndex, bool isChroma) {
    var target = this._current[planeIndex];
    var destination = target.Pixels;
    var stride = target.Stride;
    var blocksWide = isChroma ? (this._width + 15) >> 4 : (this._width + 7) >> 3;
    var blocksHigh = isChroma ? (this._height + 15) >> 4 : (this._height + 7) >> 3;
    var width = this._width >> (isChroma ? 1 : 0);
    var height = this._height >> (isChroma ? 1 : 0);

    if (this._version == 'k' && reader.ReadBit() != 0) {
      var fill = (byte)reader.Read(8);
      for (var row = 0; row < height; ++row)
        destination.AsSpan(row * stride, width).Fill(fill);
      reader.AlignTo32();
      return;
    }

    this._InitLengths(Math.Max(width, 8), blocksWide);
    for (var i = 0; i < _SOURCES; ++i)
      this._ReadBundle(reader, i);

    var previous = this._hasLast ? this._last[planeIndex].Pixels : destination;
    var referenceEnd = (blocksWide - 1 + stride * (blocksHigh - 1)) * 8;

    Span<int> coordinates = stackalloc int[64];
    for (var i = 0; i < 64; ++i)
      coordinates[i] = (i & 7) + (i >> 3) * stride;

    Span<byte> scratch = stackalloc byte[64];
    Span<int> dct = stackalloc int[64];
    Span<short> residue = stackalloc short[64];
    Span<int> coefficientIndices = stackalloc int[64];

    for (var by = 0; by < blocksHigh; ++by) {
      this._ReadBlockTypes(reader, this._bundles[_SRC_BLOCK_TYPES]);
      this._ReadBlockTypes(reader, this._bundles[_SRC_SUB_BLOCK_TYPES]);
      this._ReadColors(reader, this._bundles[_SRC_COLORS]);
      _ReadPatterns(reader, this._bundles[_SRC_PATTERN]);
      _ReadMotionValues(reader, this._bundles[_SRC_X_OFF]);
      _ReadMotionValues(reader, this._bundles[_SRC_Y_OFF]);
      _ReadDcs(reader, this._bundles[_SRC_INTRA_DC], _DC_START_BITS, hasSign: false);
      _ReadDcs(reader, this._bundles[_SRC_INTER_DC], _DC_START_BITS, hasSign: true);
      _ReadRuns(reader, this._bundles[_SRC_RUN]);

      for (var bx = 0; bx < blocksWide; ++bx) {
        var at = 8 * by * stride + 8 * bx;
        var type = this._GetValue(_SRC_BLOCK_TYPES);

        // A scaled block's type is repeated in the three other 8x8 positions it covers; those are
        // stepped over.
        if (((by & 1) != 0 || (bx & 1) != 0) && type == _SCALED_BLOCK) {
          ++bx;
          continue;
        }

        switch (type) {
          case _SKIP_BLOCK:
            _Copy8x8(previous, at, destination, at, stride);
            break;
          case _SCALED_BLOCK:
            this._DecodeScaledBlock(reader, destination, at, stride, scratch, dct, coefficientIndices);
            ++bx;
            break;
          case _MOTION_BLOCK:
            this._PutPixels(destination, at, previous, at, stride, referenceEnd);
            break;
          case _RUN_BLOCK:
            this._RunBlock(reader, scratch, stride, destination, at, coordinates);
            break;
          case _RESIDUE_BLOCK: {
            this._PutPixels(destination, at, previous, at, stride, referenceEnd);
            residue.Clear();
            var masks = (int)reader.Read(7);
            _ReadResidue(reader, residue, masks);
            BinkDsp.AddPixels(destination, at, stride, residue);
            break;
          }
          case _INTRA_BLOCK: {
            dct.Clear();
            dct[0] = this._GetValue(_SRC_INTRA_DC);
            var quantiser = this._ReadDctCoefficients(reader, dct, coefficientIndices, out var count, -1);
            _Unquantise(dct, BinkTables.IntraQuant, quantiser, count, coefficientIndices);
            BinkDsp.IdctPut(destination, at, stride, dct);
            break;
          }
          case _FILL_BLOCK:
            _Fill(destination, at, stride, 8, (byte)this._GetValue(_SRC_COLORS));
            break;
          case _INTER_BLOCK: {
            this._PutPixels(destination, at, previous, at, stride, referenceEnd);
            dct.Clear();
            dct[0] = this._GetValue(_SRC_INTER_DC);
            var quantiser = this._ReadDctCoefficients(reader, dct, coefficientIndices, out var count, -1);
            _Unquantise(dct, BinkTables.InterQuant, quantiser, count, coefficientIndices);
            BinkDsp.IdctAdd(destination, at, stride, dct);
            break;
          }
          case _PATTERN_BLOCK: {
            var low = (byte)this._GetValue(_SRC_COLORS);
            var high = (byte)this._GetValue(_SRC_COLORS);
            for (var row = 0; row < 8; ++row) {
              var pattern = this._GetValue(_SRC_PATTERN);
              for (var column = 0; column < 8; ++column, pattern >>= 1)
                destination[at + row * stride + column] = (pattern & 1) != 0 ? high : low;
            }

            break;
          }
          case _RAW_BLOCK: {
            var colors = this._bundles[_SRC_COLORS];
            if (colors.Taken + 64 > colors.Data.Length)
              throw new InvalidDataException("A Bink raw block asked for more colours than its plane has.");
            for (var row = 0; row < 8; ++row)
              Buffer.BlockCopy(colors.Data, colors.Taken + row * 8, destination, at + row * stride, 8);
            colors.Taken += 64;
            break;
          }
          default:
            throw new InvalidDataException($"A Bink plane states block type {type}, which does not exist.");
        }
      }
    }

    reader.AlignTo32();
  }

  private void _DecodeScaledBlock(BinkBitReader reader, byte[] destination, int at, int stride, Span<byte> scratch, Span<int> dct, Span<int> coefficientIndices) {
    var type = this._GetValue(_SRC_SUB_BLOCK_TYPES);
    switch (type) {
      case _RUN_BLOCK:
        if (reader.BitsLeft < 4)
          throw new InvalidDataException("A Bink plane ran out of bits in a scaled run block.");
        this._RunBlock(reader, scratch, stride, null, 0, default);
        break;
      case _INTRA_BLOCK: {
        dct.Clear();
        dct[0] = this._GetValue(_SRC_INTRA_DC);
        var quantiser = this._ReadDctCoefficients(reader, dct, coefficientIndices, out var count, -1);
        _Unquantise(dct, BinkTables.IntraQuant, quantiser, count, coefficientIndices);
        BinkDsp.IdctPut(this._scaledPixels, 0, 8, dct);
        this._scaledPixels.CopyTo(scratch);
        break;
      }
      case _FILL_BLOCK:
        _Fill(destination, at, stride, 16, (byte)this._GetValue(_SRC_COLORS));
        return;
      case _PATTERN_BLOCK: {
        var low = (byte)this._GetValue(_SRC_COLORS);
        var high = (byte)this._GetValue(_SRC_COLORS);
        for (var row = 0; row < 8; ++row) {
          var pattern = this._GetValue(_SRC_PATTERN);
          for (var column = 0; column < 8; ++column, pattern >>= 1)
            scratch[column + row * 8] = (pattern & 1) != 0 ? high : low;
        }

        break;
      }
      case _RAW_BLOCK:
        for (var i = 0; i < 64; ++i)
          scratch[i] = (byte)this._GetValue(_SRC_COLORS);
        break;
      default:
        throw new InvalidDataException($"A Bink scaled block states sub-block type {type}, which it cannot hold.");
    }

    BinkDsp.ScaleBlock(scratch, destination, at, stride);
  }

  // ==========================================================================================
  // Revision b
  // ==========================================================================================

  private static (int[] Intra, int[] Inter) _BuildBinkBQuant() {
    var inverseScan = new byte[64];
    for (var i = 0; i < 64; ++i)
      inverseScan[BinkTables.Scan[i]] = (byte)i;

    var intra = new int[16 * 64];
    var inter = new int[16 * 64];
    const long c = 1L << 30;
    for (var j = 0; j < 16; ++j)
      for (var i = 0; i < 64; ++i) {
        var k = inverseScan[i];
        var divisor = BinkTables.BinkBDenominators[j] * (c >> 12);
        intra[j * 64 + k] = (int)(BinkTables.BinkBIntraSeed[i] * (long)BinkTables.BinkBScale[i] * BinkTables.BinkBNumerators[j] / divisor);
        inter[j * 64 + k] = (int)(BinkTables.BinkBInterSeed[i] * (long)BinkTables.BinkBScale[i] * BinkTables.BinkBNumerators[j] / divisor);
      }

    return (intra, inter);
  }

  private void _ReadBinkBBundle(BinkBitReader reader, int source) {
    var bits = _B_BUNDLE_BITS[source];
    var mask = 1 << (bits - 1);
    var isSigned = _B_BUNDLE_SIGNED[source];
    var bundle = this._bundles[source];

    var count = _CountToRead(reader, bundle);
    if (count == 0)
      return;

    if (bits <= 8) {
      if (bundle.Data.Length - bundle.Decoded < count)
        throw new InvalidDataException("A Bink revision b plane states more values than its picture has room for.");
      for (var i = 0; i < count; ++i)
        bundle.Data[bundle.Decoded++] = unchecked((byte)((int)reader.Read(bits) - (isSigned ? mask : 0)));
      return;
    }

    if (bundle.Words.Length - bundle.Decoded < count)
      throw new InvalidDataException("A Bink revision b plane states more values than its picture has room for.");
    for (var i = 0; i < count; ++i)
      bundle.Words[bundle.Decoded++] = unchecked((short)((int)reader.Read(bits) - (isSigned ? mask : 0)));
  }

  private int _GetBinkBValue(int source) {
    var bundle = this._bundles[source];
    if (_B_BUNDLE_BITS[source] <= 8) {
      if (bundle.Taken >= bundle.Data.Length)
        throw new InvalidDataException("A Bink revision b block asked for more values than its plane has.");
      var value = bundle.Data[bundle.Taken++];
      return _B_BUNDLE_SIGNED[source] ? (sbyte)value : value;
    }

    if (bundle.Taken >= bundle.Words.Length)
      throw new InvalidDataException("A Bink revision b block asked for more values than its plane has.");
    return bundle.Words[bundle.Taken++];
  }

  /// <summary>Copies the block a revision-b motion vector names from the picture being decoded, which
  /// revision b decodes in place; a reference outside the picture leaves the block as it was, as FFmpeg
  /// does.</summary>
  private void _BinkBMotion(byte[] plane, int at, int stride, int yBias, int referenceEnd) {
    var x = this._GetBinkBValue(_B_X_OFF);
    var y = this._GetBinkBValue(_B_Y_OFF) + yBias;
    var reference = at + x + y * stride;
    if (reference < 0 || reference > referenceEnd)
      return;

    Span<byte> temp = stackalloc byte[64];
    for (var row = 0; row < 8; ++row)
      plane.AsSpan(reference + row * stride, 8).CopyTo(temp[(row * 8)..]);
    for (var row = 0; row < 8; ++row)
      temp.Slice(row * 8, 8).CopyTo(plane.AsSpan(at + row * stride, 8));
  }

  private void _DecodeBinkBPlane(BinkBitReader reader, int planeIndex, bool isKey, bool isChroma) {
    var target = this._current[planeIndex];
    var plane = target.Pixels;
    var stride = target.Stride;
    var blocksWide = isChroma ? (this._width + 15) >> 4 : (this._width + 7) >> 3;
    var blocksHigh = isChroma ? (this._height + 15) >> 4 : (this._height + 7) >> 3;
    var yBias = isKey ? -15 : 0;
    var referenceEnd = ((blocksHigh - 1) * stride + blocksWide - 1) * 8;
    var (intraQuant, interQuant) = _B_QUANT.Value;

    for (var i = 0; i < _B_SOURCES; ++i) {
      this._bundles[i].Decoded = 0;
      this._bundles[i].Taken = 0;
      this._bundles[i].LengthBits = 13;
    }

    Span<int> coordinates = stackalloc int[64];
    for (var i = 0; i < 64; ++i)
      coordinates[i] = (i & 7) + (i >> 3) * stride;
    Span<int> dct = stackalloc int[64];
    Span<short> residue = stackalloc short[64];
    Span<int> coefficientIndices = stackalloc int[64];

    for (var by = 0; by < blocksHigh; ++by) {
      for (var i = 0; i < _B_SOURCES; ++i)
        this._ReadBinkBBundle(reader, i);

      for (var bx = 0; bx < blocksWide; ++bx) {
        var at = 8 * by * stride + 8 * bx;
        var type = this._GetBinkBValue(_B_BLOCK_TYPES);
        switch (type) {
          case 0:
            break;
          case 1: {
            var scan = BinkTables.Patterns.Slice((int)reader.Read(4) * 64, 64);
            var scanAt = 0;
            var filled = 0;
            do {
              var mode = reader.ReadBit();
              var run = (int)reader.Read(BinkTables.BinkBRunBits[filled]) + 1;
              filled += run;
              if (filled > 64)
                throw new InvalidDataException("A Bink revision b run block's runs cover more than its 64 pixels.");
              if (mode != 0) {
                var value = (byte)this._GetBinkBValue(_B_COLORS);
                for (var j = 0; j < run; ++j)
                  plane[at + coordinates[scan[scanAt++]]] = value;
              } else {
                for (var j = 0; j < run; ++j)
                  plane[at + coordinates[scan[scanAt++]]] = (byte)this._GetBinkBValue(_B_COLORS);
              }
            } while (filled < 63);

            if (filled == 63)
              plane[at + coordinates[scan[scanAt]]] = (byte)this._GetBinkBValue(_B_COLORS);
            break;
          }
          case 2: {
            dct.Clear();
            dct[0] = this._GetBinkBValue(_B_INTRA_DC);
            var q = this._GetBinkBValue(_B_INTRA_Q);
            var quantiser = this._ReadDctCoefficients(reader, dct, coefficientIndices, out var count, q);
            _Unquantise(dct, intraQuant, quantiser, count, coefficientIndices);
            BinkDsp.IdctPut(plane, at, stride, dct);
            break;
          }
          case 3: {
            this._BinkBMotion(plane, at, stride, yBias, referenceEnd);
            residue.Clear();
            var masks = this._GetBinkBValue(_B_INTER_COEFS);
            _ReadResidue(reader, residue, masks);
            BinkDsp.AddPixels(plane, at, stride, residue);
            break;
          }
          case 4: {
            this._BinkBMotion(plane, at, stride, yBias, referenceEnd);
            dct.Clear();
            dct[0] = this._GetBinkBValue(_B_INTER_DC);
            var q = this._GetBinkBValue(_B_INTER_Q);
            var quantiser = this._ReadDctCoefficients(reader, dct, coefficientIndices, out var count, q);
            _Unquantise(dct, interQuant, quantiser, count, coefficientIndices);
            BinkDsp.IdctAdd(plane, at, stride, dct);
            break;
          }
          case 5:
            _Fill(plane, at, stride, 8, (byte)this._GetBinkBValue(_B_COLORS));
            break;
          case 6: {
            var low = (byte)this._GetBinkBValue(_B_COLORS);
            var high = (byte)this._GetBinkBValue(_B_COLORS);
            for (var row = 0; row < 8; ++row) {
              var pattern = this._GetBinkBValue(_B_PATTERN);
              for (var column = 0; column < 8; ++column, pattern >>= 1)
                plane[at + row * stride + column] = (pattern & 1) != 0 ? high : low;
            }

            break;
          }
          case 7:
            this._BinkBMotion(plane, at, stride, yBias, referenceEnd);
            break;
          case 8: {
            var colors = this._bundles[_B_COLORS];
            if (colors.Taken + 64 > colors.Data.Length)
              throw new InvalidDataException("A Bink revision b raw block asked for more colours than its plane has.");
            for (var row = 0; row < 8; ++row)
              Buffer.BlockCopy(colors.Data, colors.Taken + row * 8, plane, at + row * stride, 8);
            colors.Taken += 64;
            break;
          }
          default:
            throw new InvalidDataException($"A Bink revision b plane states block type {type}, which does not exist.");
        }
      }
    }

    reader.AlignTo32();
  }
}
