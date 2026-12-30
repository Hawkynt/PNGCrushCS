using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>Turns component samples into a codestream, without loss or within a given size.</summary>
internal static class JpegXsEncoder {

  /// <summary>Lines of a slice; every profile but the smallest ones uses sixteen.</summary>
  private const int _SliceLines = 16;

  private const int _MaxLevelsX = 5, _MaxLevelsY = 2;

  /// <summary>The coefficient precision of the lossy mode.</summary>
  private const int _LossyBits = 20, _LossyFraction = 8;

  /// <summary>The largest quantisation that still changes a band: all fifteen planes and the highest gain.</summary>
  private const int _MaxQuantization = 15 + 15;

  /// <param name="planes">The samples of every component.</param>
  /// <param name="components">Depth and sub-sampling of every component.</param>
  /// <param name="width">Width of the sampling grid.</param>
  /// <param name="height">Height of the sampling grid.</param>
  /// <param name="transform">The colour transform to code with.</param>
  /// <param name="pattern">The arrangement of a Bayer mosaic whose planes these are.</param>
  /// <param name="bitsPerPixel">The size to keep to, or 0 to code without loss.</param>
  /// <param name="comments">Comment segments to carry.</param>
  public static byte[] Encode(
    ushort[][] planes, JpegXsComponent[] components, int width, int height, JpegXsColorTransform transform, RawCfaPattern? pattern,
    double bitsPerPixel, IReadOnlyList<(int Kind, byte[] Data)> comments) {
    var lossless = bitsPerPixel <= 0;
    var depth = components.Max(component => component.BitDepth);
    var across = components.Max(component => component.SubsamplingX);
    var down = components.Max(component => component.SubsamplingY);
    var levelsX = Math.Clamp(_Levels(width / across), 1, _MaxLevelsX);
    var levelsY = Math.Clamp(_Levels(height / down), down - 1, Math.Min(levelsX, _MaxLevelsY));

    var header = new JpegXsHeader {
      Width = width, Height = height, SliceRows = _SliceLines >> levelsY,
      WaveletBits = lossless ? depth : _LossyBits, FractionBits = lossless ? 0 : _LossyFraction,
      ColorTransform = transform, LevelsX = levelsX, LevelsY = levelsY, RawPerPacket = true, UniformQuantizer = true, SeparateSigns = true, RunsAreZero = true,
      Components = components, Weights = [], Registration = pattern is { } cells ? JpegXsColor.Registration(cells) : null, Comments = comments,
    };
    header = header with {
      Weights = lossless ? JpegXsWeights.Neutral(JpegXsLayout.CountBands(components, 0, levelsX, levelsY)) : JpegXsWeights.Lossy(components, levelsX, levelsY),
    };

    var layout = new JpegXsLayout(header);
    var coefficients = new int[planes.Length][];
    for (var i = 0; i < planes.Length; ++i)
      coefficients[i] = JpegXsScaling.ToCoefficients(planes[i], components[i].BitDepth, header.WaveletBits);

    JpegXsColor.Forward(coefficients, header);
    for (var i = 0; i < planes.Length; ++i)
      JpegXsWavelet.Forward(coefficients[i], header.ComponentWidth(i), header.ComponentHeight(i), levelsX, levelsY - components[i].SubsamplingY + 1);

    // Four bits hold a count of fifteen planes. Deep pictures without loss can need more, which only
    // the profile with five bits allows.
    if (lossless && _MostPlanes(coefficients) > 15)
      header = header with { RawCountBits = 5 };
    header = header with { Profile = _Profile(header, lossless, depth) };

    var budget = 0L;
    if (!lossless)
      budget = (long)(bitsPerPixel * width * height / 8) - header.ToBytes(0).Length - 2;

    var slices = _Slices(coefficients, header, layout, budget);
    if (slices == null) {
      header = header with { LongHeaders = true };
      slices = _Slices(coefficients, header, layout, budget) ?? throw new InvalidOperationException("A JPEG XS packet is longer than its header can state.");
    }

    var length = header.ToBytes(0).Length + slices.Sum(slice => (long)slice.Length) + 2;
    if (length > Array.MaxLength)
      throw new NotSupportedException($"A JPEG XS codestream of {length} bytes is larger than an array holds.");

    var result = new byte[length];
    var at = 0;
    foreach (var part in slices.Prepend(header.ToBytes((uint)length))) {
      part.CopyTo(result, at);
      at += part.Length;
    }

    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(at), JpegXsHeader.Eoc);
    return result;
  }

  /// <summary>How many levels a length allows: the coarsest band has to have a whole sample.</summary>
  private static int _Levels(int length) => BitOperations.Log2((uint)length);

  private static int _MostPlanes(int[][] coefficients) {
    var most = 0u;
    foreach (var plane in coefficients)
      foreach (var value in plane)
        most |= (uint)Math.Abs(value);
    return 32 - BitOperations.LeadingZeroCount(most);
  }

  /// <summary>The narrowest profile of ISO/IEC 21122-2 the picture stays within, 0 when there is none.</summary>
  private static int _Profile(JpegXsHeader header, bool lossless, int depth) {
    if (header.ColorTransform == JpegXsColorTransform.StarTetrix)
      return 0;
    if (lossless)
      return depth <= 12 && header.RawCountBits == 4 ? 0x6EC0 : 0x6ED0;
    if (depth > 12)
      return 0;
    return header.Components switch {
      { Length: 4 } => 0x4E40,
      { Length: 3 } components when components[1].SubsamplingY == 2 => 0x4240,
      _ => 0x4A40,
    };
  }

  /// <summary>Codes all slices, or returns null when a packet needs the long header.</summary>
  private static byte[][]? _Slices(int[][] coefficients, JpegXsHeader header, JpegXsLayout layout, long budget) {
    var slices = new byte[(layout.PrecinctsDown + header.SliceRows - 1) / header.SliceRows][];
    try {
      Parallel.For(0, slices.Length, () => new Coder(coefficients, header, layout), (slice, loop, coder) => {
        // Every slice starts where its share of the budget starts, so that none depends on another.
        var from = budget * Math.Min(layout.PrecinctsDown, slice * header.SliceRows) / layout.PrecinctsDown;
        var to = budget * Math.Min(layout.PrecinctsDown, (slice + 1) * header.SliceRows) / layout.PrecinctsDown;
        if (coder.Slice(slice, budget == 0 ? null : to - from) is { } bytes)
          slices[slice] = bytes;
        else
          loop.Stop();
        return coder;
      }, _ => { });
    } catch (AggregateException failure) {
      ExceptionDispatchInfo.Throw(failure.InnerExceptions[0]);
    }

    return Array.IndexOf(slices, null) < 0 ? slices : null;
  }

  /// <summary>Codes the precincts of a slice.</summary>
  private sealed class Coder {

    private readonly int[][] _planes;
    private readonly JpegXsHeader _header;
    private readonly JpegXsLayout _layout;
    private readonly JpegXsBitWriter _output = new(), _runs = new(), _counts = new(), _data = new(), _signs = new();

    /// <summary>For every band the magnitudes of the current precinct, line by line, padded to whole groups.</summary>
    private readonly uint[][] _magnitudes;

    /// <summary>For every band the bits its groups need, line by line.</summary>
    private readonly byte[][] _planesNeeded;

    /// <summary>For every band the counts of the last line above the precinct, and what that line left out.</summary>
    private readonly byte[][] _above;
    private readonly int[] _aboveTruncation, _truncation, _mode;
    private readonly bool _short;

    public Coder(int[][] planes, JpegXsHeader header, JpegXsLayout layout) {
      this._planes = planes;
      this._header = header;
      this._layout = layout;
      this._short = !header.UsesLongPacketHeaders;
      this._magnitudes = [.. layout.Bands.Select(band => new uint[_Groups(band) * 4 * band.PrecinctHeight])];
      this._planesNeeded = [.. layout.Bands.Select(band => new byte[_Groups(band) * band.PrecinctHeight])];
      this._above = [.. layout.Bands.Select(band => new byte[_Groups(band)])];
      this._aboveTruncation = new int[layout.Bands.Length];
      this._truncation = new int[layout.Bands.Length];
      this._mode = new int[layout.Bands.Length];
    }

    private static int _Groups(in JpegXsBand band) => (band.Width + 3) / 4;

    public byte[]? Slice(int slice, long? budget) {
      var output = this._output;
      output.Clear();
      output.Write(JpegXsHeader.Slh, 16);
      output.Write(4, 16);
      output.Write((ushort)slice, 16);
      var first = slice * this._header.SliceRows;
      var last = Math.Min(first + this._header.SliceRows, this._layout.PrecinctsDown);
      for (var row = first; row < last; ++row) {
        this._Load(row);
        int quantization = 0, refinement = 0;
        if (budget is { } total) {
          var share = (int)Math.Clamp((total - output.Length) / (last - row), 0, int.MaxValue);
          (quantization, refinement) = this._Fit(row, row > first, share);
        }

        if (!this._Precinct(row, row > first, quantization, refinement))
          return null;

        for (var b = 0; b < this._layout.Bands.Length; ++b) {
          var lines = this._layout.Bands[b].LinesIn(row);
          var groups = this._above[b].Length;
          for (var i = 0; i < groups && lines > 0; ++i)
            this._above[b][i] = Math.Max(this._planesNeeded[b][(lines - 1) * groups + i], (byte)this._truncation[b]);
          this._aboveTruncation[b] = this._truncation[b];
        }
      }

      return output.Written.ToArray();
    }

    /// <summary>The finest quantisation, and the furthest refinement of it, that keep a precinct within a size.</summary>
    private (int Quantization, int Refinement) _Fit(int row, bool hasAbove, int bytes) {
      var start = this._output.Length;
      bool Fits(int quantization, int refinement) {
        var fits = this._Precinct(row, hasAbove, quantization, refinement) && this._output.Length - start <= bytes;
        this._output.Truncate(start);
        return fits;
      }

      int low = 0, high = _MaxQuantization;
      while (low < high) {
        var middle = low + high >> 1;
        if (Fits(middle, 0))
          high = middle;
        else
          low = middle + 1;
      }

      int refined = 0, bands = this._layout.Bands.Length;
      while (refined < bands) {
        var middle = refined + bands + 1 >> 1;
        if (Fits(low, middle))
          refined = middle;
        else
          bands = middle - 1;
      }

      return (low, refined);
    }

    /// <summary>Takes the magnitudes of a precinct out of the planes.</summary>
    private void _Load(int row) {
      var fraction = this._header.FractionBits;
      var round = 1 << fraction >> 1;
      for (var b = 0; b < this._layout.Bands.Length; ++b) {
        ref readonly var band = ref this._layout.Bands[b];
        var width = this._header.ComponentWidth(band.Component);
        var groups = _Groups(band);
        var plane = this._planes[band.Component];
        for (var line = 0; line < band.LinesIn(row); ++line) {
          var target = this._magnitudes[b].AsSpan(line * groups * 4, groups * 4);
          target.Clear();
          var at = this._Start(band, row, line, width);
          for (var x = 0; x < band.Width; ++x, at += band.StepX)
            target[x] = (uint)(Math.Abs(plane[at]) + round >> fraction);

          var needed = this._planesNeeded[b].AsSpan(line * groups, groups);
          for (var g = 0; g < groups; ++g)
            needed[g] = (byte)(32 - BitOperations.LeadingZeroCount(target[4 * g] | target[4 * g + 1] | target[4 * g + 2] | target[4 * g + 3]));
        }
      }
    }

    private int _Start(in JpegXsBand band, int row, int line, int width)
      => ((row * band.PrecinctHeight + line) * band.StepY + band.OffsetY) * width + band.OffsetX;

    /// <summary>Writes a precinct; false when a packet is too long for its header.</summary>
    private bool _Precinct(int row, bool hasAbove, int quantization, int refinement) {
      var output = this._output;
      var start = output.Length;
      output.Write(0, 24);
      output.Write((uint)quantization, 8);
      output.Write((uint)refinement, 8);
      for (var b = 0; b < this._layout.Bands.Length; ++b) {
        this._truncation[b] = JpegXsDecoder.Truncation(this._layout.Bands[b], quantization, refinement);
        this._mode[b] = this._CheapestMode(b, this._layout.Bands[b].LinesIn(row), hasAbove);
        output.Write((uint)this._mode[b], 2);
      }

      output.Align();
      foreach (var packet in this._layout.Packets)
        if (!this._Packet(packet, row, hasAbove))
          return false;

      output.Patch24(start, output.Length - start - this._layout.PrecinctHeaderBytes);
      return true;
    }

    /// <summary>The line above, or an empty span when there is nothing to predict from.</summary>
    private ReadOnlySpan<byte> _Above(int b, int line, bool hasAbove, out int truncation) {
      var groups = this._above[b].Length;
      truncation = line > 0 ? this._truncation[b] : this._aboveTruncation[b];
      return line > 0 ? this._planesNeeded[b].AsSpan((line - 1) * groups, groups) : hasAbove ? this._above[b] : default;
    }

    /// <summary>The code for a count that is told as a difference to the line above.</summary>
    private static int _Difference(int count, int above, int truncation, int truncationAbove) {
      var predicted = Math.Max(above, Math.Max(truncation, truncationAbove));
      var room = predicted - truncation;
      var difference = count - predicted;
      return difference < 0 ? -2 * difference - 1 : difference > room ? difference + room : 2 * difference;
    }

    /// <summary>Tries all four ways to tell a band's counts: with or without prediction, with or without run flags.</summary>
    private int _CheapestMode(int b, int lines, bool hasAbove) {
      int plain = 0, predicted = 0, plainSkipped = 0, predictedSkipped = 0, flags = 0;
      var groups = this._above[b].Length;
      var truncation = this._truncation[b];
      var predictable = lines > 0 && hasAbove;
      for (var line = 0; line < lines; ++line) {
        var needed = this._planesNeeded[b].AsSpan(line * groups, groups);
        var above = this._Above(b, line, hasAbove, out var truncationAbove);
        flags += (groups + 7) / 8;
        for (var from = 0; from < groups; from += 8) {
          int runPlain = 0, runPredicted = 0;
          var empty = true;
          for (var g = from; g < Math.Min(groups, from + 8); ++g) {
            var count = Math.Max(needed[g], truncation);
            empty &= count == truncation;
            runPlain += count - truncation + 1;
            if (!above.IsEmpty)
              runPredicted += _Difference(count, above[g], truncation, truncationAbove) + 1;
          }

          plain += runPlain;
          predicted += above.IsEmpty ? runPlain : runPredicted;
          if (empty)
            continue;
          plainSkipped += runPlain;
          predictedSkipped += above.IsEmpty ? runPlain : runPredicted;
        }
      }

      var mode = plainSkipped + flags < plain ? 2 : 0;
      var best = Math.Min(plain, plainSkipped + flags);
      if (!predictable)
        return mode;
      if (predicted < best)
        (mode, best) = (1, predicted);
      return predictedSkipped + flags < best ? 3 : mode;
    }

    private bool _Packet(in JpegXsPacket packet, int row, bool hasAbove) {
      this._runs.Clear();
      this._counts.Clear();
      this._data.Clear();
      this._signs.Clear();
      var present = false;
      for (var i = 0; i < packet.Bands.Length; ++i)
        if (packet.Lines[i] < this._layout.Bands[packet.Bands[i]].LinesIn(row)) {
          present = true;
          this._Line(packet.Bands[i], row, packet.Lines[i], hasAbove);
        }

      if (!present)
        return true;

      this._runs.Align();
      this._counts.Align();
      this._data.Align();
      this._signs.Align();
      var raw = this._PreferRaw(packet, row);
      int data = this._data.Length, counts = this._counts.Length, signs = this._signs.Length;
      if (this._short) {
        if (data > 0x7FFF || counts > 0x1FFF || signs > 0x7FF)
          return false;
        this._output.Write((raw ? 0x8000u : 0) | (uint)data, 16);
        this._output.Write((uint)(counts << 11 | signs), 24);
      } else {
        if (data > 0xFFFFF || counts > 0xFFFFF || signs > 0x7FFF)
          return false;
        this._output.Write((raw ? 0x100000u : 0) | (uint)data, 21);
        this._output.Write((uint)counts, 20);
        this._output.Write((uint)signs, 15);
      }

      this._output.Append(this._runs.Written);
      this._output.Append(this._counts.Written);
      this._output.Append(this._data.Written);
      this._output.Append(this._signs.Written);
      return true;
    }

    /// <summary>Replaces run flags and codes by plain counts where that is shorter.</summary>
    private bool _PreferRaw(in JpegXsPacket packet, int row) {
      var bits = this._header.RawCountBits;
      var groups = 0;
      for (var i = 0; i < packet.Bands.Length; ++i)
        if (packet.Lines[i] < this._layout.Bands[packet.Bands[i]].LinesIn(row))
          groups += this._above[packet.Bands[i]].Length;
      if ((groups * bits + 7) / 8 >= this._runs.Length + this._counts.Length)
        return false;

      this._runs.Clear();
      this._counts.Clear();
      for (var i = 0; i < packet.Bands.Length; ++i) {
        var b = packet.Bands[i];
        if (packet.Lines[i] >= this._layout.Bands[b].LinesIn(row))
          continue;
        var width = this._above[b].Length;
        foreach (var needed in this._planesNeeded[b].AsSpan(packet.Lines[i] * width, width))
          this._counts.Write((uint)Math.Max(needed, this._truncation[b]), bits);
      }

      this._counts.Align();
      return true;
    }

    private void _Line(int b, int row, int line, bool hasAbove) {
      ref readonly var band = ref this._layout.Bands[b];
      var groups = this._above[b].Length;
      var truncation = this._truncation[b];
      var mode = this._mode[b];
      var needed = this._planesNeeded[b].AsSpan(line * groups, groups);
      var above = (mode & 1) != 0 ? this._Above(b, line, hasAbove, out var truncationAbove) : _Nothing(out truncationAbove);
      for (var from = 0; from < groups; from += 8) {
        var to = Math.Min(groups, from + 8);
        if ((mode & 2) != 0) {
          var empty = true;
          for (var g = from; g < to; ++g)
            empty &= needed[g] <= truncation;
          this._runs.Write(empty ? 1u : 0, 1);
          if (empty)
            continue;
        }

        for (var g = from; g < to; ++g) {
          var count = Math.Max(needed[g], truncation);
          this._counts.WriteUnary(above.IsEmpty ? count - truncation : _Difference(count, above[g], truncation, truncationAbove));
        }
      }

      var magnitudes = this._magnitudes[b].AsSpan(line * groups * 4, groups * 4);
      var plane = this._planes[band.Component];
      var start = this._Start(band, row, line, this._header.ComponentWidth(band.Component));
      Span<uint> values = stackalloc uint[4];
      for (var g = 0; g < groups; ++g) {
        var bits = needed[g] - truncation;
        if (bits <= 0)
          continue;

        for (var k = 0; k < 4; ++k) {
          var value = magnitudes[4 * g + k];
          values[k] = truncation == 0 ? value : (uint)(((ulong)value << bits + 1) - value + (1UL << needed[g]) >> needed[g] + 1);
          if (values[k] != 0)
            this._signs.Write(plane[start + (4 * g + k) * band.StepX] < 0 ? 1u : 0, 1);
        }

        for (var bit = bits - 1; bit >= 0; --bit)
          this._data.Write((values[0] >> bit & 1) << 3 | (values[1] >> bit & 1) << 2 | (values[2] >> bit & 1) << 1 | values[3] >> bit & 1, 4);
      }
    }

    private static ReadOnlySpan<byte> _Nothing(out int truncation) {
      truncation = 0;
      return default;
    }
  }
}
