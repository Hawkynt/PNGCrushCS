using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>
/// Decodes the sensor mosaic of a Nikon High Efficiency (HE / HE★) NEF strip: a TicoRAW codestream,
/// which is JPEG XS with intoPIX's Bayer extensions.
/// </summary>
/// <remarks>
/// Three passes, as in LibRaw. The first parses each slice's precinct and packet headers, decodes the
/// bitplane counts (raw, zero-predicted or vertically predicted, with or without significance flags)
/// and the coefficients (deadzone or uniform dequantisation), and runs the inverse 5/3 wavelet:
/// horizontally per line, then vertically through a small lifting state machine, into four component
/// planes. The second and third undo the Bayer colour transform (Y low, Cr, Y high, Cb to the two
/// greens, red and blue) and write the 2×2 cells out through the camera's raw gamma curve.
/// <para/>
/// The intermediate planes take eight bytes per sensor pixel, as LibRaw's do; the decoder works out
/// every slice's extent from the precinct lengths before allocating them, so a codestream that does
/// not hold the rows it claims is refused before any of that memory is asked for.
/// <para/>
/// Sourcing: rung 1. Converted from LibRaw's <c>src/decoders/nikonhe.cpp</c> (LGPL-2.1 option of
/// LGPL-2.1/CDDL-1.0; Copyright 2024 Alexey Danilchenko, 2024-2026 Alex Tutubalin, LibRaw LLC).
/// The results are compared sample for sample with LibRaw's <c>unprocessed_raw</c>.
/// </remarks>
internal static class NikonHeDecoder {

  /// <summary>The largest intermediate plane the decoder will allocate, in 32-bit values.</summary>
  private const long _MaxPlaneValues = 96L * 1024 * 1024;

  private enum LiftState { HfM1First, Lf0First, Lf0FirstImage, Lf0Up, Hf0, Hf0FirstImage, LfUp, Lf, Hf, Ghost, GhostUp, Final }

  /// <summary>The geometry and depth a codestream states, from its header alone.</summary>
  /// <exception cref="InvalidDataException">The header is truncated or outside the camera profile.</exception>
  internal static (int Width, int Height, int Depth) ReadGeometry(byte[] strip) {
    var image = NikonHeCodestream.Parse(strip);
    return (image.ImageWidth, image.ImageHeight, image.Depth);
  }

  /// <summary>Decodes a codestream that must describe a mosaic of exactly <paramref name="width"/> × <paramref name="height"/>.</summary>
  /// <exception cref="InvalidDataException">The codestream is corrupt, truncated, or disagrees with the stated geometry.</exception>
  internal static ushort[] Decode(byte[] strip, int width, int height) {
    ArgumentNullException.ThrowIfNull(strip);
    if (strip.Length < 100 || (long)strip.Length > (long)width * height * 4)
      throw new InvalidDataException("A Nikon High Efficiency strip is implausibly short or long for its sensor.");

    var image = NikonHeCodestream.Parse(strip);
    if (image.ImageWidth != width || image.ImageHeight != height)
      throw new InvalidDataException($"The Nikon High Efficiency codestream is {image.ImageWidth}×{image.ImageHeight}, the NEF says {width}×{height}.");
    if (width % 2 != 0 || (image.Is422 && width % 16 != 0))
      throw new InvalidDataException("A Nikon High Efficiency mosaic must have an even width (a multiple of 16 for 4:2:2).");

    try {
      return new Pipeline(image, strip).Run();
    } catch (IndexOutOfRangeException) {
      throw new InvalidDataException("The Nikon High Efficiency codestream addresses data outside its own layout.");
    }
  }

  /// <summary>The state of one decode: the planes, the gamma table and the output mosaic.</summary>
  private sealed class Pipeline(NikonHeCodestream image, byte[] data) {

    private readonly NikonHeCodestream _image = image;
    private readonly byte[] _data = data;
    private int[] _stage1 = [];
    private int[] _stage2 = [];
    private int _greenStride;
    private int[] _gamma = [];
    private ushort[] _output = [];

