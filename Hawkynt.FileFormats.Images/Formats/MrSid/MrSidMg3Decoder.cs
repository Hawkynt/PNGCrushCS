using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.MrSid;

/// <summary>Decodes the pixels of an 8- or 16-bit MrSID generation 3 or 4 codestream: grey, colour, or colour with further bands.</summary>
/// <remarks>
/// <para>
/// The coding was recovered from 24 lossless files against the rasters they were encoded from (see <c>SPEC.md</c>,
/// "MG3 codestream"); every one of them decodes to its source exactly. In outline:
/// </para>
/// <list type="bullet">
///   <item>a reversible 5/3 lifting wavelet, each level splitting rows first and then columns, both lifting steps
///   rounding half to even, whole-sample symmetric extension;</item>
///   <item>every subband cut into 64×64 blocks, each block coded as up to 32 bit-planes from its top one down;</item>
///   <item>a bit-plane is one raster pass: a refinement bit for a coefficient already significant, otherwise a
///   significance bit and, when that is 1, a sign bit — with JPEG 2000's context formation (zero-coding table per
///   subband orientation, sign contexts and the XOR sign prediction, refinement contexts) but none of its stripes or
///   passes;</item>
///   <item>the top planes MQ-coded, one codeword per plane, the 19 contexts carried from plane to plane within a
///   block; the remaining planes the same decisions stored as raw bits;</item>
///   <item>multi-band files: the bands' blocks interleaved in one index; where the layout says so, a reversible colour
///   transform applied to the wavelet coefficients of bands 0–2 (see <see cref="_InverseColour"/>), recovered against
///   every kept bit of a lossy three-band file whose source raster is exact. Generation 4 rasters use the same
///   codestream.</item>
/// </list>
/// <para>
/// A lossy file is a lossless one with trailing planes cut per block. A significant coefficient whose lowest
/// <c>p</c> bits were cut is put at the middle of the integer interval they leave open, (2^p − 1)/2 above its kept
/// magnitude, rounded down at even and up at odd positions of the block's raster order (see
/// <see cref="_DecodeBlock"/>). That rule was recovered from the vendor's own decodes: it reproduces GDAL's 2005–2007
/// checksum and statistics of <c>mercator_new.sid</c>, through JPEG re-encoding every quantised coefficient of
/// North Carolina's orthophoto COGs that were converted from their MG3 tiles, and every sample of the City of
/// Brampton's lossy MG4 and MG3 tiles as its ArcGIS image server renders them (see <c>SPEC.md</c>, "Reconstruction").
/// </para>
/// </remarks>
internal static class MrSidMg3Decoder {

  private const int _BLOCK = 64;
  private const int _PLANES_PER_BLOCK = 32;
  private const int _PAYLOAD_HEADER = 18;

  private const int _CX_SIGN = 9;
  private const int _CX_REFINE_FIRST = 14;
  private const int _CX_REFINE_FIRST_NEIGHBOURS = 15;
  private const int _CX_REFINE_LATER = 16;
  private const int _CONTEXT_COUNT = 19;

  private enum Band { LL, HL, LH, HH }

  /// <summary>One coded bit-plane of one block.</summary>
  private readonly record struct Plane(int Bit, bool Raw, int Offset, int Length);

  /// <summary>A slot of the block order: a block of subband <paramref name="Band"/> at <paramref name="Level"/>, or a placeholder.</summary>
  private readonly record struct Slot(int Level, Band Band, int Row, int Column, bool Placeholder);

