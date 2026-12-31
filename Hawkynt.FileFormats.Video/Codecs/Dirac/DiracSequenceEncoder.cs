using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// Writes one frame as a complete VC-2 high-quality-profile sequence: sequence header, one picture (two
/// when coding fields), end of sequence.
/// </summary>
/// <remarks>
/// Written from SMPTE ST 2042-1:2022: the parse info header (10.5), the sequence header (11), the
/// picture header and transform parameters (12), the high-quality slice (13.5.4), fragments (14) and the forward
/// transform of <see cref="DiracForwardWavelet"/>. Every frame is its own sequence, the way FFmpeg's VC-2
/// encoder writes them too, so any packet can be decoded, cut or copied on its own.
/// <para/>
/// The sequence header names base video format 0 and overrides every parameter it can, at level 0
/// (unconstrained), so no decoder has to know a preset to read the size, sampling, depth or rate.
/// Signal range and colour specification use only the presets FFmpeg reads (Table 10 up to 4, Table 11
/// up to 4): eight-bit pictures are labelled full or video range as the source says; ten- and twelve-bit
/// pictures are always labelled video range, because the full-range presets of 2022 are not read by FFmpeg.
/// <para/>
/// The quantiser divides with the dead zone of a floor: the magnitude times four over the quantisation
/// factor, which index 0 (factor 4) leaves untouched. Reconstruction adds the standard's half-step offset.
/// </remarks>
internal sealed class DiracSequenceEncoder {

  private readonly DiracEncoderOptions _options;
  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaFormat;
  private readonly int _depth;
  private readonly bool _fullRange;
  private readonly int _colorSpec;
  private readonly (int Numerator, int Denominator) _frameRate;
  private readonly DiracCoefficientPlane[] _planes = [new(), new(), new()];
  private readonly int[,] _quantMatrix;
  private readonly bool _customMatrix;
  private uint _pictureNumber;

  /// <summary>Prepares to write sequences of one picture format.</summary>
  /// <param name="options">The filter, depth, quantiser, slice size and field coding.</param>
  /// <param name="width">The frame width.</param>
  /// <param name="height">The frame height.</param>
  /// <param name="chromaFormat">0 for 4:4:4, 1 for 4:2:2, 2 for 4:2:0.</param>
  /// <param name="depth">The sample depth, 8, 10 or 12.</param>
  /// <param name="fullRange">Whether 8-bit samples use the full 0..255 range.</param>
  /// <param name="colorSpec">The Table 11 colour specification preset to state, or -1 to leave the base format's.</param>
  /// <param name="frameRate">The frame rate as numerator and denominator.</param>
  internal DiracSequenceEncoder(
    DiracEncoderOptions options, int width, int height, int chromaFormat, int depth, bool fullRange, int colorSpec, (int, int) frameRate) {
    this._options = options;
    this._width = width;
    this._height = height;
    this._chromaFormat = chromaFormat;
    this._depth = depth;
    this._fullRange = depth == 8 && fullRange;
    this._colorSpec = colorSpec;
    this._frameRate = frameRate;

    // Annex D where it has a matrix for the transform, else a flat one that is written out; the matrix of
    // a transform of no levels is flat too and has always been written.
    var standard = options.Depth + options.HorizontalDepth == 0
      ? null
      : DiracTables.DefaultQuantMatrix(options.Wavelet, options.RowWavelet, options.Depth, options.HorizontalDepth);
    this._customMatrix = standard == null;
    this._quantMatrix = standard ?? new int[Math.Max(options.Depth + options.HorizontalDepth, 1), 4];
  }

  private int ChromaShiftX => this._chromaFormat == 0 ? 0 : 1;
  private int ChromaShiftY => this._chromaFormat == 2 ? 1 : 0;