    public ushort[] Run() {
      var image = this._image;
      var tileHeight = Math.Max(image.SliceHeight, 1);
      var tileCount = (tileHeight + image.HeightPairs - 1) / tileHeight;
      if (image.HeightPairs % tileHeight > 0 && image.HeightPairs % tileHeight <= image.LinesPerPrecinct)
        --tileCount;

      // Every slice's extent is walked first, so an impossible codestream fails before the planes exist.
      var tiles = this._TileOffsets(tileCount, tileHeight);

      var rows = (long)((image.HeightPairs + 3) & ~3);
      var planeValues = rows * image.LineStride;
      if (planeValues > _MaxPlaneValues)
        throw new InvalidDataException("The Nikon High Efficiency picture is larger than any camera's.");
      this._stage1 = new int[planeValues];
      // The second stage holds only the two green planes, so it needs only their width per row.
      this._greenStride = 2 * image.ComponentChunk[0] >= image.WidthPairs ? 4 * image.ComponentChunk[0] : image.LineStride;
      this._stage2 = new int[rows * this._greenStride];
      this._output = new ushort[image.ImageWidth * image.ImageHeight];
      if (image.GammaEnabled)
        this._gamma = _GammaTable(image);

      for (var i = 0; i < tileCount; ++i) {
        var lines = i == tileCount - 1 ? image.HeightPairs % tileHeight : tileHeight;
        new TileDecoder(this, image).Decode(i * tileHeight, lines, tiles[i].Start, tiles[i].Length);
      }

      var chunk = image.ComponentChunk;
      var stride = image.LineStride;
      tileCount = (tileHeight + image.HeightPairs - 1) / tileHeight;
      if (image.HeightPairs % tileHeight == 1)
        --tileCount;
      for (var i = 0; i < tileCount; ++i) {
        var start = i * tileHeight;
        var lines = i == tileCount - 1 ? image.HeightPairs - tileHeight * i : tileHeight;
        var row = stride * start;
        this._InverseColourStep1(
          row + 2 * chunk[0], row, row + 2 * chunk[0] + 2 * chunk[1] + 2 * chunk[3], row + 2 * chunk[0] + 2 * chunk[1],
          this._greenStride * start, this._greenStride * start + 2 * chunk[0], image.WidthPairs, lines, start == 0, start + lines >= image.HeightPairs);
      }

      tileCount = (tileHeight + image.HeightPairs - image.HeightPadding / 2 - 1) / tileHeight;
      for (var i = 0; i < tileCount; ++i) {
        var start = i * tileHeight;
        var lines = i == tileCount - 1 ? image.HeightPairs - image.HeightPadding / 2 - tileHeight * i : tileHeight;
        var row = stride * start;
        this._InverseColourStep2(
          row + 2 * chunk[0], this._greenStride * start, this._greenStride * start + 2 * chunk[0], row + 2 * chunk[0] + 2 * chunk[1],
          start, image.WidthPairs, lines, start == 0, start + lines >= image.HeightPairs);
      }

      return this._output;
    }

    public int[] Stage1 => this._stage1;

    public byte[] Data => this._data;

    /// <summary>Where each slice-high tile's data starts after its slice header, and how long it runs (LibRaw's <c>calc_tile_data_offsets</c>).</summary>
    private (int Start, int Length)[] _TileOffsets(int tileCount, int tileHeight) {
      var image = this._image;
      var data = this._data;
      var tiles = new (int, int)[Math.Max(tileCount, 0)];
      long offset = image.DataOffset;
      for (var i = 0; i < tileCount; ++i) {
        long slice = 0, extent = 0;
        var lines = i == tileCount - 1 ? image.HeightPairs % tileHeight : tileHeight;
        var yMax = Math.Min(image.HeightPairs, i * tileHeight + lines + 2 * image.LinesPerPrecinct);
        for (var y = i * tileHeight; y < yMax; y += image.LinesPerPrecinct) {
          if (y % image.SliceHeight == 0) {
            slice = extent;
            var at = extent + offset;
            if (at + 6 > data.Length)
              throw new InvalidDataException("A Nikon High Efficiency slice header lies past the end of the strip.");
            if (_U16(data, (int)at) != NikonHeCodestream.MarkerSlh || _U16(data, (int)at + 2) != 4 || _U16(data, (int)at + 4) != y / image.SliceHeight)
              throw new InvalidDataException($"Nikon High Efficiency slice {y / image.SliceHeight} has no valid slice header.");
            extent += 6;
          }

          var precinct = extent + offset;
          if (precinct > data.Length - 3)
            throw new InvalidDataException("A Nikon High Efficiency precinct lies past the end of the strip.");
          extent += image.PrecinctHeaderSize + (data[precinct] << 16 | data[precinct + 1] << 8 | data[precinct + 2]);
        }

        if (offset + 6 > data.Length || extent < 6)
          throw new InvalidDataException("A Nikon High Efficiency tile lies past the end of the strip.");
        tiles[i] = ((int)(offset + 6), (int)Math.Min(int.MaxValue, extent - 6));
        offset += slice;
      }

      if (offset > data.Length)
        throw new InvalidDataException("The Nikon High Efficiency slices run past the end of the strip.");
      return tiles;
    }

    private static int _U16(byte[] data, int at) => data[at] << 8 | data[at + 1];

    /// <summary>Undoes the low-pass luma prediction and rebuilds both greens of each cell (LibRaw's <c>iqx_iqp_tile_step1</c>).</summary>
    private void _InverseColourStep1(int cr, int yLow, int yHigh, int cb, int g0Out, int g1Out, int w, int h, bool first, bool last) {
      var s1 = this._stage1;
      var s2 = this._stage2;
      var stride = this._image.LineStride;
      for (var row = 0; row < h; ++row) {
        var lastRow = last && row == h - 1;
        var crRow = cr + stride * row;
        var crDown = lastRow ? crRow : cr + stride * (row + 1);
        var ylRow = yLow + stride * row;
        var ylDown = lastRow ? ylRow : yLow + stride * (row + 1);
        var yhRow = yHigh + stride * row;
        var yhDown = lastRow ? yhRow : yHigh + stride * (row + 1);
        var yhUp = !first || row != 0 ? yHigh + stride * (row - 1) : yhRow;
        var cbRow = cb + stride * row;
        var cbUp = !first || row != 0 ? cb + stride * (row - 1) : cbRow;
        var g0Row = g0Out + this._greenStride * row;
        var g1Row = g1Out + this._greenStride * row;

        int y0Left = 0, y0LeftDown = 0;
        for (var col = 0; col < w; ++col) {
          var right = col == w - 1 ? col : col + 1;
          var cbLeft = col != 0 ? s1[cbRow + col - 1] : s1[cbRow];
          var cbHere = s1[cbRow + col];
          var crRight = s1[crRow + right];
          var crHere = s1[crRow + col];
          var crBelow = s1[crDown + col];
          var yh = s1[yhRow + col];
          var yhRight = s1[yhRow + right];
          var yhUpHere = s1[yhUp + col];
          var yhUpRight = s1[yhUp + right];
          var yhDownHere = s1[yhDown + col];
          var yhDownRight = s1[yhDown + right];

          var y0 = s1[ylRow + col] - ((yhUpHere + yhUpRight + yh + yhRight) >> 3);
          var y0Down = lastRow ? y0 : s1[ylDown + col] - ((yh + yhRight + yhDownHere + yhDownRight) >> 3);
          if (col == 0) {
            y0Left = y0;
            y0LeftDown = y0Down;
          }

          s2[g0Row + col] = y0 - ((cbHere + s1[cbUp + col] + crHere + crRight) >> 3);
          s2[g1Row + col] = ((y0Down + y0 + y0LeftDown + y0Left) >> 2) + yh - ((cbLeft + cbHere + crHere + crBelow) >> 3);
          y0Left = y0;
          y0LeftDown = y0Down;
        }
      }
    }