  /// <summary>
  /// Decodes a codestream of <paramref name="bandCount"/> interleaved bands into samples of
  /// <paramref name="bitsPerSample"/> bits, one channel per entry of <paramref name="outputBands"/>: channel c of every
  /// pixel is decoded band <c>outputBands[c]</c>. Bands not named there are not decoded. With
  /// <paramref name="colourTransform"/>, bands 0–2 are the luminance and the two chrominances of the colour transform
  /// and come out as red, green and blue; every other band is coded as is. 8-bit samples take one byte, 16-bit ones two,
  /// big-endian, as <see cref="FileFormat.Core.PixelFormat.Rgba64"/> stores them; 16-bit bands are coded exactly like
  /// 8-bit ones, with the coefficients of the unshifted 16-bit samples.
  /// </summary>
  public static byte[] Decode(byte[] codestream, int width, int height, int levels, int bandCount, bool colourTransform, ReadOnlySpan<int> outputBands, int bitsPerSample = 8) {
    if (bitsPerSample is not (8 or 16))
      throw new ArgumentOutOfRangeException(nameof(bitsPerSample), bitsPerSample, "MrSID samples are decoded at 8 or 16 bits.");
    if (bandCount < 1 || (colourTransform && bandCount < 3))
      throw new ArgumentOutOfRangeException(nameof(bandCount), bandCount, "MrSID band count does not fit the band layout.");
    foreach (var band in outputBands)
      if (band < 0 || band >= bandCount)
        throw new ArgumentOutOfRangeException(nameof(outputBands), band, "MrSID output band is not one of the file's bands.");
    if (codestream.Length < _PAYLOAD_HEADER || codestream[0] != 1 || codestream[1] != 2)
      throw new InvalidDataException("MrSID MG3 codestream does not start with its 01 02 payload header.");

    var planeCount = BinaryPrimitives.ReadUInt64BigEndian(codestream.AsSpan(2));
    var indexOffset = BinaryPrimitives.ReadUInt64BigEndian(codestream.AsSpan(10));
    if (indexOffset < _PAYLOAD_HEADER || indexOffset > (ulong)codestream.Length || planeCount > indexOffset)
      throw new InvalidDataException($"MrSID MG3 plane index at {indexOffset} does not fit a {codestream.Length}-byte codestream.");

    var sizes = _LevelSizes(width, height, levels);
    var slots = _SlotOrder(sizes);
    var planes = _ReadIndex(codestream, (int)indexOffset, (int)planeCount, slots.Count * bandCount);

    // The bands share one index: subband block number = slot × band count + band.
    for (var index = 0; index < planes.Length; ++index)
      if (planes[index] is not null && slots[index / bandCount].Placeholder)
        throw new InvalidDataException($"MrSID MG3 index codes planes for slot {index / bandCount}, which holds no block.");

    // Bands are decoded a group at a time, so that only the bands one step needs are held as coefficients: the three
    // colour bands together, since the colour transform mixes them per coefficient, and every other band on its own.
    var groups = new List<int[]>();
    if (colourTransform)
      groups.Add([0, 1, 2]);
    foreach (var band in outputBands)
      if (!(colourTransform && band < 3) && !groups.Exists(group => group[0] == band))
        groups.Add([band]);

    var channels = outputBands.Length;
    var channelOf = new int[bandCount];
    Array.Fill(channelOf, -1);
    for (var channel = 0; channel < channels; ++channel)
      channelOf[outputBands[channel]] = channel;

    var (llHeight, llWidth) = levels == 0 ? (height, width) : (sizes[levels - 1].LowRows, sizes[levels - 1].LowColumns);
    var bytesPerSample = bitsPerSample / 8;
    var maximum = (1 << bitsPerSample) - 1;
    var pixels = new byte[(long)width * height * channels * bytesPerSample];
    foreach (var group in groups) {
      var member = new int[bandCount];
      Array.Fill(member, -1);
      var ll = new int[group.Length][];
      var bands = new int[group.Length][][][];
      for (var k = 0; k < group.Length; ++k) {
        member[group[k]] = k;
        ll[k] = new int[llHeight * llWidth];
        bands[k] = new int[levels][][];
        for (var level = 0; level < levels; ++level) {
          var size = sizes[level];
          bands[k][level] = [
            new int[size.LowRows * size.HighColumns],
            new int[size.HighRows * size.LowColumns],
            new int[size.HighRows * size.HighColumns],
          ];
        }
      }

      for (var index = 0; index < planes.Length; ++index) {
        var blockPlanes = planes[index];
        var k = member[index % bandCount];
        if (blockPlanes is null || k < 0)
          continue;

        var slot = slots[index / bandCount];
        int[] target;
        int stride, rows, columns;
        if (slot.Band == Band.LL)
          (target, stride, rows, columns) = (ll[k], llWidth, llHeight, llWidth);
        else {
          var size = sizes[slot.Level - 1];
          (rows, columns) = slot.Band switch {
            Band.HL => (size.LowRows, size.HighColumns),
            Band.LH => (size.HighRows, size.LowColumns),
            _ => (size.HighRows, size.HighColumns),
          };
          target = bands[k][slot.Level - 1][(int)slot.Band - 1];
          stride = columns;
        }

        var top = slot.Row * _BLOCK;
        var left = slot.Column * _BLOCK;
        var blockHeight = Math.Min(_BLOCK, rows - top);
        var blockWidth = Math.Min(_BLOCK, columns - left);
        var block = _DecodeBlock(codestream, blockPlanes, blockWidth, blockHeight, slot.Band);
        for (var y = 0; y < blockHeight; ++y)
          block.AsSpan(y * blockWidth, blockWidth).CopyTo(target.AsSpan((top + y) * stride + left));
      }

      if (group.Length == 3) {
        _InverseColour(ll[0], ll[1], ll[2]);
        for (var level = 0; level < levels; ++level)
          for (var subband = 0; subband < 3; ++subband)
            _InverseColour(bands[0][level][subband], bands[1][level][subband], bands[2][level][subband]);
      }

      // Each band is synthesised and written out before the next, its subbands released level by level.
      for (var k = 0; k < group.Length; ++k) {
        var current = ll[k];
        var levelBands = bands[k];
        ll[k] = [];
        bands[k] = [];
        for (var level = levels - 1; level >= 0; --level) {
          current = _Synthesize(current, levelBands[level], sizes[level]);
          levelBands[level] = [];
        }

        var channel = channelOf[group[k]];
        if (channel < 0)
          continue;
        if (bytesPerSample == 1)
          for (var i = 0L; i < current.Length; ++i)
            pixels[i * channels + channel] = (byte)Math.Clamp(current[i], 0, maximum);
        else
          for (var i = 0L; i < current.Length; ++i) {
            var sample = Math.Clamp(current[i], 0, maximum);
            var at = (i * channels + channel) * 2;
            pixels[at] = (byte)(sample >> 8);
            pixels[at + 1] = (byte)sample;
          }
      }
    }
    return pixels;
  }

