using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// The Dirac / VC-2 decoding process: data units in, pictures out in display order.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/diracdec.c</c> (Marco Gerards, David Conrad, Jordi Ortiz;
/// LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt) and checked clause by clause against
/// SMPTE ST 2042-1:2022 (VC-2) and the Dirac Specification 2.2.3. Every place the two disagree, and
/// which one this follows, is listed in SPEC.md; in short, the bitstream is read as the standard says
/// and the pictures are formed as FFmpeg forms them, because FFmpeg is what the files in circulation
/// were checked against.
/// <para/>
/// What VC-2 version 3 adds is written from ST 2042-1:2022 alone, because FFmpeg has none of it: transforms with
/// further levels across only and another filter along the rows (12.4.4), and pictures cut into fragments (14).
/// </remarks>
internal sealed class DiracStreamDecoder {

  /// <summary>Samples of all three components of one picture beyond which a stream is refused before anything is allocated.</summary>
  internal const long MaximumSamplesPerPicture = 64L << 20;

  internal const int MaximumWaveletDepth = 8;
  private const int _UNIT_HEADER = 13;
  private const int _MAXIMUM_REFERENCES = 8;
  private const int _MAXIMUM_DELAY = 5;

  private readonly DiracCoefficientPlane[] _planes = [new(), new(), new()];
  private readonly DiracMotion _motion = new();
  private readonly List<DiracPicture> _references = [];
  private readonly List<DiracPicture> _delayed = [];
  private readonly Queue<DiracPicture> _ready = new();
  private readonly int[] _codeblockWidths = new int[MaximumWaveletDepth + 1];
  private readonly int[] _codeblockHeights = new int[MaximumWaveletDepth + 1];
  private int[,] _quantMatrix = new int[1, 4];

  private DiracSequenceHeader? _sequence;
  private bool _oldDeltaQuant;
  private int _codeblockMode;
  private long _frameNumber = -1;

  // Per-picture state.
  private int _numRefs;
  private bool _isArith;
  private bool _hqPicture;
  private bool _dcPrediction;
  private bool _zeroResidual;
  private bool _dirac22LowDelay;
  private int _wavelet;
  private int _horizontalWavelet;
  private int _depth;
  private int _horizontalDepth;
  private int _sliceCountX;
  private int _sliceCountY;
  private long _sliceBytesNumerator;
  private long _sliceBytesDenominator;
  private int _prefixBytes;
  private int _sizeScaler;

  // The fragmented picture being gathered (ST 2042-1 14), the parse code of its fragments and its slices so far.
  private DiracPicture? _fragmented;
  private int _fragmentCode;
  private long _fragmentSlices;

  internal DiracSequenceHeader? Sequence => this._sequence;

  /// <summary>Decodes the data units of one packet; returns the pictures now due for display, in display order.</summary>
  internal List<DiracPicture> Decode(byte[] data) {
    var index = 0;
    var size = data.Length;
    for (;;) {
      while (index + _UNIT_HEADER <= size && !_IsPrefix(data, index))
        ++index;
      if (index + _UNIT_HEADER > size)
        break;

      var code = data[index + 4];
      long unitSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(index + 5));
      if (unitSize == 0)
        unitSize = (code & 0x08) != 0 ? size - index : _UNIT_HEADER;
      if (unitSize < _UNIT_HEADER || unitSize > size - index) {
        index += 4;
        continue;
      }

      var picture = this._DecodeUnit(data, index, (int)unitSize, code);
      if (picture != null)
        this._Schedule(picture);
      index += (int)unitSize;
    }