    /// <summary>Rebuilds red and blue and writes each 2×2 cell through the raw curve (LibRaw's <c>iqx_iqp_tile_step2</c>).</summary>
    private void _InverseColourStep2(int cr, int g0, int g1, int cb, int lineStart, int w, int h, bool first, bool last) {
      var image = this._image;
      var s1 = this._stage1;
      var s2 = this._stage2;
      var stride = image.LineStride;
      var depth = image.Depth;
      var scale = image.InputScale - depth;
      var maxValue = (1 << depth) - 1;
      var scaleOffset = scale > 0 ? 1 << (scale - 1) : 0;
      var postOffset = 1 << (scale + depth - 1);
      var fullHeight = image.ImageHeight;
      var outWidth = image.ImageWidth;
      var output = this._output;
      var gamma = this._gamma;

      int Map(int value) {
        if (gamma.Length != 0)
          value = gamma[Math.Clamp(value, 0, gamma.Length - 1)];
        return Math.Clamp((scaleOffset + value) >> scale, 0, maxValue);
      }

      for (var row = 0; row < h; ++row) {
        var cellRow = row + lineStart;
        var line0 = -1;
        var line1 = -1;
        if (2 * cellRow < fullHeight) {
          if (cellRow >= (fullHeight + 1) / 2)
            throw new InvalidDataException("The Nikon High Efficiency codestream writes past the bottom of its picture.");
          line0 = 2 * outWidth * cellRow;
          if (2 * cellRow + 1 < fullHeight)
            line1 = line0 + outWidth;
        }

        var greens = this._greenStride;
        var g0Row = g0 + greens * row;
        var g1Row = g1 + greens * row;
        var crRow = cr + stride * row;
        var cbRow = cb + stride * row;
        var g0Down = last && row == h - 1 ? g0Row : g0 + greens * (row + 1);
        var g1Up = !first || row != 0 ? g1 + greens * (row - 1) : g1Row;

        for (var col = 0; col < w; ++col) {
          var green0 = s2[g0Row + col];
          var green0Left = col != 0 ? s2[g0Row + col - 1] : green0;
          var green1Up = s2[g1Up + col];
          var green1 = s2[g1Row + col];
          var green1Right = col == w - 1 ? green1 : s2[g1Row + col + 1];
          var red = ((green1 + green0 + green0Left + green1Up) >> 2) + s1[crRow + col];
          var blue = ((green1 + green0 + green1Right + s2[g0Down + col]) >> 2) + s1[cbRow + col];
          if (line0 >= 0) {
            output[line0++] = (ushort)Map(red + postOffset);
            output[line0++] = (ushort)Map(green0 + postOffset);
          }

          if (line1 >= 0) {
            output[line1++] = (ushort)Map(green1 + postOffset);
            output[line1++] = (ushort)Map(blue + postOffset);
          }
        }
      }
    }

    /// <summary>The raw gamma curve the camera applied before coding, inverted, as a lookup table.</summary>
    private static int[] _GammaTable(NikonHeCodestream image) {
      var size = image.Gamma == NikonHeCodestream.GammaType.CurveInversion
        ? image.GammaOffsetSqrt + 0x10001
        : 4 * image.GammaOffset16 + 0x10001;
      if (size is < 1 or > 0x20001)
        throw new InvalidDataException("The Nikon High Efficiency raw gamma curve is larger than the format allows.");

      var table = new int[size];
      for (var i = 0; i < size; ++i)
        table[i] = image.Gamma == NikonHeCodestream.GammaType.CurveInversion ? _FlipRoot(image, i) : _LinearRoot(image, i);
      return table;
    }

    private static int _FlipRoot(NikonHeCodestream image, int value) {
      long offsetSqrt = image.GammaOffsetSqrt;
      long offset16 = image.GammaOffset16;
      if (value <= offsetSqrt) {
        var below = offsetSqrt - value;
        return unchecked((int)(offset16 - (long)((ulong)(below * below + 0x8000) >> 16)));
      }

      if (value >= 0x10000)
        value = 0xFFFF;
      var root = (ulong)(image.GammaRFlip * (value - offsetSqrt) + 0x8000) >> 16;
      var squared = ((root * root + 0x8000) >> 16) + (ulong)offset16;
      return squared < 0x10000 ? unchecked((int)squared) : 0xFFFF;
    }