  // The colour transform's lifting factors u₀₁, u₀₂, u₁₂, l and t in units of 2⁻¹⁴ (see _InverseColour).
  private const int _COLOUR_SHIFT = 14;
  private const long _COLOUR_HALF = 1L << (_COLOUR_SHIFT - 1);
  private const long _COLOUR_U01 = -11469;
  private const long _COLOUR_U02 = 3574;
  private const long _COLOUR_U12 = 6256;
  private const long _COLOUR_L21 = -19309;
  private const long _COLOUR_T1 = -19637;

  private static int _ColourRound(long numerator) => (int)((numerator + _COLOUR_HALF) >> _COLOUR_SHIFT);

  /// <summary>
  /// Turns the luminance and the two chrominance coefficients of a three-band file back into red, green and blue
  /// coefficients, in place. The encoder transforms the integer wavelet coefficients of the three bands, the LL and
  /// every subband alike, with five rounded lifting steps: US 7,454,084's ΠU₁LUΔ factorisation of the YIQ matrix
  /// (0.30, 0.60, 0.10; 0.60, −0.28, −0.32; 0.21, −0.53, 0.32) with both chrominance rows divided by √0.2592 for
  /// determinant ±1, its factors rounded to units of 2⁻¹⁴. Forward, with r = R − B and g = G − B:
  /// <code>
  /// y₀ = B + ⟨u₀₁·r + u₀₂·g⟩   y₁ = r + ⟨u₁₂·g⟩   z = g + ⟨l·y₁⟩
  /// Y = y₀ + y₁                C₁ = −z            C₂ = ⟨t·z⟩ − y₁
  /// </code>
  /// where ⟨v⟩ = ⌊v + ½⌋. This method undoes those steps in reverse order.
  /// </summary>
  private static void _InverseColour(int[] luminance, int[] first, int[] second) {
    for (var i = 0; i < luminance.Length; ++i) {
      long z = -first[i];
      long y1 = _ColourRound(_COLOUR_T1 * z) - second[i];
      var y0 = luminance[i] - y1;
      long g = z - _ColourRound(_COLOUR_L21 * y1);
      long r = y1 - _ColourRound(_COLOUR_U12 * g);
      var b = y0 - _ColourRound(_COLOUR_U01 * r + _COLOUR_U02 * g);
      luminance[i] = (int)(r + b);
      first[i] = (int)(g + b);
      second[i] = (int)b;
    }
  }

