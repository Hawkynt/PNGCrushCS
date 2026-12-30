using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace FileFormat.JpegXs;

/// <summary>Turns a codestream into the samples of its components.</summary>
internal static class JpegXsDecoder {

  /// <summary>Marker, length and index of a slice header.</summary>
  internal const int SliceHeaderBytes = 6;

  /// <summary>Coefficients one bit can stand for at most: an insignificant run of eight groups of four.</summary>
  private const int _CoefficientsPerBit = 32;

  /// <summary>Decodes every component.</summary>
  /// <exception cref="InvalidDataException">The codestream is damaged or cut off.</exception>
  public static ushort[][] Decode(ReadOnlyMemory<byte> data, JpegXsHeader header) {
    var layout = new JpegXsLayout(header);
    _Guard(data.Length - header.SlicesAt, header, layout);
    var slices = _FindSlices(data.Span, header, layout);

    var planes = new int[header.Components.Length][];
    for (var i = 0; i < planes.Length; ++i)
      planes[i] = new int[header.ComponentWidth(i) * header.ComponentHeight(i)];

    try {
      Parallel.For(0, slices.Length, () => new State(layout), (slice, _, state) => {
        _DecodeSlice(data.Span[slices[slice]..], header, layout, planes, slice, state);
        return state;
      }, _ => { });
    } catch (AggregateException failure) {
      ExceptionDispatchInfo.Throw(failure.InnerExceptions[0]);
    }

    for (var i = 0; i < planes.Length - header.UntransformedComponents; ++i) {
      var levelsY = header.LevelsY - (header.Components[i].SubsamplingY == 2 ? 1 : 0);
      JpegXsWavelet.Inverse(planes[i], header.ComponentWidth(i), header.ComponentHeight(i), header.LevelsX, levelsY);
    }

    JpegXsColor.Inverse(planes, header);
    var samples = new ushort[planes.Length][];
    for (var i = 0; i < planes.Length; ++i) {
      samples[i] = JpegXsScaling.ToSamples(planes[i], header.Components[i].BitDepth, header);
      planes[i] = [];
    }

    return samples;
  }

  /// <summary>Refuses a picture the data cannot hold, before anything is allocated for it.</summary>
  private static void _Guard(int available, JpegXsHeader header, JpegXsLayout layout) {
    var coefficients = 0L;
    for (var i = 0; i < header.Components.Length; ++i)
      coefficients += (long)header.ComponentWidth(i) * header.ComponentHeight(i);

    var precincts = (long)layout.PrecinctsAcross * layout.PrecinctsDown;
    if (coefficients / _CoefficientsPerBit / 8 > available || precincts * layout.PrecinctHeaderBytes > available)
      throw new InvalidDataException($"{available} bytes of JPEG XS slices cannot hold a {header.Width}x{header.Height} picture.");
    if (coefficients * 2 > Array.MaxLength)
      throw new InvalidDataException($"A JPEG XS picture of {header.Width}x{header.Height} is larger than an array holds.");
  }

  /// <summary>Walks the precinct lengths and returns where the precincts of every slice start.</summary>
  private static int[] _FindSlices(ReadOnlySpan<byte> data, JpegXsHeader header, JpegXsLayout layout) {
    var slices = new int[(layout.PrecinctsDown + header.SliceRows - 1) / header.SliceRows];
    var at = header.SlicesAt;
    for (var slice = 0; slice < slices.Length; ++slice) {
      if (data.Length - at < SliceHeaderBytes)
        throw new InvalidDataException($"A JPEG XS codestream ends before slice {slice} of {slices.Length}.");

      var marker = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      if (marker == JpegXsHeader.Sli)
        throw new NotSupportedException("JPEG XS slices with temporal prediction (TDC profiles) need the previous picture of a video.");
      if (marker != JpegXsHeader.Slh || BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]) != 4)
        throw new InvalidDataException($"JPEG XS slice {slice} has no slice header.");
      if (BinaryPrimitives.ReadUInt16BigEndian(data[(at + 4)..]) != (ushort)slice)
        throw new InvalidDataException($"JPEG XS slice {slice} is numbered {BinaryPrimitives.ReadUInt16BigEndian(data[(at + 4)..])}.");