    private static int _LinearRoot(NikonHeCodestream image, int value) {
      if (value <= 0)
        return image.GammaPregammaOffset;

      long offset16 = image.GammaOffset16;
      int result;
      if (value <= 4 * offset16)
        result = value >> 2;
      else {
        if (value >= 0x10000)
          value = 0xFFFF;
        var root = (ulong)(image.GammaR * (value - 4 * offset16) + 0x8000) >> 16;
        var squared = ((root * root) >> 16) + (ulong)offset16;
        result = squared < 0x10000 ? unchecked((int)squared) : 0xFFFF;
      }

      return image.GammaPregammaOffset + result;
    }
  }

  /// <summary>One precinct's parsed header: its quantisation and the location of each packet's sub-streams.</summary>
  private sealed class Precinct {
    public int Length;
    public int Quantisation;
    public int Refinement;
    public readonly byte[] Coding = new byte[NikonHeCodestream.MaxSubbands];
    public readonly byte[] Truncation = new byte[NikonHeCodestream.MaxSubbands];
    public readonly byte[] DataTruncation = new byte[NikonHeCodestream.MaxSubbands];
    public readonly Packet[] Packets = new Packet[NikonHeCodestream.MaxPackets];
  }

  private struct Packet {
    public bool Raw;
    public int SignificanceLength;
    public int CountLength;
    public int DataLength;
    public int SignLength;
    public int SignificanceStart;
    public int DataStart;
    public int SignStart;
  }

  /// <summary>Decodes one slice-high tile into the first-stage planes (LibRaw's <c>jpegxs_stage1_tile_decode</c>).</summary>
  private sealed class TileDecoder {

    private readonly Pipeline _pipeline;
    private readonly NikonHeCodestream _image;
    private readonly byte[] _counts;
    private readonly int[] _work;
    private readonly int _workBase;
    private readonly int _first;
    private readonly int _second;
    private readonly bool[] _segmentEmpty = new bool[NikonHeCodestream.MaxSegments];
    private readonly LiftState[] _state = new LiftState[4];
    private readonly byte[] _countPrediction = new byte[NikonHeCodestream.MaxSegments];
    private Precinct[] _precincts = [];

    public TileDecoder(Pipeline pipeline, NikonHeCodestream image) {
      this._pipeline = pipeline;
      this._image = image;
      var stride = image.LineStride;
      var stride4K = ((stride >> 7) + 31) >> 5 << 12;
      this._counts = new byte[stride4K];

      // LibRaw keeps coefficients, wavelet output and scratch in one block, the second line's
      // coefficients addressed one stride before the first's; the same layout keeps every in-place
      // step of the inverse wavelet reading what it read there.
      this._workBase = stride;
      this._work = new int[stride + 7 * stride4K];
      this._first = this._workBase + 5 * stride4K;
      this._second = this._workBase + 6 * stride4K;
    }

    private bool _Empty(int segment) => (uint)segment < (uint)this._segmentEmpty.Length && this._segmentEmpty[segment];