  /// <summary>The split of LL(k−1) at level k: low = ⌈n/2⌉ even samples, high = ⌊n/2⌋ odd samples, each direction.</summary>
  private readonly record struct LevelSize(int Rows, int Columns) {
    public int LowRows => (this.Rows + 1) / 2;
    public int LowColumns => (this.Columns + 1) / 2;
    public int HighRows => this.Rows / 2;
    public int HighColumns => this.Columns / 2;
  }

  private static LevelSize[] _LevelSizes(int width, int height, int levels) {
    var sizes = new LevelSize[levels];
    for (var level = 0; level < levels; ++level) {
      sizes[level] = new(height, width);
      height = (height + 1) / 2;
      width = (width + 1) / 2;
    }
    return sizes;
  }

  private static int _Blocks(int samples) => (samples + _BLOCK - 1) / _BLOCK;

  /// <summary>
  /// The order blocks are numbered in. Each level's block row r has a low part (one placeholder per LL(k) block
  /// column, then the HL blocks of that row) and a high part (its LH, then its HH blocks). A part whose 64 rows are
  /// all present is emitted after level-1 row group 2^(k−1)·(r+1) − 1 + d, where d is 2^k/128 for a low part and
  /// 2^k/64 for a high part (integer division): the latency a line-buffered 5/3 adds per level. Parts due after the
  /// same level-1 group follow it finest level first; those due after the last full level-1 row group, and every
  /// part with fewer than 64 rows, come after the coarsest LL, coarsest level first, row by row, low part first.
  /// </summary>
  private static List<Slot> _SlotOrder(LevelSize[] sizes) {
    var levels = sizes.Length;
    var slots = new List<Slot>();
    if (levels == 0)
      throw new NotSupportedException("MrSID MG3 file with no wavelet level has never been seen.");

    var coarsest = sizes[levels - 1];
    if (coarsest.LowRows > _BLOCK || coarsest.LowColumns > _BLOCK)
      throw new NotSupportedException(
        $"MrSID MG3 picture whose coarsest LL is {coarsest.LowColumns}x{coarsest.LowRows}, more than one 64x64 block: "
        + "that layout has not been seen.");

    void Emit(int level, int row, bool high) {
      var size = sizes[level - 1];
      if (!high) {
        for (var column = _Blocks(size.LowColumns); column > 0; --column)
          slots.Add(new(level, Band.LL, row, 0, Placeholder: true));
        for (var column = 0; column < _Blocks(size.HighColumns); ++column)
          slots.Add(new(level, Band.HL, row, column, Placeholder: false));
        return;
      }

      if (row * _BLOCK >= size.HighRows)
        return;
      for (var column = 0; column < _Blocks(size.LowColumns); ++column)
        slots.Add(new(level, Band.LH, row, column, Placeholder: false));
      for (var column = 0; column < _Blocks(size.HighColumns); ++column)
        slots.Add(new(level, Band.HH, row, column, Placeholder: false));
    }

    var lastGroup = sizes[0].LowRows / _BLOCK - 1;
    var due = new List<(long Group, int Level, int Row, bool High)>();
    var emitted = new HashSet<(int Level, int Row, bool High)>();
    for (var level = 1; level <= levels; ++level) {
      var size = sizes[level - 1];
      var scale = 1L << (level - 1);
      for (var row = 0; row < _Blocks(size.LowRows); ++row)
        foreach (var high in (ReadOnlySpan<bool>)[false, true]) {
          if ((row + 1) * _BLOCK > (high ? size.HighRows : size.LowRows))
            continue;
          var group = scale * (row + 1) - 1 + (high ? 2 * scale / _BLOCK : scale / _BLOCK);
          if (group <= lastGroup)
            due.Add((group, level, row, high));
        }
    }

    due.Sort();
    foreach (var (_, level, row, high) in due) {
      Emit(level, row, high);
      emitted.Add((level, row, high));
    }

    slots.Add(new(levels, Band.LL, 0, 0, Placeholder: false));
    for (var level = levels; level >= 1; --level)
      for (var row = 0; row < _Blocks(sizes[level - 1].LowRows); ++row)
        foreach (var high in (ReadOnlySpan<bool>)[false, true])
          if (!emitted.Contains((level, row, high)))
            Emit(level, row, high);

    return slots;
  }