    var due = new List<DiracPicture>(this._ready);
    this._ready.Clear();
    return due;
  }

  /// <summary>Every picture still held for reordering, in display order.</summary>
  /// <remarks>A fragmented picture whose last fragments never came is left out, like any other picture cut short.</remarks>
  internal IEnumerable<DiracPicture> Flush() {
    this._fragmented = null;
    this._DrainDelayed();
    while (this._ready.Count > 0)
      yield return this._ready.Dequeue();
  }

  private static bool _IsPrefix(byte[] data, int index)
    => data[index] == (byte)'B' && data[index + 1] == (byte)'B' && data[index + 2] == (byte)'C' && data[index + 3] == (byte)'D';

  private DiracPicture? _DecodeUnit(byte[] data, int offset, int size, int code) {
    var payload = offset + _UNIT_HEADER;
    var payloadSize = size - _UNIT_HEADER;
    switch (code) {
      case 0x00:
        if (this._sequence == null)
          this._StartSequence(DiracSequenceHeader.Parse(data, payload, payloadSize));
        return null;
      case 0x10:
        this._DrainDelayed();
        this._references.Clear();
        this._sequence = null;
        this._frameNumber = -1;
        this._ExpectNoFragmentedPicture();
        return null;
      case 0x20:
        if (payloadSize > 1 && data[payload] == 1)
          this._oldDeltaQuant = _IsOldSchroedinger(Encoding.ASCII.GetString(data, payload + 1, payloadSize - 1));
        return null;
    }

    if ((code & 0x08) == 0)
      return null;

    var sequence = this._sequence
      ?? throw new InvalidDataException("A Dirac/VC-2 picture arrives before any sequence header.");
    return sequence.MajorVersion >= 3 && (code & 0x8C) == 0x8C
      ? this._DecodeFragment(data, payload, payloadSize, code, sequence)
      : this._DecodePicture(data, payload, payloadSize, code, sequence);
  }

  /// <summary>Schrödinger before 1.0.8 sends no quantiser change for a subband coded as one codeblock.</summary>
  private static bool _IsOldSchroedinger(string text) {
    const string prefix = "Schroedinger ";
    if (!text.StartsWith(prefix, StringComparison.Ordinal))
      return false;

    var parts = text[prefix.Length..].Split('.');
    if (parts.Length < 3 || !int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor))
      return false;

    var third = parts[2];
    var digits = 0;
    while (digits < third.Length && char.IsAsciiDigit(third[digits]))
      ++digits;
    return digits > 0 && int.TryParse(third[..digits], out var patch) && major == 1 && minor == 0 && patch <= 7;
  }

  private void _StartSequence(DiracSequenceHeader header) {
    if (header.LumaDepth != header.ChromaDepth)
      throw new NotSupportedException(
        $"A Dirac/VC-2 sequence codes luma at {header.LumaDepth} bits and colour difference at {header.ChromaDepth}; one picture format cannot hold both.");
    if (header.LumaDepth is < 1 or > 16)
      throw new NotSupportedException($"A Dirac/VC-2 sequence codes {header.LumaDepth}-bit samples; 1 to 16 bits are decoded.");

    var lumaSamples = (long)header.Width * header.PictureHeight;
    var chromaSamples = (long)(header.Width >> header.ChromaShiftX) * (header.PictureHeight >> header.ChromaShiftY);
    if (lumaSamples + 2 * chromaSamples > MaximumSamplesPerPicture)
      throw new NotSupportedException(
        $"A Dirac/VC-2 sequence states {header.Width}x{header.Height} pictures, more than the {MaximumSamplesPerPicture} samples a picture this decoder holds may have.");

    this._sequence = header;
  }

  private void _Schedule(DiracPicture picture) {
    if (picture.Number > this._frameNumber) {
      var due = _Remove(this._delayed, this._frameNumber);
      if (this._delayed.Count >= _MAXIMUM_DELAY) {
        var lowest = this._delayed[0].Number;
        foreach (var held in this._delayed)
          if (held.Number < lowest)
            lowest = held.Number;
        due = _Remove(this._delayed, lowest);
      }

      this._delayed.Add(picture);
      if (due != null) {
        this._ready.Enqueue(due);
        this._frameNumber = due.Number + 1L;
      }
    } else if (picture.Number == this._frameNumber) {
      this._ready.Enqueue(picture);
      this._frameNumber = picture.Number + 1L;
    }
  }

  private void _DrainDelayed() {
    while (this._delayed.Count > 0) {
      var lowest = this._delayed[0];
      foreach (var held in this._delayed)
        if (held.Number < lowest.Number)
          lowest = held;
      this._delayed.Remove(lowest);
      this._ready.Enqueue(lowest);
    }
  }

  private static DiracPicture? _Remove(List<DiracPicture> list, long number) {
    for (var i = list.Count - 1; i >= 0; --i)
      if (list[i].Number == number) {
        var found = list[i];
        list.RemoveAt(i);
        return found;
      }

    return null;
  }

  // ---------------------------------------------------------------------------------------------
  // Picture
  // ---------------------------------------------------------------------------------------------

  /// <summary>Takes from the parse code how the picture's data is coded; returns whether it comes in slices.</summary>
  private bool _ReadPictureKind(int code) {
    this._numRefs = code & 3;
    if (this._numRefs > 2)
      throw new InvalidDataException($"A Dirac picture with parse code 0x{code:X2} states three references; two is the most.");

    this._isArith = (code & 0x48) == 0x08;
    var lowDelay = (code & 0x88) == 0x88;
    this._hqPicture = (code & 0xF8) == 0xE8;
    this._dirac22LowDelay = (code & 0xF8) == 0x88;
    this._dcPrediction = (code & 0x28) == 0x08;
    if (lowDelay && !this._hqPicture && (code & 0xF8) is not (0xC8 or 0x88))
      throw new InvalidDataException($"Parse code 0x{code:X2} marks a low-delay picture of neither the low-delay nor the high-quality kind.");
    if (lowDelay && this._numRefs != 0)
      throw new InvalidDataException($"Parse code 0x{code:X2} states a low-delay picture with references; low-delay pictures are intra only.");

    return lowDelay;
  }

  private static DiracPicture _NewPicture(DiracSequenceHeader sequence, uint number, bool reference) {
    int[] widths = [sequence.Width, sequence.Width >> sequence.ChromaShiftX, sequence.Width >> sequence.ChromaShiftX];
    int[] heights = [sequence.PictureHeight, sequence.PictureHeight >> sequence.ChromaShiftY, sequence.PictureHeight >> sequence.ChromaShiftY];
    return new() {
      Number = number, Reference = reference, Sequence = sequence, Widths = widths, Heights = heights,
      Planes = [new ushort[widths[0] * heights[0]], new ushort[widths[1] * heights[1]], new ushort[widths[2] * heights[2]]],
    };
  }

  /// <summary>
  /// ST 2042-1 14: a fragment without slices opens a picture and brings its transform parameters, the ones
  /// after it bring the slices in raster order. Returns the picture with its last slice, else nothing.
  /// </summary>
  private DiracPicture? _DecodeFragment(byte[] data, int offset, int size, int code, DiracSequenceHeader sequence) {
    var bits = new DiracBitReader(data, offset, size, onesPastEnd: false);
    var number = bits.ReadBits(32);
    bits.ReadBits(16); // fragment_data_length, which takes no part in decoding
    var count = (int)bits.ReadBits(16);
    if (count == 0) {
      this._ExpectNoFragmentedPicture();
      this._ReadPictureKind(code);
      if (this._frameNumber < 0)
        this._frameNumber = number;

      var opened = _NewPicture(sequence, number, reference: false);
      this._ReadTransformParameters(bits, sliced: true, sequence.MajorVersion, opened.Widths[0], opened.Heights[0]);
      this._ConfigurePlanes(opened);
      this._fragmented = opened;
      this._fragmentCode = code;
      this._fragmentSlices = 0;
      return null;
    }

    var picture = this._fragmented
      ?? throw new InvalidDataException($"A fragment of VC-2 picture {number} brings slices, and no fragment with its transform parameters came before.");
    this._fragmented = null; // comes back once the fragment has proved sound
    if (number != picture.Number || code != this._fragmentCode)
      throw new InvalidDataException(
        $"A fragment of VC-2 picture {number} with parse code 0x{code:X2} arrives amid the fragments of picture {picture.Number} with 0x{this._fragmentCode:X2}.");

    var x = bits.ReadBits(16);
    var y = bits.ReadBits(16);
    var total = (long)this._sliceCountX * this._sliceCountY;
    if (y * (long)this._sliceCountX + x != this._fragmentSlices || count > total - this._fragmentSlices)
      throw new InvalidDataException(
        $"A fragment of VC-2 picture {number} brings {count} slices from {x},{y} on, where slice {this._fragmentSlices} of {total} is due.");

    this._DecodeSlices(data, bits, this._fragmentSlices, count);
    this._fragmentSlices += count;
    if (this._fragmentSlices < total) {
      this._fragmented = picture;
      return null;
    }

    this._PredictSlicedDc();
    for (var c = 0; c < 3; ++c)
      this._Reconstruct(picture, c, [], sequence);
    return picture;
  }

  /// <summary>Refuses whatever may not come before the last fragment of a picture, and gives that picture up.</summary>
  private void _ExpectNoFragmentedPicture() {
    if (this._fragmented is not { } picture)
      return;

    this._fragmented = null;
    throw new InvalidDataException(
      $"VC-2 picture {picture.Number} ends after {this._fragmentSlices} of its {(long)this._sliceCountX * this._sliceCountY} slices; the rest of its fragments are missing.");
  }

  private void _ConfigurePlanes(DiracPicture picture) {
    for (var c = 0; c < 3; ++c)
      this._planes[c].Configure(
        picture.Widths[c], picture.Heights[c], this._zeroResidual ? 0 : this._depth, this._zeroResidual ? 0 : this._horizontalDepth);
  }

  private DiracPicture _DecodePicture(byte[] data, int offset, int size, int code, DiracSequenceHeader sequence) {
    this._ExpectNoFragmentedPicture();
    var sliced = this._ReadPictureKind(code);
    var reference = (code & 0x0C) == 0x0C;
    if (this._numRefs != 0 && sequence.LumaDepth != 8)
      throw new NotSupportedException(
        $"A Dirac sequence of {sequence.LumaDepth}-bit samples carries motion-compensated pictures; motion compensation is decoded at eight bits only, as in FFmpeg and Schroedinger.");

    var bits = new DiracBitReader(data, offset, size, onesPastEnd: false);
    var number = bits.ReadBits(32);
    if (this._frameNumber < 0)
      this._frameNumber = number;

    var references = new DiracPicture?[2];
    for (var i = 0; i < this._numRefs; ++i) {
      var wanted = (number + (long)bits.ReadSInt()) & 0xFFFFFFFF;
      var distance = long.MaxValue;
      foreach (var candidate in this._references) {
        if (distance == 0)
          break;
        var gap = Math.Abs(candidate.Number - wanted);
        if (gap < distance) {
          references[i] = candidate;
          distance = gap;
        }
      }

      if (references[i] == null)
        throw new InvalidDataException($"Dirac picture {number} predicts from picture {wanted}, and no reference picture has been decoded.");
    }

    var picture = _NewPicture(sequence, number, reference);
    int lumaWidth = picture.Widths[0], lumaHeight = picture.Heights[0];

    var retiredAt = -1;
    DiracPicture? retired = null;
    if (reference) {
      var retire = (number + (long)bits.ReadSInt()) & 0xFFFFFFFF;
      if (retire != number) {
        retired = _Remove(this._references, retire);
        if (retired != null)
          retiredAt = 0;
      }

      if (this._references.Count >= _MAXIMUM_REFERENCES)
        this._references.RemoveAt(0);
      this._references.Add(picture);
    }

    try {
      if (this._numRefs > 0) {
        this._motion.ReadPredictionParameters(bits, this._numRefs, sequence.ChromaShiftX, sequence.ChromaShiftY);
        this._motion.ReadBlockMotionData(data, bits, this._numRefs, lumaWidth, lumaHeight);
      }

      this._ReadTransformParameters(bits, sliced, sequence.MajorVersion, lumaWidth, lumaHeight);
      this._ConfigurePlanes(picture);

      if (!this._zeroResidual) {
        if (sliced) {
          this._DecodeSlices(data, bits, 0, (long)this._sliceCountX * this._sliceCountY);
          this._PredictSlicedDc();
        } else
          for (var c = 0; c < 3; ++c)
            this._DecodeComponent(data, bits, c);
      }

      for (var c = 0; c < 3; ++c)
        this._Reconstruct(picture, c, references, sequence);
    } catch {
      if (reference) {
        this._references.Remove(picture);
        if (retired != null && retiredAt >= 0)
          this._references.Insert(0, retired);
      }

      throw;
    }

    return picture;
  }

  private void _ReadTransformParameters(DiracBitReader bits, bool sliced, int majorVersion, int lumaWidth, int lumaHeight) {
    bits.ByteAlign();
    this._zeroResidual = this._numRefs > 0 && bits.ReadBool();
    if (this._zeroResidual)
      return;

    this._wavelet = bits.ReadUIntAsInt();
    if (this._wavelet > 6)
      throw new InvalidDataException($"A Dirac/VC-2 picture names wavelet {this._wavelet}; ST 2042-1 Table 15 defines 0 to 6.");

    this._depth = bits.ReadUIntAsInt();
    if (this._depth > MaximumWaveletDepth)
      throw new NotSupportedException($"A Dirac/VC-2 picture states a {this._depth}-level transform; up to {MaximumWaveletDepth} levels are decoded.");
    if (this._depth == 0 && !sliced)
      throw new InvalidDataException("A Dirac core-syntax picture states a transform of no levels.");

    this._horizontalWavelet = this._wavelet;
    this._horizontalDepth = 0;
    if (!sliced) {
      if (bits.ReadBool()) {
        for (var i = 0; i <= this._depth; ++i) {
          var width = bits.ReadUIntAsInt();
          if (width < 1 || width > lumaWidth >> (this._depth - i))
            throw new InvalidDataException($"A Dirac picture states {width} codeblocks across level {i}, which does not fit its subbands.");
          var height = bits.ReadUIntAsInt();
          if (height < 1 || height > lumaHeight >> (this._depth - i))
            throw new InvalidDataException($"A Dirac picture states {height} codeblocks down level {i}, which does not fit its subbands.");
          this._codeblockWidths[i] = width;
          this._codeblockHeights[i] = height;
        }

        this._codeblockMode = bits.ReadUIntAsInt();
        if (this._codeblockMode > 1)
          throw new InvalidDataException($"A Dirac picture states codeblock mode {this._codeblockMode}; only 0 and 1 exist.");
      } else
        for (var i = 0; i <= this._depth; ++i)
          this._codeblockWidths[i] = this._codeblockHeights[i] = 1;

      return;
    }

    if (majorVersion >= 3)
      this._ReadExtendedTransformParameters(bits);

    this._sliceCountX = bits.ReadUIntAsInt();
    this._sliceCountY = bits.ReadUIntAsInt();
    if (this._sliceCountX == 0 || this._sliceCountY == 0 || this._sliceCountX > lumaWidth || this._sliceCountY > lumaHeight)
      throw new InvalidDataException(
        $"A VC-2 picture states {this._sliceCountX}x{this._sliceCountY} slices for a {lumaWidth}x{lumaHeight} picture.");

    if (!this._hqPicture) {
      this._sliceBytesNumerator = bits.ReadUInt();
      this._sliceBytesDenominator = bits.ReadUInt();
      if (this._sliceBytesDenominator == 0)
        throw new InvalidDataException("A VC-2 low-delay picture states a slice size with a zero denominator.");
      if (this._sliceBytesNumerator < this._sliceBytesDenominator)
        throw new InvalidDataException(
          $"A VC-2 low-delay picture states slices of {this._sliceBytesNumerator}/{this._sliceBytesDenominator} bytes; ST 2042-1 12.4.5.2 asks for one at least.");
    } else {
      this._prefixBytes = bits.ReadUIntAsInt();
      this._sizeScaler = bits.ReadUIntAsInt();
      if (this._prefixBytes >= int.MaxValue / 8)
        throw new InvalidDataException($"A VC-2 high-quality picture states {this._prefixBytes} slice prefix bytes.");
    }

    if (bits.ReadBool()) {
      this._quantMatrix = new int[Math.Max(this._depth + this._horizontalDepth, 1), 4];
      foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(this._depth, this._horizontalDepth))
        this._quantMatrix[level, orientation] = bits.ReadUIntAsInt();
    } else {
      this._quantMatrix = DiracTables.DefaultQuantMatrix(this._wavelet, this._horizontalWavelet, this._depth, this._horizontalDepth)
        ?? throw new InvalidDataException(
          $"A VC-2 picture with filters {this._wavelet} and {this._horizontalWavelet} over {this._depth} levels and {this._horizontalDepth} across only omits its quantisation matrix; ST 2042-1 Annex D has no default for it.");
    }
  }

  /// <summary>ST 2042-1 12.4.4: another filter along the rows, and further levels across only.</summary>
  private void _ReadExtendedTransformParameters(DiracBitReader bits) {
    if (bits.ReadBool()) {
      this._horizontalWavelet = bits.ReadUIntAsInt();
      if (this._horizontalWavelet > 6)
        throw new InvalidDataException($"A VC-2 picture names horizontal wavelet {this._horizontalWavelet}; ST 2042-1 Table 15 defines 0 to 6.");
    }

    if (bits.ReadBool())
      this._horizontalDepth = bits.ReadUIntAsInt();
    if (this._horizontalDepth > MaximumWaveletDepth - this._depth)
      throw new NotSupportedException(
        $"A VC-2 picture states a transform of {this._depth} levels and {this._horizontalDepth} across only; up to {MaximumWaveletDepth} together are decoded.");
  }

  // ---------------------------------------------------------------------------------------------
  // Core syntax coefficients (Dirac Specification 13.4)
  // ---------------------------------------------------------------------------------------------

  private void _DecodeComponent(byte[] data, DiracBitReader bits, int component) {
    var plane = this._planes[component];
    var damaged = 0;
    var failed = 0;
    var bands = new List<(DiracSubband Band, long Start, long Length)>();

    for (var level = 0; level < this._depth; ++level) {
      var levelBands = new List<(DiracSubband Band, long Start, long Length)>();
      for (var orientation = level == 0 ? 0 : 1; orientation < 4; ++orientation) {
        var band = plane.Bands[level, orientation];
        bits.ByteAlign();
        long length = bits.ReadUInt();
        if (length == 0) {
          levelBands.Add((band, 0, 0));
          continue;
        }

        var quant = bits.ReadUInt();
        if (quant >= 116)
          throw new InvalidDataException($"A Dirac subband states quantisation index {quant}; core-syntax pictures are decoded up to 115.");
        band.Quant = (int)quant;
        bits.ByteAlign();
        var available = Math.Max(bits.BitsLeft / 8, 0);
        if (length > available) {
          length = available;
          ++damaged;
        }

        levelBands.Add((band, bits.Position >> 3, length));
        bits.Seek(bits.Position + length * 8);
      }

      if (this._isArith)
        foreach (var (band, start, length) in levelBands)
          if (!this._DecodeBand(data, band, start, length))
            ++failed;

      bands.AddRange(levelBands);
    }

    if (!this._isArith)
      foreach (var (band, start, length) in bands)
        if (!this._DecodeBand(data, band, start, length))
          ++failed;

    if (damaged + failed > (this._depth * 3 + 1) / 2)
      throw new InvalidDataException($"Too many subbands of a Dirac picture's component {component} are damaged to decode it.");
  }

  /// <summary>Dirac Specification 13.4.2 <c>subband()</c> after its header; false where FFmpeg would count the band as damaged.</summary>
  private bool _DecodeBand(byte[] data, DiracSubband band, long start, long length) {
    if (length == 0)
      return true;

    var codeblockIndex = band.Level + (band.Orientation != DiracCoefficientPlane.OrientationLowLow ? 1 : 0);
    var codeblocksX = this._codeblockWidths[codeblockIndex];
    var codeblocksY = this._codeblockHeights[codeblockIndex];
    var single = codeblocksX + codeblocksY == 2;
    var arith = this._isArith ? new DiracArithmeticDecoder(data, (int)start, length) : null;
    var golomb = this._isArith ? null : new DiracBitReader(data, (int)start, (int)length, onesPastEnd: true);

    try {
      var top = 0;
      for (var cy = 0; cy < codeblocksY; ++cy) {
        var bottom = (int)(band.Height * (cy + 1L) / codeblocksY);
        var left = 0;
        for (var cx = 0; cx < codeblocksX; ++cx) {
          var right = (int)(band.Width * (cx + 1L) / codeblocksX);
          if (!this._DecodeCodeblock(band, arith, golomb, left, right, top, bottom, single))
            return false;
          left = right;
        }

        top = bottom;
      }
    } catch (InvalidDataException) {
      return false;
    }

    if (band.Orientation == DiracCoefficientPlane.OrientationLowLow && this._numRefs == 0)
      this._PredictDc(band);
    return true;
  }

  private bool _DecodeCodeblock(
    DiracSubband band, DiracArithmeticDecoder? arith, DiracBitReader? golomb, int left, int right, int top, int bottom, bool single) {
    if (!single) {
      var zero = arith != null ? arith.ReadBit(DiracArithmeticDecoder.ContextZeroBlock) : golomb!.ReadBit();
      if (zero != 0)
        return true;
    }

    if (this._codeblockMode != 0 && !(this._oldDeltaQuant && single)) {
      long delta = arith != null
        ? arith.ReadSInt(DiracArithmeticDecoder.ContextDeltaQuantFollow, DiracArithmeticDecoder.ContextDeltaQuantData)
        : golomb!.ReadSInt();
      if (band.Quant + delta < 0 || band.Quant + delta > int.MaxValue)
        return false;
      band.Quant += (int)delta;
    }

    if (band.Quant >= 116) {
      band.Quant = 0;
      return false;
    }

    var intra = this._numRefs == 0;
    var buffer = band.Buffer;

    if (arith != null) {
      for (var y = top; y < bottom; ++y) {
        if (arith.IsDamaged)
          return false;
        for (var x = left; x < right; ++x)
          this._ArithCoefficient(arith, band, buffer, x, y, intra);
      }

      return true;
    }

    for (var y = top; y < bottom; ++y) {
      if (golomb!.BitsLeft < 1)
        return false;
      var row = band.Offset + y * band.Stride;
      for (var x = left; x < right; ++x)
        buffer[row + x] = DiracQuantiser.Signed(golomb.ReadSIntLong(), band.Quant, intra);
    }

    return true;
  }

  private void _ArithCoefficient(DiracArithmeticDecoder arith, DiracSubband band, int[] buffer, int x, int y, bool intra) {
    var at = band.Offset + y * band.Stride + x;
    var above = at - band.Stride;
    var context = DiracArithmeticDecoder.ContextZeroParentZeroNeighbourhoodFollow1;
    var signPrediction = 0;
    if (band.Parent is { } parent && buffer[parent.Offset + parent.Stride * (y >> 1) + (x >> 1)] != 0)
      context += 2;
    if (band.Orientation == DiracCoefficientPlane.OrientationHighLow)
      signPrediction = buffer[above];
    if (x > 0) {
      if ((buffer[at - 1] | buffer[above] | buffer[above - 1]) == 0)
        ++context;
      if (band.Orientation == DiracCoefficientPlane.OrientationLowHigh)
        signPrediction = buffer[at - 1];
    } else if (buffer[above] == 0)
      ++context;

    var magnitude = (uint)arith.ReadUInt(context, DiracArithmeticDecoder.ContextCoefficientData);
    if (magnitude == 0) {
      buffer[at] = 0;
      return;
    }

    var value = DiracQuantiser.Magnitude(magnitude, band.Quant, intra);
    var signContext = DiracArithmeticDecoder.ContextSignZero + (signPrediction > 0 ? 1 : 0) - (signPrediction < 0 ? 1 : 0);
    buffer[at] = arith.ReadBit(signContext) != 0 ? -value : value;
  }

  /// <summary>ST 2042-1 13.4 <c>dc_prediction</c> in FFmpeg's integer form of the three-way mean.</summary>
  private void _PredictDc(DiracSubband band) {
    var buffer = band.Buffer;
    var row = band.Offset;
    for (var x = 1; x < band.Width; ++x)
      buffer[row + x] = unchecked(buffer[row + x] + buffer[row + x - 1]);

    for (var y = 1; y < band.Height; ++y) {
      var above = row;
      row += band.Stride;
      buffer[row] = unchecked(buffer[row] + buffer[above]);
      for (var x = 1; x < band.Width; ++x) {
        var sum = unchecked(buffer[row + x - 1] + buffer[above + x] + buffer[above + x - 1]);
        buffer[row + x] = unchecked(buffer[row + x] + (unchecked((int)(((uint)sum + 1u) * 21845u + 10922u)) >> 16));
      }
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Low-delay and high-quality slices (ST 2042-1 13.5)
  // ---------------------------------------------------------------------------------------------

  /// <summary>Decodes <paramref name="count"/> slices in raster order, <paramref name="first"/> being the number of the first.</summary>
  private void _DecodeSlices(byte[] data, DiracBitReader bits, long first, long count) {
    bits.ByteAlign();
    var position = bits.Position >> 3;
    var end = (bits.Position + bits.BitsLeft) >> 3;
    for (var n = first; n < first + count; ++n) {
      var sx = (int)(n % this._sliceCountX);
      var sy = (int)(n / this._sliceCountX);
      long bytes;
      if (this._hqPicture) {
        bytes = this._prefixBytes + 1L;
        for (var c = 0; c < 3; ++c) {
          if (position + bytes >= end)
            throw new InvalidDataException($"VC-2 high-quality slice {sx},{sy} runs past the end of its picture.");
          bytes += data[position + bytes] * (long)this._sizeScaler + 1;
        }
      } else
        bytes = (n + 1) * this._sliceBytesNumerator / this._sliceBytesDenominator - n * this._sliceBytesNumerator / this._sliceBytesDenominator;

      if (bytes > end - position)
        throw new InvalidDataException($"VC-2 slice {sx},{sy} states {bytes} bytes and {end - position} remain in its picture.");

      if (this._hqPicture)
        this._DecodeHighQualitySlice(data, position, sx, sy);
      else
        this._DecodeLowDelaySlice(data, position, bytes, sx, sy);
      position += bytes;
    }
  }

  private void _PredictSlicedDc() {
    if (this._dcPrediction)
      foreach (var plane in this._planes)
        this._PredictDc(plane.Bands[0, 0]);
  }

  private void _DecodeLowDelaySlice(byte[] data, long position, long bytes, int sx, int sy) {
    var slice = new DiracBitReader(data, position * 8, (position + bytes) * 8, onesPastEnd: true);
    var qindex = (int)slice.ReadBits(7);
    // ST 2042-1 13.5.3.1 states the length in intlog2(8 * bytes - 7) bits. The Schroedinger encoder, whose pictures
    // have the parse code of Dirac 2.2, spends one more where the slice size is a power of two, and four on one byte.
    var largest = this._dirac22LowDelay ? 8 * bytes : 8 * (bytes - 1);
    var lengthBits = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)largest);
    long lumaBits = 0;
    for (var i = 0; i < lengthBits; ++i)
      lumaBits = (lumaBits << 1) | (uint)slice.ReadBit();

    var lumaStart = slice.Position;
    var available = (position + bytes) * 8 - lumaStart;
    if (lumaBits > available)
      lumaBits = available;

    var luma = new DiracBitReader(data, lumaStart, lumaStart + lumaBits, onesPastEnd: true);
    var chroma = new DiracBitReader(data, lumaStart + lumaBits, (position + bytes) * 8, onesPastEnd: true);
    foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(this._depth, this._horizontalDepth))
      this._SliceBand(luma, qindex, level, orientation, sx, sy, this._planes[0], null);
    foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(this._depth, this._horizontalDepth))
      this._SliceBand(chroma, qindex, level, orientation, sx, sy, this._planes[1], this._planes[2]);
  }

  private void _SliceBand(DiracBitReader bits, int qindex, int level, int orientation, int sx, int sy, DiracCoefficientPlane first, DiracCoefficientPlane? second) {
    var quant = Math.Max(qindex - this._quantMatrix[level, orientation], 0);
    if (quant > DiracQuantiser.MaximumIndex)
      throw new InvalidDataException($"A VC-2 slice states quantisation index {quant}.");

    var band = first.Bands[level, orientation];
    var left = (int)((long)band.Width * sx / this._sliceCountX);
    var right = (int)((long)band.Width * (sx + 1) / this._sliceCountX);
    var top = (int)((long)band.Height * sy / this._sliceCountY);
    var bottom = (int)((long)band.Height * (sy + 1) / this._sliceCountY);
    var other = second?.Bands[level, orientation];
    for (var y = top; y < bottom; ++y) {
      var row = band.Offset + y * band.Stride;
      var otherRow = other == null ? 0 : other.Offset + y * other.Stride;
      for (var x = left; x < right; ++x) {
        first.Buffer[row + x] = DiracQuantiser.Signed(bits.ReadSIntLong(), quant, intra: true);
        if (second != null)
          second.Buffer[otherRow + x] = DiracQuantiser.Signed(bits.ReadSIntLong(), quant, intra: true);
      }
    }
  }

  private void _DecodeHighQualitySlice(byte[] data, long position, int sx, int sy) {
    var at = position + this._prefixBytes;
    var qindex = data[at++];
    for (var c = 0; c < 3; ++c) {
      var length = data[at++] * (long)this._sizeScaler;
      var bits = new DiracBitReader(data, at * 8, (at + length) * 8, onesPastEnd: true);
      foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(this._depth, this._horizontalDepth))
        this._SliceBand(bits, qindex, level, orientation, sx, sy, this._planes[c], null);
      at += length;
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Reconstruction
  // ---------------------------------------------------------------------------------------------

  private void _Reconstruct(DiracPicture picture, int component, DiracPicture?[] references, DiracSequenceHeader sequence) {
    var plane = this._planes[component];
    if (!this._zeroResidual)
      DiracInverseWavelet.Synthesise(plane.Buffer, plane.Origin, plane.PaddedWidth, plane.PaddedHeight, plane.Stride,
        this._wavelet, this._horizontalWavelet, this._depth, this._horizontalDepth, plane.Temp);

    var width = picture.Widths[component];
    var height = picture.Heights[component];
    var output = picture.Planes[component];
    if (this._numRefs == 0) {
      var depth = sequence.LumaDepth;
      var offset = 1 << (depth - 1);
      var maximum = (1 << depth) - 1;
      for (var y = 0; y < height; ++y) {
        var row = plane.Origin + y * plane.Stride;
        for (var x = 0; x < width; ++x) {
          var value = (long)plane.Buffer[row + x] + offset;
          output[y * width + x] = (ushort)(value < 0 ? 0 : value > maximum ? maximum : value);
        }
      }

      return;
    }

    var motionReferences = new DiracMotion.ReferencePlane?[2];
    for (var i = 0; i < this._numRefs; ++i)
      motionReferences[i] = references[i]!.MotionPlane(component);

    this._motion.Compensate(
      this._numRefs, motionReferences, width, height, sequence.ChromaShiftX, sequence.ChromaShiftY, component > 0, component,
      plane.Buffer, plane.Origin, plane.Stride, output);
  }
}