    public void Decode(int tileStart, int tileHeight, int start, int length) {
      var image = this._image;
      var data = this._pipeline.Data;
      var lastLine = Math.Min(tileStart + tileHeight + 2 * image.LinesPerPrecinct, image.HeightPairs);
      this._precincts = new Precinct[Math.Max(0, (lastLine - tileStart + image.LinesPerPrecinct - 1) / image.LinesPerPrecinct)];
      for (var i = 0; i < this._precincts.Length; ++i)
        this._precincts[i] = new();

      var levelSkip0 = Math.Min(image.HorizontalLevels, image.HorizontalLevels - image.VerticalLevels + 2);
      int[] levelDrop = [levelSkip0, levelSkip0 - (image.HorizontalLevels - image.VerticalLevels)];
      var widthFactorExp = image.HorizontalLevels - levelSkip0;
      var widthFactor = 1 << widthFactorExp;

      var reader = new NikonHeBitReader(data, start, start + length);
      for (var i = tileStart; i < lastLine; i += image.LinesPerPrecinct) {
        if (i > tileStart && i % image.SliceHeight == 0) {
          var marker = reader.Read(16);
          var size = reader.Read(16);
          var index = reader.Read(16);
          if (marker != NikonHeCodestream.MarkerSlh || size != 4 || index != i / image.SliceHeight)
            throw new InvalidDataException($"Nikon High Efficiency slice {i / image.SliceHeight} has no valid slice header.");
        }

        var precinct = this._precincts[(i - tileStart) / image.LinesPerPrecinct];
        var precinctStart = reader.Position;
        precinct.Length = image.PrecinctHeaderSize + (int)reader.Read(24);
        precinct.Quantisation = (int)reader.Read(8);
        precinct.Refinement = (int)reader.Read(8);
        this._Truncations(precinct);
        for (var j = 0; j < image.SubbandCount; ++j) {
          var coding = 0x40;
          if (reader.Read(1) != 0)
            coding |= 0x20;
          coding |= reader.Read(1) != 0 ? 0x13 : 0x11;
          precinct.Coding[image.SubbandOrder[j]] = (byte)coding;
        }

        for (var j = 0; j < image.PacketCount; ++j)
          precinct.Packets[j].SignificanceLength = 0;
        for (var j = 0; j < image.SegmentCount; ++j)
          if ((precinct.Coding[image.SegmentSubband[j]] & 0x20) != 0)
            precinct.Packets[image.SegmentPacket[j]].SignificanceLength += (image.SegmentGroupLength[j] + 7) >> 3;

        reader.Align(8);
        var shortHeaders = image.Components * image.WidthPairs < 0x8000 && image.VerticalLevels - 1 <= 3
                           && !image.LongPacketHeaders && image.Order == NikonHeCodestream.Progression.Rpbc;
        for (var j = 0; j < image.PacketCount; ++j) {
          ref var packet = ref precinct.Packets[j];
          packet.Raw = reader.Read(1) != 0;
          if (shortHeaders) {
            packet.DataLength = (int)reader.Read(15);
            packet.CountLength = (int)reader.Read(13);
            packet.SignLength = (int)reader.Read(11);
          } else {
            packet.DataLength = (int)reader.Read(20);
            packet.CountLength = (int)reader.Read(20);
            packet.SignLength = (int)reader.Read(15);
          }

          reader.Align(8);
          if (packet.Raw)
            packet.SignificanceLength = 0;
          packet.SignificanceLength = ((packet.SignificanceLength + 7) >> 3) & 0x1FFFFFFF;
          packet.SignificanceStart = reader.Position;
          packet.DataStart = packet.SignificanceStart + packet.SignificanceLength + packet.CountLength;
          packet.SignStart = packet.DataStart + packet.DataLength;
          reader.Skip(8 * (packet.SignLength + packet.DataLength + packet.CountLength + packet.SignificanceLength));
        }

        var padding = precinct.Length - (reader.Position - precinctStart);
        if (padding < 0)
          throw new InvalidDataException("A Nikon High Efficiency precinct is longer than its stated length.");
        reader.Skip(8 * padding);
      }

      var stride = image.LineStride;
      var direct = stride * tileStart;
      var output = this._workBase + stride;
      var scratch = this._workBase + 2 * stride;
      var tileEnd = start + length;
      for (var c = 0; c < image.Components; ++c)
        this._state[c] = tileStart == 0 ? LiftState.Lf0FirstImage : LiftState.HfM1First;

      var lineOffset = tileStart != 0 ? tileStart + 2 : 0;
      for (var i = tileStart; i < tileStart + tileHeight + 4 && i < image.HeightPairs; i += 2) {
        var atImageEnd = i + 2 >= image.HeightPairs && tileHeight + tileStart == image.HeightPairs;
        var atTileEnd = i + 2 >= tileHeight + tileStart + 4 || atImageEnd;
        var precinctLine = (i - tileStart) / 2;
        var warmUp = i == tileStart && i != 0;
        var firstOfSlice = i % image.SliceHeight == 0;
        for (var line = 0; line < 2; ++line) {
          var coefficients = this._workBase - stride * line;
          this._DecodePackets(precinctLine, line, coefficients, tileEnd, firstOfSlice);
          direct += this._HorizontalInverse(line, levelDrop[line], widthFactor, widthFactorExp, image.VerticalLevels == 2, coefficients, scratch, output, direct);
          if (warmUp) {
            if (line == 1)
              this._VerticalInverse(1, output, -1);
          } else if (this._VerticalInverse(line != 0 ? line : -1, output, stride * lineOffset))
            ++lineOffset;
        }

        if (atTileEnd && atImageEnd) {
          this._VerticalInverse(-1, -1, stride * lineOffset++);
          this._VerticalInverse(-1, -1, stride * lineOffset++);
          lineOffset += 2;
        }
      }
    }

    private void _DecodePackets(int precinctLine, int line, int coefficients, int tileEnd, bool firstOfSlice) {
      var image = this._image;
      switch (image.Order) {
        case NikonHeCodestream.Progression.Rpbc:
          if (this._DecodeCoefficients(precinctLine, line != 0 ? 2 : 0, coefficients, tileEnd, firstOfSlice))
            this._Require(this._DecodeCoefficients(precinctLine, line != 0 ? 3 : 1, coefficients, tileEnd, firstOfSlice));
          else
            this._Require(false);
          break;
        case NikonHeCodestream.Progression.Vcgh: {
          // LibRaw keeps only the last component's verdict here; the same leniency keeps the same pictures.
          var ok = true;
          for (var c = 0; c < image.Components; ++c)
            ok = this._DecodeCoefficients(precinctLine, image.Components * line + c, coefficients, tileEnd, firstOfSlice);
          this._Require(ok);
          break;
        }
        default:
          this._Require(this._DecodeCoefficients(precinctLine, line, coefficients, tileEnd, firstOfSlice));
          break;
      }
    }

    private void _Require(bool ok) {
      if (!ok)
        throw new InvalidDataException("A Nikon High Efficiency packet's contents disagree with its stated lengths.");
    }

    /// <summary>The truncation of each subband for a precinct's quantisation and refinement (LibRaw's <c>get_sb_gtli</c>).</summary>
    private void _Truncations(Precinct precinct) {
      var image = this._image;
      for (var subband = 0; subband < NikonHeCodestream.MaxSubbands; ++subband) {
        if (image.SubbandSegment[subband * 2] < 0)
          continue;
        var v = precinct.Quantisation - image.SubbandGain[subband];
        if (v > 0) {
          precinct.Truncation[subband] = (byte)Math.Min(v - 1, 15);
          precinct.DataTruncation[subband] = (byte)Math.Min(v - (image.SubbandPriority[subband] < precinct.Refinement ? 1 : 0), 15);
        } else {
          precinct.Truncation[subband] = 0;
          precinct.DataTruncation[subband] = 0;
        }
      }
    }