  /// <summary>
  /// Reads the plane index: skip tokens (bit 7 clear) advance the plane counter, plane tokens (bit 7 set, bit 6 the
  /// raw flag) code one plane and give its byte length. Both carry 5 value bits in the first byte with bit 5 for
  /// "more", then 7 value bits per byte with bit 7 for "more", least significant group first.
  /// </summary>
  private static List<Plane>?[] _ReadIndex(byte[] codestream, int indexOffset, int planeCount, int slotCount) {
    var planes = new List<Plane>?[slotCount];
    var position = indexOffset;
    var counter = 0L;
    var dataOffset = _PAYLOAD_HEADER;
    var seen = 0;
    while (position < codestream.Length) {
      var first = codestream[position++];
      if ((first & 0xC0) == 0x40)
        throw new NotSupportedException($"MrSID MG3 index token 0x{first:X2} is of a kind no file has shown.");

      long value = first & 0x1F;
      var more = (first & 0x20) != 0;
      for (var shift = 5; more; shift += 7) {
        if (position >= codestream.Length || shift > 40)
          throw new InvalidDataException("MrSID MG3 plane index ends inside a number.");
        var next = codestream[position++];
        value |= (long)(next & 0x7F) << shift;
        more = (next & 0x80) != 0;
      }

      if ((first & 0x80) == 0) {
        counter += value;
        continue;
      }

      var slot = counter / _PLANES_PER_BLOCK;
      if (slot >= slotCount || value > indexOffset - dataOffset - 2)
        throw new InvalidDataException($"MrSID MG3 plane {seen} does not fit the block layout or the plane data.");

      (planes[slot] ??= []).Add(new(_PLANES_PER_BLOCK - 1 - (int)(counter % _PLANES_PER_BLOCK), (first & 0x40) != 0, dataOffset + 2, (int)value));
      dataOffset += 2 + (int)value;
      ++counter;
      ++seen;
    }

    if (seen != planeCount || dataOffset != indexOffset)
      throw new InvalidDataException($"MrSID MG3 index lists {seen} planes over {dataOffset - _PAYLOAD_HEADER} bytes; the header says {planeCount} planes ending at {indexOffset}.");
    if (counter != (long)slotCount * _PLANES_PER_BLOCK)
      throw new NotSupportedException(
        $"MrSID MG3 index numbers {counter} planes where the block layout recovered so far has {slotCount * _PLANES_PER_BLOCK}: "
        + "this picture's layout has not been seen.");

    return planes;
  }