      at += SliceHeaderBytes;
      slices[slice] = at;
      var rows = Math.Min(header.SliceRows, layout.PrecinctsDown - slice * header.SliceRows);
      for (var i = (long)rows * layout.PrecinctsAcross; i > 0; --i) {
        if (data.Length - at < layout.PrecinctHeaderBytes)
          throw new InvalidDataException("A JPEG XS precinct header is cut off.");

        var length = data[at] << 16 | data[at + 1] << 8 | data[at + 2];
        at += layout.PrecinctHeaderBytes;
        if (length > data.Length - at)
          throw new InvalidDataException("A JPEG XS precinct runs past the end of the codestream.");
        at += length;
      }
    }

    if (data.Length - at < 2 || BinaryPrimitives.ReadUInt16BigEndian(data[at..]) != JpegXsHeader.Eoc)
      throw new InvalidDataException("A JPEG XS codestream does not end with an EOC marker behind its last slice.");
    return slices;
  }

  /// <summary>What a slice carries from one precinct to the next.</summary>
  private sealed class State(JpegXsLayout layout) {
    /// <summary>For every band the bit-plane counts of the line above.</summary>
    public readonly byte[][] Above = [.. layout.Bands.Select(band => new byte[(band.Width + 3) / 4])];
    /// <summary>For every band and precinct column the truncation position of the precinct above.</summary>
    public readonly int[][] AboveTruncation = [.. layout.Bands.Select(_ => new int[layout.PrecinctsAcross])];
    public readonly int[] Truncation = new int[layout.Bands.Length];
    public readonly int[] Mode = new int[layout.Bands.Length];
    public readonly bool[] Runs = new bool[(layout.Bands.Max(band => band.PrecinctWidth) + 31) / 32];
  }

  private static void _DecodeSlice(ReadOnlySpan<byte> data, JpegXsHeader header, JpegXsLayout layout, int[][] planes, int slice, State state) {
    var firstRow = slice * header.SliceRows;
    var lastRow = Math.Min(firstRow + header.SliceRows, layout.PrecinctsDown);
    for (var row = firstRow; row < lastRow; ++row)
      for (var column = 0; column < layout.PrecinctsAcross; ++column) {
        var length = data[0] << 16 | data[1] << 8 | data[2];
        var body = data.Slice(layout.PrecinctHeaderBytes, length);
        _ReadTruncations(data[3..layout.PrecinctHeaderBytes], layout, state);
        foreach (var packet in layout.Packets)
          body = _DecodePacket(body, packet, header, layout, planes, row, column, row > firstRow, state);

        for (var b = 0; b < layout.Bands.Length; ++b)
          state.AboveTruncation[b][column] = state.Truncation[b];
        data = data[(layout.PrecinctHeaderBytes + length)..];
      }
  }

  /// <summary>How many low bit planes of a band a precinct leaves out.</summary>
  internal static int Truncation(in JpegXsBand band, int quantization, int refinement)
    => Math.Clamp(quantization - band.Gain - (band.Priority < refinement ? 1 : 0), 0, 15);

  private static void _ReadTruncations(ReadOnlySpan<byte> data, JpegXsLayout layout, State state) {
    for (var b = 0; b < layout.Bands.Length; ++b) {
      state.Truncation[b] = Truncation(layout.Bands[b], data[0], data[1]);
      state.Mode[b] = data[2 + b / 4] >> (6 - b % 4 * 2) & 3;
    }
  }

  private static ReadOnlySpan<byte> _DecodePacket(
    ReadOnlySpan<byte> data, JpegXsPacket packet, JpegXsHeader header, JpegXsLayout layout, int[][] planes,
    int row, int column, bool hasAbove, State state) {
    var present = false;
    var runBits = 0;
    for (var i = 0; i < packet.Bands.Length; ++i) {
      var b = packet.Bands[i];
      ref readonly var band = ref layout.Bands[b];
      if (packet.Lines[i] >= band.LinesIn(row))
        continue;
      present = true;
      if ((state.Mode[b] & 2) != 0)
        runBits += (band.ColumnsIn(column) + 31) / 32;
    }

    if (!present)
      return data;

    var longHeader = header.UsesLongPacketHeaders;
    var headerBytes = longHeader ? 7 : 5;
    if (data.Length < headerBytes)
      throw new InvalidDataException("A JPEG XS packet header is cut off.");

    var word = 0UL;
    for (var i = 0; i < headerBytes; ++i)
      word = word << 8 | data[i];
    var raw = word >> (headerBytes * 8 - 1) != 0;
    var (dataBytes, countBytes, signBytes) = longHeader
      ? ((int)(word >> 35 & 0xFFFFF), (int)(word >> 15 & 0xFFFFF), (int)(word & 0x7FFF))
      : ((int)(word >> 24 & 0x7FFF), (int)(word >> 11 & 0x1FFF), (int)(word & 0x7FF));
    var runBytes = raw ? 0 : (runBits + 7) / 8;
    if ((long)runBytes + countBytes + dataBytes + signBytes > data.Length - headerBytes)
      throw new InvalidDataException("A JPEG XS packet runs past the end of its precinct.");

    data = data[headerBytes..];
    var runReader = new JpegXsBitReader(data[..runBytes]);
    var countReader = new JpegXsBitReader(data.Slice(runBytes, countBytes));
    var dataReader = new JpegXsBitReader(data.Slice(runBytes + countBytes, dataBytes));
    var signReader = new JpegXsBitReader(data.Slice(runBytes + countBytes + dataBytes, signBytes));

    for (var i = 0; i < packet.Bands.Length; ++i) {
      var b = packet.Bands[i];
      ref readonly var band = ref layout.Bands[b];
      var line = packet.Lines[i];
      if (line >= band.LinesIn(row))
        continue;

      var columns = band.ColumnsIn(column);
      var truncation = state.Truncation[b];
      var counts = state.Above[b].AsSpan(column * band.PrecinctWidth / 4, (columns + 3) / 4);
      if (raw)
        foreach (ref var count in counts)
          count = (byte)countReader.Read(header.RawCountBits);
      else {
        var mode = state.Mode[b];
        var runs = default(Span<bool>);
        if ((mode & 2) != 0) {
          runs = state.Runs.AsSpan(0, (counts.Length + 7) / 8);
          foreach (ref var run in runs)
            run = runReader.Read(1) != 0;
        }

        if ((mode & 1) != 0 && (line > 0 || hasAbove))
          _PredictedCounts(ref countReader, counts, runs, truncation, line > 0 ? truncation : state.AboveTruncation[b][column], header.RunsAreZero);
        else
          _PlainCounts(ref countReader, counts, runs, truncation);
      }

      var highest = (1 << header.RawCountBits) - 1;
      foreach (var count in counts)
        if (count > highest)
          throw new InvalidDataException($"A JPEG XS coefficient has {count} bit planes, more than the {highest} the picture allows.");

      var plane = planes[band.Component];
      var start = ((row * band.PrecinctHeight + line) * band.StepY + band.OffsetY) * header.ComponentWidth(band.Component)
        + column * band.PrecinctWidth * band.StepX + band.OffsetX;
      if (header.SeparateSigns)
        _Coefficients(ref dataReader, ref signReader, true, counts, truncation, header, plane, start, band.StepX, columns);
      else
        _Coefficients(ref dataReader, ref dataReader, false, counts, truncation, header, plane, start, band.StepX, columns);
    }

    return data[(runBytes + countBytes + dataBytes + signBytes)..];
  }

  private static void _PlainCounts(ref JpegXsBitReader reader, Span<byte> counts, ReadOnlySpan<bool> runs, int truncation) {
    for (var i = 0; i < counts.Length; ++i)
      counts[i] = (byte)(runs.Length > 0 && runs[i >> 3] ? truncation : truncation + reader.ReadUnary());
  }

  /// <summary>Counts told as a difference to the line above, bounded below by what either line leaves out.</summary>
  private static void _PredictedCounts(
    ref JpegXsBitReader reader, Span<byte> counts, ReadOnlySpan<bool> runs, int truncation, int truncationAbove, bool runsAreZero) {
    var floor = Math.Max(truncation, truncationAbove);
    for (var i = 0; i < counts.Length; ++i) {
      var predicted = Math.Max(counts[i], floor);
      if (runs.Length > 0 && runs[i >> 3]) {
        counts[i] = (byte)(runsAreZero ? truncation : predicted);
        continue;
      }

      var room = predicted - truncation;
      var code = reader.ReadUnary();
      counts[i] = (byte)(predicted + (code > 2 * room ? code - room : (code & 1) != 0 ? -(code + 1 >> 1) : code >> 1));
    }
  }

  /// <summary>Gathers every fourth bit of eight nibbles into a byte.</summary>
  private static uint _Gather(uint nibbles) {
    nibbles &= 0x11111111;
    nibbles = (nibbles | nibbles >> 3) & 0x03030303;
    nibbles = (nibbles | nibbles >> 6) & 0x000F000F;
    return (nibbles | nibbles >> 12) & 0xFF;
  }

  private static void _Coefficients(
    ref JpegXsBitReader reader, ref JpegXsBitReader signs, bool separateSigns, ReadOnlySpan<byte> counts, int truncation,
    JpegXsHeader header, int[] plane, int start, int step, int columns) {
    Span<uint> values = stackalloc uint[4];
    var middle = truncation > 0 ? 1u << (truncation - 1) : 0;
    var fraction = header.FractionBits;
    var uniform = header.UniformQuantizer;
    for (var group = 0; group < counts.Length; ++group) {
      var bits = counts[group] - truncation;
      if (bits <= 0)
        continue;

      var sign = separateSigns ? 0 : reader.Read(4);
      values.Clear();
      for (var left = bits; left > 0;) {
        var take = Math.Min(left, 8);
        var nibbles = reader.Read(4 * take);
        for (var k = 0; k < 4; ++k)
          values[k] = values[k] << take | _Gather(nibbles >> (3 - k));
        left -= take;
      }

      if (separateSigns)
        for (var k = 0; k < 4; ++k)
          sign = sign << 1 | (values[k] != 0 ? signs.Read(1) : 0);

      for (var k = 0; k < 4 && 4 * group + k < columns; ++k) {
        var value = values[k];
        if (value == 0)
          continue;

        value <<= truncation;
        if (uniform) {
          // Shifts of 32 and more wrap around, and nothing is left to add there.
          var width = Math.Min(bits + 1, 31);
          for (var rest = value >> width; rest != 0; rest >>= width)
            value += rest;
        } else
          value |= middle;

        var coefficient = (int)value << fraction;
        plane[start + (4 * group + k) * step] = (sign & 8u >> k) != 0 ? -coefficient : coefficient;
      }
    }
  }
}