    /// <summary>Decodes one packet's bitplane counts and coefficients and checks every sub-stream ends where its length says (LibRaw's <c>decode_coeff</c>).</summary>
    private bool _DecodeCoefficients(int precinctIndex, int packetIndex, int coefficients, int tileEnd, bool firstOfSlice) {
      var image = this._image;
      var data = this._pipeline.Data;
      var precinct = this._precincts[precinctIndex];
      var previous = precinctIndex != 0 ? this._precincts[precinctIndex - 1] : null;
      ref var packet = ref precinct.Packets[packetIndex];

      var significance = new NikonHeBitReader(data, packet.SignificanceStart, tileEnd);
      var signs = new NikonHeBitReader(data, packet.SignStart, tileEnd);
      var counts = significance;
      var origin = significance;
      if (packet.SignificanceLength != 0)
        counts.Skip(packet.SignificanceLength * 8);
      var values = new NikonHeBitReader(data, packet.DataStart, data.Length);

      var work = this._work;
      var counted = this._counts;
      Span<int> group = stackalloc int[4];
      var segments = image.PacketSegmentCount[packetIndex];
      for (var s = 0; s < segments; ++s) {
        var segment = image.PacketSegments[packetIndex * NikonHeCodestream.MaxSegments + s];
        var predecessor = image.SegmentPredecessor[segment];
        var subband = image.SegmentSubband[segment];
        var groupOffset = image.SegmentGroupOffset[segment];
        var predecessorOffset = image.SegmentGroupOffset[predecessor];
        var groups = image.SegmentGroupLength[segment];
        var coding = packet.Raw ? 0 : precinct.Coding[subband];
        if (firstOfSlice && (coding & 3) == 3 && predecessorOffset - groupOffset >= 0)
          coding = (byte)((coding & ~3) | 1);

        var truncation = precinct.DataTruncation[subband];
        this._segmentEmpty[segment] = false;
        switch (coding) {
          case 0:
            for (var i = 0; i < groups; ++i)
              counted[groupOffset + i] = Math.Max((byte)counts.Read(4), truncation);
            break;
          case 2:
            counted[groupOffset] = this._countPrediction[segment];
            for (var i = 1; i < groups; ++i)
              counted[groupOffset + i] = (byte)(counted[groupOffset + i - 1] + counts.ReadUnarySigned());
            break;
          case 3:
            for (var i = 0; i < groups; ++i)
              counted[groupOffset + i] = (byte)(counts.ReadUnarySigned() + counted[predecessorOffset + i]);
            break;
          case 0x12:
            counted[groupOffset] = (byte)(this._countPrediction[segment] + precinct.Truncation[subband]);
            for (var i = 1; i < groups; ++i)
              counted[groupOffset + i] = (byte)(counted[groupOffset + i - 1] + counts.ReadUnarySigned());
            break;
          case 0x13:
            for (var i = 0; i < groups; ++i)
              counted[groupOffset + i] = (byte)(counts.ReadUnarySigned() + Math.Max(counted[predecessorOffset + i], precinct.Truncation[subband]));
            break;
          case 0x51: {
            var empty = true;
            for (var i = 0; i < groups; ++i) {
              counted[groupOffset + i] = (byte)(truncation + counts.ReadUnaryUnsigned());
              empty = empty && counted[groupOffset + i] == 0;
            }

            this._segmentEmpty[segment] = empty;
            break;
          }
          case 0x53:
            for (var i = 0; i < groups; ++i)
              counted[groupOffset + i] = _Predict(counts.ReadUnaryUnsigned() | counted[predecessorOffset + i] << 5 | truncation << 9);
            break;
          case 0x71: {
            var empty = true;
            for (int sig = 0, code = 0; sig < (groups + 7) >> 3; ++sig) {
              var insignificant = significance.Read(1) != 0;
              empty = empty && insignificant;
              for (var i = 0; i < 8 && code < groups; ++i, ++code)
                counted[groupOffset + code] = insignificant ? truncation : (byte)(truncation + counts.ReadUnaryUnsigned());
            }

            this._segmentEmpty[segment] = empty;
            break;
          }
          case 0x73: {
            this._segmentEmpty[segment] = image.RunModeZeroCoefficients;
            for (int sig = 0, code = 0; sig < (groups + 7) >> 3; ++sig) {
              var insignificant = significance.Read(1) != 0;
              this._segmentEmpty[segment] = this._segmentEmpty[segment] && insignificant;
              var predecessorTruncation = segment > predecessor
                ? truncation
                : (previous ?? throw new InvalidDataException("A Nikon High Efficiency slice opens with a vertically predicted band.")).DataTruncation[subband];
              var fromZero = this._Empty(predecessor) && predecessorTruncation <= truncation;
              for (var i = 0; i < 8 && code < groups; ++i, ++code) {
                if (insignificant)
                  counted[groupOffset + code] = image.RunModeZeroCoefficients || fromZero
                    ? truncation
                    : _Predict(counted[predecessorOffset + code] << 5 | truncation << 9);
                else
                  counted[groupOffset + code] = fromZero
                    ? (byte)(truncation + counts.ReadUnaryUnsigned())
                    : _Predict(counts.ReadUnaryUnsigned() | counted[predecessorOffset + code] << 5 | truncation << 9);
              }
            }

            break;
          }
          default:
            return false;
        }

        if (this._segmentEmpty[segment]) {
          Array.Clear(work, coefficients + 4 * groupOffset, 4 * groups);
          continue;
        }

        var empty2 = true;
        var scale = image.FractionalBits;
        for (var g = groupOffset; g < groupOffset + groups; ++g) {
          var bitplanes = counted[g] - truncation;
          var target = work.AsSpan(coefficients + 4 * g, 4);
          target.Clear();
          if (bitplanes <= 0)
            continue;

          empty2 = false;
          if (image.SignsSeparate) {
            if (image.UniformQuantiser)
              values.ReadUniformMagnitudes(target, bitplanes, truncation, scale);
            else
              values.ReadDeadzoneMagnitudes(target, bitplanes, truncation, scale);
            for (var k = 0; k < 4; ++k)
              if (target[k] != 0 && signs.Read(1) != 0)
                target[k] = -target[k];
          } else if (image.UniformQuantiser)
            values.ReadUniform(target, bitplanes, truncation, scale);
          else
            values.ReadDeadzone(target, bitplanes, truncation, scale);
        }

        this._segmentEmpty[segment] = empty2;
      }

      values.Align(8);
      significance.Align(8);
      counts.Align(8);
      signs.Align(8);

      return values.UsedBits(packet.DataStart) == packet.DataLength * 8
             && signs.UsedBits(packet.SignStart) == packet.SignLength * 8
             && significance.BitsAheadOf(origin) == packet.SignificanceLength * 8
             && counts.BitsAheadOf(origin) - packet.SignificanceLength * 8 == packet.CountLength * 8;
    }