  /// <summary>
  /// Decodes one block's coded planes into signed coefficients, row-major. When the block's lowest coded plane is
  /// <c>p</c> &gt; 0, each significant coefficient gets 2^(p−1) − 1 added to its magnitude at an even position of the
  /// block's raster order and 2^(p−1) at an odd one: on average (2^p − 1)/2, the middle of the integer interval.
  /// </summary>
  private static int[] _DecodeBlock(byte[] codestream, List<Plane> planes, int width, int height, Band band) {
    var count = width * height;
    var magnitude = new int[count];
    var significant = new bool[count];
    var negative = new bool[count];
    var refined = new bool[count];
    var states = new int[_CONTEXT_COUNT];
    var mps = new int[_CONTEXT_COUNT];
    states[0] = 4;
    states[17] = 3;
    states[18] = 46;

    var lowest = _PLANES_PER_BLOCK;
    var previous = _PLANES_PER_BLOCK;
    foreach (var plane in planes) {
      if (plane.Bit >= previous)
        throw new InvalidDataException("MrSID MG3 block lists its planes out of order.");
      previous = plane.Bit;
      if (plane.Bit > 30)
        throw new NotSupportedException("MrSID MG3 coefficient wider than 31 bits.");

      var bit = 1 << plane.Bit;
      IDecisionSource source = plane.Raw
        ? new RawBits(codestream, plane.Offset, plane.Length)
        : new Mq(codestream, plane.Offset, plane.Length, states, mps);

      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = y * width + x;
          var left = x > 0 && significant[at - 1];
          var right = x + 1 < width && significant[at + 1];
          var up = y > 0 && significant[at - width];
          var down = y + 1 < height && significant[at + width];
          var horizontal = (left ? 1 : 0) + (right ? 1 : 0);
          var vertical = (up ? 1 : 0) + (down ? 1 : 0);

          if (significant[at]) {
            int context;
            if (refined[at])
              context = _CX_REFINE_LATER;
            else {
              var diagonal = (y > 0 && x > 0 && significant[at - width - 1])
                || (y > 0 && x + 1 < width && significant[at - width + 1])
                || (y + 1 < height && x > 0 && significant[at + width - 1])
                || (y + 1 < height && x + 1 < width && significant[at + width + 1]);
              context = horizontal + vertical > 0 || diagonal ? _CX_REFINE_FIRST_NEIGHBOURS : _CX_REFINE_FIRST;
            }

            if (source.Next(context) != 0)
              magnitude[at] |= bit;
            refined[at] = true;
            continue;
          }

          var diagonals = (y > 0 && x > 0 && significant[at - width - 1] ? 1 : 0)
            + (y > 0 && x + 1 < width && significant[at - width + 1] ? 1 : 0)
            + (y + 1 < height && x > 0 && significant[at + width - 1] ? 1 : 0)
            + (y + 1 < height && x + 1 < width && significant[at + width + 1] ? 1 : 0);
          if (source.Next(_ZeroContext(horizontal, vertical, diagonals, band)) == 0)
            continue;

          magnitude[at] |= bit;
          var h = Math.Sign((left ? negative[at - 1] ? -1 : 1 : 0) + (right ? negative[at + 1] ? -1 : 1 : 0));
          var v = Math.Sign((up ? negative[at - width] ? -1 : 1 : 0) + (down ? negative[at + width] ? -1 : 1 : 0));
          var (signContext, flip) = _SignContext(h, v);
          negative[at] = (source.Next(signContext) ^ flip) != 0;
          significant[at] = true;
        }

      lowest = plane.Bit;
    }