  /// <summary>Encodes one frame given as three planes of samples at the coded depth.</summary>
  internal byte[] Encode(int[][] planes) {
    var units = new List<(byte Code, byte[] Payload)> { (0x00, this._SequenceHeader()) };
    if (this._options.FieldCoding) {
      this._AddPicture(units, planes, 0, 2);
      this._AddPicture(units, planes, 1, 2);
    } else
      this._AddPicture(units, planes, 0, 1);
    units.Add((0x10, []));

    var total = 0;
    foreach (var (_, payload) in units)
      total += 13 + payload.Length;

    var output = new byte[total];
    var at = 0;
    var previous = 0;
    foreach (var (code, payload) in units) {
      var size = 13 + payload.Length;
      output[at] = (byte)'B';
      output[at + 1] = (byte)'B';
      output[at + 2] = (byte)'C';
      output[at + 3] = (byte)'D';
      output[at + 4] = code;
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(at + 5), code == 0x10 ? 0u : (uint)size);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(at + 9), (uint)previous);
      payload.CopyTo(output.AsSpan(at + 13));
      previous = size;
      at += size;
    }

    return output;
  }

  private byte[] _SequenceHeader() {
    var bits = new DiracBitWriter();
    bits.WriteUInt((uint)this._options.MajorVersion);
    bits.WriteUInt(0);
    bits.WriteUInt(3); // profile: high quality
    bits.WriteUInt(0); // level: unconstrained
    // Base video format 0 for frames; for fields 12 (1080i50), the first that states the top field first,
    // because top_field_first is the one parameter only a base video format can set (11.4.5).
    bits.WriteUInt(this._options.FieldCoding ? 12u : 0u);
    bits.WriteBool(true);
    bits.WriteUInt((uint)this._width);
    bits.WriteUInt((uint)this._height);
    bits.WriteBool(true);
    bits.WriteUInt((uint)this._chromaFormat);
    bits.WriteBool(true);
    bits.WriteUInt(this._options.FieldCoding ? 1u : 0u);
    bits.WriteBool(true);
    bits.WriteUInt(0);
    bits.WriteUInt((uint)this._frameRate.Numerator);
    bits.WriteUInt((uint)this._frameRate.Denominator);
    bits.WriteBool(true);
    bits.WriteUInt(1); // square pixels
    bits.WriteBool(true);
    bits.WriteUInt((uint)this._width);
    bits.WriteUInt((uint)this._height);
    bits.WriteUInt(0);
    bits.WriteUInt(0);
    bits.WriteBool(true);
    bits.WriteUInt(this._depth switch {
      8 => this._fullRange ? 1u : 2u,
      10 => 3u,
      _ => 4u,
    });
    bits.WriteBool(this._colorSpec >= 0);
    if (this._colorSpec >= 0)
      bits.WriteUInt((uint)this._colorSpec);
    bits.WriteUInt(this._options.FieldCoding ? 1u : 0u);
    return bits.ToArray();
  }

  /// <summary>Codes one picture and adds it as one data unit, or as a run of fragments.</summary>
  private void _AddPicture(List<(byte Code, byte[] Payload)> units, int[][] planes, int firstRow, int rowStep) {
    var options = this._options;
    var pictureHeight = this._height / rowStep;
    var offset = 1 << (this._depth - 1);

    for (var c = 0; c < 3; ++c) {
      var width = c == 0 ? this._width : this._width >> this.ChromaShiftX;
      var frameHeight = c == 0 ? this._height : this._height >> this.ChromaShiftY;
      var height = c == 0 ? pictureHeight : pictureHeight >> this.ChromaShiftY;
      var plane = this._planes[c];
      plane.Configure(width, height, options.Depth, options.HorizontalDepth);
      var source = planes[c];
      for (var y = 0; y < plane.PaddedHeight; ++y) {
        var sourceRow = Math.Min(y, height - 1) * rowStep + firstRow;
        if (rowStep > 1)
          sourceRow = Math.Min(sourceRow, frameHeight - 1);
        var row = plane.Origin + y * plane.Stride;
        for (var x = 0; x < plane.PaddedWidth; ++x)
          plane.Buffer[row + x] = source[sourceRow * width + Math.Min(x, width - 1)] - offset;
      }

      DiracForwardWavelet.Analyse(plane.Buffer, plane.Origin, plane.PaddedWidth, plane.PaddedHeight, plane.Stride,
        options.Wavelet, options.RowWavelet, options.Depth, options.HorizontalDepth);
    }

    var sliceCountX = Math.Clamp(this._planes[0].PaddedWidth / Math.Max(options.SliceWidth, 1), 1, this._width);
    var sliceCountY = Math.Clamp(this._planes[0].PaddedHeight / Math.Max(options.SliceHeight, 1), 1, pictureHeight);
    var slices = new List<(int Quantiser, byte[][] Components)>(sliceCountX * sliceCountY);
    var budgetBits = options.BitsPerPixel > 0
      ? options.BitsPerPixel * this._width * pictureHeight / (sliceCountX * (double)sliceCountY)
      : double.PositiveInfinity;

    var largest = 0;
    for (var sy = 0; sy < sliceCountY; ++sy)
      for (var sx = 0; sx < sliceCountX; ++sx) {
        var quantiser = this._ChooseQuantiser(sx, sy, sliceCountX, sliceCountY, budgetBits);
        var components = new byte[3][];
        for (var c = 0; c < 3; ++c) {
          components[c] = this._SliceComponent(c, sx, sy, sliceCountX, sliceCountY, quantiser);
          largest = Math.Max(largest, components[c].Length);
        }

        slices.Add((quantiser, components));
      }

    var scaler = Math.Max(1, (largest + 254) / 255);
    var bits = new DiracBitWriter();
    bits.WriteUInt((uint)options.Wavelet);
    bits.WriteUInt((uint)options.Depth);
    if (options.MajorVersion >= 3) {
      bits.WriteBool(options.RowWavelet != options.Wavelet);
      if (options.RowWavelet != options.Wavelet)
        bits.WriteUInt((uint)options.RowWavelet);
      bits.WriteBool(options.HorizontalDepth > 0);
      if (options.HorizontalDepth > 0)
        bits.WriteUInt((uint)options.HorizontalDepth);
    }

    bits.WriteUInt((uint)sliceCountX);
    bits.WriteUInt((uint)sliceCountY);
    bits.WriteUInt(0); // prefix bytes
    bits.WriteUInt((uint)scaler);
    bits.WriteBool(this._customMatrix);
    if (this._customMatrix)
      foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(options.Depth, options.HorizontalDepth))
        bits.WriteUInt((uint)this._quantMatrix[level, orientation]);
    bits.ByteAlign();

    var number = this._pictureNumber++;
    var fragmented = options.SlicesPerFragment > 0;
    var data = new List<byte>();
    _WriteBigEndian(data, number, 4);
    if (fragmented) {
      _WriteBigEndian(data, 0, 2); // fragment_data_length, which the standard leaves undefined
      _WriteBigEndian(data, 0, 2); // no slices: this one brings the transform parameters
    }

    data.AddRange(bits.ToArray());
    for (var n = 0; n < slices.Count; ++n) {
      if (fragmented && n % options.SlicesPerFragment == 0) {
        units.Add((0xEC, [.. data]));
        data.Clear();
        _WriteBigEndian(data, number, 4);
        _WriteBigEndian(data, 0, 2);
        _WriteBigEndian(data, (uint)Math.Min(options.SlicesPerFragment, slices.Count - n), 2);
        _WriteBigEndian(data, (uint)(n % sliceCountX), 2);
        _WriteBigEndian(data, (uint)(n / sliceCountX), 2);
      }

      var (quantiser, components) = slices[n];
      data.Add((byte)quantiser);
      foreach (var component in components) {
        var length = (component.Length + scaler - 1) / scaler;
        data.Add((byte)length);
        data.AddRange(component);
        for (var i = component.Length; i < length * scaler; ++i)
          data.Add(0xFF);
      }
    }

    units.Add((fragmented ? (byte)0xEC : (byte)0xE8, [.. data]));
  }

  private static void _WriteBigEndian(List<byte> data, uint value, int bytes) {
    for (var shift = 8 * (bytes - 1); shift >= 0; shift -= 8)
      data.Add((byte)(value >> shift));
  }

  private int _ChooseQuantiser(int sx, int sy, int countX, int countY, double budgetBits) {
    var low = this._options.Quantiser;
    if (double.IsPositiveInfinity(budgetBits) || this._SliceBits(sx, sy, countX, countY, low) <= budgetBits)
      return low;

    var high = DiracQuantiser.MaximumIndex;
    while (low < high) {
      var middle = (low + high) / 2;
      if (this._SliceBits(sx, sy, countX, countY, middle) <= budgetBits)
        high = middle;
      else
        low = middle + 1;
    }

    return low;
  }

  private long _SliceBits(int sx, int sy, int countX, int countY, int quantiser) {
    long total = 32;
    for (var c = 0; c < 3; ++c) {
      long bits = 0;
      this._VisitSlice(c, sx, sy, countX, countY, quantiser, value => bits += DiracBitWriter.SIntLength(value));
      total += (bits + 7) & ~7L;
    }

    return total;
  }

  private byte[] _SliceComponent(int component, int sx, int sy, int countX, int countY, int quantiser) {
    var bits = new DiracBitWriter();
    this._VisitSlice(component, sx, sy, countX, countY, quantiser, bits.WriteSInt);
    return bits.ToArray();
  }

  private void _VisitSlice(int component, int sx, int sy, int countX, int countY, int quantiser, Action<int> visit) {
    var plane = this._planes[component];
    foreach (var (level, orientation) in DiracCoefficientPlane.CodingOrder(this._options.Depth, this._options.HorizontalDepth)) {
      var band = plane.Bands[level, orientation];
      var exact = DiracTables.QuantFactor(Math.Max(quantiser - this._quantMatrix[level, orientation], 0));
      var factor = exact > (Int128)long.MaxValue / 8 ? long.MaxValue : (long)exact;
      var left = (int)((long)band.Width * sx / countX);
      var right = (int)((long)band.Width * (sx + 1) / countX);
      var top = (int)((long)band.Height * sy / countY);
      var bottom = (int)((long)band.Height * (sy + 1) / countY);
      for (var y = top; y < bottom; ++y) {
        var row = band.Offset + y * band.Stride;
        for (var x = left; x < right; ++x) {
          var value = (long)plane.Buffer[row + x];
          var magnitude = (Math.Abs(value) << 2) / factor;
          visit((int)(value < 0 ? -magnitude : magnitude));
        }
      }
    }
  }
}