    private static byte _Predict(int index) {
      if ((uint)index >= (uint)NikonHeTables.VerticalPrediction.Length)
        throw new InvalidDataException("A Nikon High Efficiency bitplane count is outside the prediction table.");
      return NikonHeTables.VerticalPrediction[index];
    }

    /// <summary>The horizontal inverse wavelet of one line of every component (LibRaw's <c>nikonhe_stage_data_idwt_h1_l12</c>).</summary>
    /// <returns>How far the direct-output position advances: one stride.</returns>
    private int _HorizontalInverse(int line, int levelDrop, int widthFactor, int widthFactorExp, bool fullHorizontal, int coefficients, int scratch, int output, int direct) {
      var image = this._image;
      var work = this._work;
      var outputOffset = 0;
      for (var c = 0; c < image.Components; ++c) {
        if (image.SkipDecomposition[c])
          continue;
        _InverseAllLevels(
          work, output + outputOffset, scratch,
          coefficients + 4 * image.SegmentGroupOffset[image.PositionSegmentAt(c, line, 0)],
          (widthFactor + _ComponentWidth(image, c) - 1) / widthFactor, levelDrop - 1,
          image.OddOffset, (c * 3 + line) * 6 + widthFactorExp);
        outputOffset += fullHorizontal ? 2 * image.ComponentChunk[c] : image.ComponentChunk[c];
      }

      for (var c = 0; c < image.Components; ++c) {
        if (!image.SkipDecomposition[c])
          continue;
        if (c != 2 || !fullHorizontal)
          throw new InvalidDataException("Only the third Nikon High Efficiency component may be left undecomposed.");
        Array.Copy(
          work, coefficients + 4 * image.SegmentGroupOffset[image.PositionSegmentAt(2, line, 0)],
          this._pipeline.Stage1, direct + outputOffset,
          (widthFactor + _ComponentWidth(image, 2) - 1) / widthFactor);
        outputOffset += 2 * image.ComponentChunk[2];
      }

      return outputOffset;
    }

    private static int _ComponentWidth(NikonHeCodestream image, int component)
      => component != 0 && image.Is422 ? (image.WidthPairs + 1) / 2 : image.WidthPairs;

    /// <summary>One vertical lifting step of every component (LibRaw's <c>nikonhe_stage_data_idwt_v2</c>).</summary>
    /// <param name="line">The precinct line whose bands decide upscaling, or -1.</param>
    /// <param name="input">Position of the horizontally reconstructed line in the work block, or -1 for none.</param>
    /// <param name="output">Position of the first-stage plane row to write, or -1 for none.</param>
    /// <returns>Whether the first component had already produced output before this step.</returns>
    private bool _VerticalInverse(int line, int input, int output) {
      var image = this._image;
      var first = this._first;
      var second = this._second;
      var reachedOutput = this._state[0] >= LiftState.LfUp;
      for (var c = 0; c < image.Components; ++c) {
        var w = image.SkipDecomposition[c] ? 0 : 2 * image.ComponentChunk[c];
        var upscale = line >= 0 && input >= 0
                      && this._Empty(image.PositionSegmentAt(c, line, 0))
                      && this._Empty(image.PositionSegmentAt(c, line, 1));
        this._Lift(input, output, first, second, w, ref this._state[c], upscale);
        if (input >= 0)
          input += w;
        if (output >= 0)
          output += w;
        first += w;
        second += w;
      }

      return reachedOutput;
    }