    // Cut planes: (2^p − 1)/2, a half-integer, rounded down at even and up at odd raster positions of the block,
    // i.e. 2^(p−1) − 1 + (i & 1). Nothing is added to a lossless block or to a coefficient that never became significant.
    var low = lowest > 0 && lowest < _PLANES_PER_BLOCK ? (1 << (lowest - 1)) - 1 : -1;
    var coefficients = new int[count];
    for (var i = 0; i < count; ++i) {
      var value = significant[i] && low >= 0 ? magnitude[i] + low + (i & 1) : magnitude[i];
      coefficients[i] = negative[i] ? -value : value;
    }
    return coefficients;
  }

  /// <summary>T.800 Table D.1: zero-coding context; HL swaps the horizontal and vertical counts, HH has its own table.</summary>
  private static int _ZeroContext(int horizontal, int vertical, int diagonal, Band band) {
    if (band == Band.HL)
      (horizontal, vertical) = (vertical, horizontal);

    if (band == Band.HH) {
      var sum = horizontal + vertical;
      return diagonal switch {
        >= 3 => 8,
        2 => sum >= 1 ? 7 : 6,
        1 => sum >= 2 ? 5 : sum == 1 ? 4 : 3,
        _ => sum >= 2 ? 2 : sum == 1 ? 1 : 0,
      };
    }

    return horizontal switch {
      2 => 8,
      1 => vertical >= 1 ? 7 : diagonal >= 1 ? 6 : 5,
      _ => vertical switch {
        2 => 4,
        1 => 3,
        _ => diagonal >= 2 ? 2 : diagonal,
      },
    };
  }

  /// <summary>T.800 Table D.3: sign context and the bit the decoded symbol is XORed with.</summary>
  private static (int Context, int Flip) _SignContext(int horizontal, int vertical) => (horizontal, vertical) switch {
    (1, 1) => (_CX_SIGN + 4, 0),
    (1, 0) => (_CX_SIGN + 3, 0),
    (1, -1) => (_CX_SIGN + 2, 0),
    (0, 1) => (_CX_SIGN + 1, 0),
    (0, 0) => (_CX_SIGN, 0),
    (0, -1) => (_CX_SIGN + 1, 1),
    (-1, 1) => (_CX_SIGN + 2, 1),
    (-1, 0) => (_CX_SIGN + 3, 1),
    _ => (_CX_SIGN + 4, 1),
  };

  /// <summary>Inverts one level: columns first (the encoder split rows first), then rows.</summary>
  private static int[] _Synthesize(int[] ll, int[][] bands, LevelSize size) {
    int lowRows = size.LowRows, highRows = size.HighRows, lowColumns = size.LowColumns, highColumns = size.HighColumns;
    var rows = size.Rows;
    var columns = size.Columns;

    // Columns: [LL over LH] → low-column half, [HL over HH] → high-column half.
    var lowHalf = new int[rows * lowColumns];
    var highHalf = new int[rows * highColumns];
    _InverseColumns(ll, bands[1], lowHalf, lowRows, highRows, lowColumns);
    _InverseColumns(bands[0], bands[2], highHalf, lowRows, highRows, highColumns);

    var output = new int[rows * columns];
    var even = new int[lowColumns];
    var odd = new int[highColumns];
    var line = new int[columns];
    for (var y = 0; y < rows; ++y) {
      lowHalf.AsSpan(y * lowColumns, lowColumns).CopyTo(even);
      highHalf.AsSpan(y * highColumns, highColumns).CopyTo(odd);
      _Inverse1D(even, odd, line);
      line.CopyTo(output.AsSpan(y * columns, columns));
    }
    return output;
  }

  private static void _InverseColumns(int[] low, int[] high, int[] output, int lowRows, int highRows, int columns) {
    var even = new int[lowRows];
    var odd = new int[highRows];
    var line = new int[lowRows + highRows];
    for (var x = 0; x < columns; ++x) {
      for (var y = 0; y < lowRows; ++y)
        even[y] = low[y * columns + x];
      for (var y = 0; y < highRows; ++y)
        odd[y] = high[y * columns + x];
      _Inverse1D(even, odd, line);
      for (var y = 0; y < line.Length; ++y)
        output[y * columns + x] = line[y];
    }
  }

  /// <summary>
  /// Inverse 5/3 lifting with whole-sample symmetric extension: x[2i] = s[i] − ⟨(d[i−1] + d[i]) / 4⟩, then
  /// x[2i+1] = d[i] + ⟨(x[2i] + x[2i+2]) / 2⟩, where ⟨⟩ rounds to nearest with ties to even.
  /// </summary>
  private static void _Inverse1D(int[] even, int[] odd, int[] output) {
    var evenCount = even.Length;
    var oddCount = odd.Length;
    if (oddCount == 0) {
      even.AsSpan().CopyTo(output);
      return;
    }

    for (var i = 0; i < evenCount; ++i) {
      var before = odd[i > 0 ? i - 1 : 0];
      var after = odd[i < oddCount ? i : oddCount - 1];
      output[2 * i] = even[i] - _RoundHalfEven(before + after, 4);
    }

    var length = evenCount + oddCount;
    for (var i = 0; i < oddCount; ++i) {
      var next = 2 * i + 2 < length ? 2 * i + 2 : 2 * i;
      output[2 * i + 1] = odd[i] + _RoundHalfEven(output[2 * i] + output[next], 2);
    }
  }

  private static int _RoundHalfEven(int numerator, int denominator) {
    var quotient = Math.DivRem(numerator, denominator, out var remainder);
    if (remainder < 0) {
      --quotient;
      remainder += denominator;
    }

    var twice = 2 * remainder;
    if (twice > denominator || (twice == denominator && (quotient & 1) != 0))
      ++quotient;
    return quotient;
  }

  private interface IDecisionSource {
    int Next(int context);
  }

  /// <summary>A raw plane: the decisions as plain bits, most significant first; past the end, zeros.</summary>
  private sealed class RawBits(byte[] data, int offset, int length) : IDecisionSource {
    private int _bit;

    public int Next(int context) {
      var index = _bit >> 3;
      var value = index < length ? (data[offset + index] >> (7 - (_bit & 7))) & 1 : 0;
      ++_bit;
      return value;
    }
  }

  /// <summary>T.800 Annex C MQ decoder over one plane's codeword, with contexts the block's planes share.</summary>
  private sealed class Mq : IDecisionSource {
    private readonly byte[] _data;
    private readonly int _end;
    private readonly int[] _states;
    private readonly int[] _mps;
    private int _position;
    private uint _a;
    private uint _c;
    private int _ct;

    public Mq(byte[] data, int offset, int length, int[] states, int[] mps) {
      _data = data;
      _end = offset + length;
      _states = states;
      _mps = mps;
      _position = offset;
      _c = (uint)_Byte(_position) << 16;
      _ByteIn();
      _c <<= 7;
      _ct -= 7;
      _a = 0x8000;
    }

    private int _Byte(int position) => position < _end ? _data[position] : 0xFF;

    /// <summary>C.3.4 BYTEIN; past the codeword the decoder reads 1-bits.</summary>
    private void _ByteIn() {
      if (_Byte(_position) == 0xFF) {
        if (_Byte(_position + 1) > 0x8F) {
          _c += 0xFF00;
          _ct = 8;
          return;
        }

        ++_position;
        _c += (uint)_Byte(_position) << 9;
        _ct = 7;
        return;
      }

      ++_position;
      _c += (uint)_Byte(_position) << 8;
      _ct = 8;
    }

    public int Next(int context) {
      var state = _states[context];
      var qe = (uint)MqTables.QE[state];
      _a -= qe;
      int decision;
      if ((_c >> 16) < qe) {
        if (_a < qe) {
          decision = _mps[context];
          _states[context] = MqTables.NMPS[state];
        } else {
          decision = 1 - _mps[context];
          if (MqTables.SWITCH[state] != 0)
            _mps[context] = decision;
          _states[context] = MqTables.NLPS[state];
        }

        _a = qe;
      } else {
        _c -= qe << 16;
        if ((_a & 0x8000) != 0)
          return _mps[context];

        if (_a < qe) {
          decision = 1 - _mps[context];
          if (MqTables.SWITCH[state] != 0)
            _mps[context] = decision;
          _states[context] = MqTables.NLPS[state];
        } else {
          decision = _mps[context];
          _states[context] = MqTables.NMPS[state];
        }
      }

      do {
        if (_ct == 0)
          _ByteIn();
        _a <<= 1;
        _c <<= 1;
        --_ct;
      } while ((_a & 0x8000) == 0);

      return decision;
    }
  }
}