    /// <summary>The vertical 5/3 lifting state machine for one component (LibRaw's <c>idwt53_ver_lift_tile</c>).</summary>
    private void _Lift(int input, int output, int b1, int b2, int w, ref LiftState state, bool upscale) {
      var src = this._work;
      var dst = this._pipeline.Stage1;
      var buf = this._work;
      void NeedInput() {
        if (input < 0)
          throw new InvalidDataException("The Nikon High Efficiency vertical wavelet ran out of lines.");
      }

      void NeedOutput() {
        if (output < 0)
          throw new InvalidDataException("The Nikon High Efficiency vertical wavelet produced a line it has nowhere to put.");
      }

      switch (state) {
        case LiftState.HfM1First:
          if (upscale)
            state = LiftState.Lf0Up;
          else {
            NeedInput();
            for (var col = 0; col < w; ++col)
              buf[b1 + col] = src[input + col];
            state = LiftState.Lf0First;
          }

          break;
        case LiftState.Lf0First:
          NeedInput();
          for (var col = 0; col < w; ++col)
            buf[b1 + col] = (src[input + col] << 2) - buf[b1 + col];
          state = LiftState.Hf0;
          break;
        case LiftState.Lf0FirstImage:
        case LiftState.Lf0Up:
          NeedInput();
          for (var col = 0; col < w; ++col)
            buf[b1 + col] = src[input + col] << 2;
          state = state == LiftState.Lf0FirstImage ? LiftState.Hf0FirstImage : LiftState.Hf0;
          break;
        case LiftState.Hf0:
        case LiftState.Hf0FirstImage:
          if (upscale) {
            for (var col = 0; col < w; ++col)
              buf[b2 + col] = (buf[b1 + col] + 1) >> 2;
            state = LiftState.LfUp;
          } else {
            NeedInput();
            var factor = state == LiftState.Hf0FirstImage ? 2 : 1;
            for (var col = 0; col < w; ++col) {
              buf[b2 + col] = (buf[b1 + col] - factor * src[input + col] + 1) >> 2;
              buf[b1 + col] = src[input + col];
            }

            state = LiftState.Lf;
          }

          break;
        case LiftState.LfUp:
          NeedOutput();
          for (var col = 0; col < w; ++col)
            dst[output + col] = buf[b2 + col];
          if (input >= 0) {
            for (var col = 0; col < w; ++col)
              buf[b1 + col] = src[input + col] << 2;
            state = LiftState.Hf;
          } else
            state = LiftState.GhostUp;
          break;
        case LiftState.Lf:
          NeedOutput();
          if (input >= 0) {
            for (var col = 0; col < w; ++col) {
              dst[output + col] = buf[b2 + col];
              buf[b2 + col] += buf[b1 + col] << 1;
              buf[b1 + col] = (src[input + col] << 2) - buf[b1 + col];
            }

            state = LiftState.Hf;
          } else {
            for (var col = 0; col < w; ++col)
              dst[output + col] = buf[b2 + col];
            state = LiftState.Ghost;
          }

          break;
        case LiftState.Hf:
          NeedOutput();
          if (upscale) {
            for (var col = 0; col < w; ++col) {
              var previous = buf[b2 + col];
              buf[b2 + col] = (buf[b1 + col] + 1) >> 2;
              dst[output + col] = (previous + buf[b2 + col]) >> 1;
            }

            state = LiftState.LfUp;
          } else {
            NeedInput();
            for (var col = 0; col < w; ++col) {
              var next = (buf[b1 + col] - src[input + col] + 1) >> 2;
              dst[output + col] = (buf[b2 + col] + next) >> 1;
              buf[b1 + col] = src[input + col];
              buf[b2 + col] = next;
            }

            state = LiftState.Lf;
          }

          break;
        case LiftState.Ghost:
          NeedOutput();
          for (var col = 0; col < w; ++col)
            dst[output + col] = buf[b1 + col] + buf[b2 + col];
          state = LiftState.Final;
          break;
        case LiftState.GhostUp:
          NeedOutput();
          for (var col = 0; col < w; ++col)
            dst[output + col] = buf[b2 + col];
          state = LiftState.Final;
          break;
      }
    }

    /// <summary>All horizontal inverse 5/3 levels of one component line (LibRaw's <c>idwt53_lift_all</c>).</summary>
    private static void _InverseAllLevels(int[] work, int output, int scratch, int input, int length, int levels, int[] oddOffsets, int oddBase) {
      var even = input;
      while (levels > 0) {
        var odd = input + oddOffsets[oddBase + levels];
        var levelLength = ((1 << (levels - 1)) + length - 1) >> (levels - 1);
        _InverseLevel(work, levels == 1 ? output : scratch, even, odd, levelLength);
        (even, scratch) = (scratch, even);
        --levels;
      }
    }

    /// <summary>One horizontal inverse 5/3 lifting pass (LibRaw's <c>idwt53_lift</c>).</summary>
    private static void _InverseLevel(int[] w, int output, int even, int odd, int length) {
      var d1Next = w[odd];
      var s0Next = w[even] - ((w[odd] + 1) >> 1);
      var i = 0;
      for (; i < length - 3; i += 2) {
        var d1 = d1Next;
        var s0 = s0Next;
        d1Next = w[odd + i / 2 + 1];
        s0Next = w[even + i / 2 + 1] - ((d1Next + d1 + 2) >> 2);
        w[output + i] = s0;
        w[output + i + 1] = ((s0Next + s0) >> 1) + d1;
      }

      w[output + i] = s0Next;
      if ((length & 1) != 0) {
        w[output + length - 1] = w[even + (length - 1) / 2] - ((d1Next + 1) >> 1);
        w[output + length - 2] = ((w[output + length - 1] + s0Next) >> 1) + d1Next;
      } else
        w[output + length - 1] = s0Next + d1Next;
    }
  }
}
