using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Basis;

namespace FileFormat.Crunch;

/// <summary>A deliberately simple crunch writer: plain DXT compression and a lossless packer for DXT blocks.</summary>
/// <remarks>
/// <see cref="CompressBlocks"/> fits each 4x4 block on its own: the colour endpoints span the
/// bounding box of the block (diagonal turned to follow the colour spread), alpha the range of the
/// alpha values, and every pixel takes the nearest palette entry. No clustering, no endpoint
/// refinement, no rate-distortion trade-off — the files come out larger and blurrier than crunch's.
/// <para/>
/// <see cref="Pack"/> writes Binomial's stream format; Unity's decoder cannot read it. Each
/// distinct endpoint pair and selector set of the blocks becomes one palette entry, so the blocks
/// come back bit-exact — unless a palette would exceed crunch's 8192 entries. Then endpoints lose
/// low bits until they fit and the affected blocks get fresh selectors, and the rarest selector sets
/// are replaced by a coarse 2x2-averaged version of themselves. ETC formats are not written.
/// </remarks>
public static class CrunchEncoder {

  /// <summary>Most entries a palette may have: every palette index delta must be a Huffman symbol.</summary>
  public const int MaxPaletteEntries = 8192;

  private static readonly byte[] _ColorLinearOfCode = [0, 3, 1, 2];
  private static readonly byte[] _ColorCodeOfLinear = [0, 2, 3, 1];
  private static readonly byte[] _AlphaLinearOfCode = [0, 7, 1, 2, 3, 4, 5, 6];
  private static readonly byte[] _AlphaCodeOfLinear = [0, 2, 3, 4, 5, 6, 7, 1];

  private static readonly byte[][] _ChunkTiles = [
    [0, 0, 0, 0], [0, 0, 1, 1], [0, 1, 0, 1], [0, 0, 1, 2],
    [1, 2, 0, 0], [0, 1, 0, 2], [1, 0, 2, 0], [0, 1, 2, 3],
  ];

  private static readonly byte[] _ChunkTileCount = [1, 2, 2, 3, 3, 3, 3, 4];

  /// <summary>Order in which crunch sends the code lengths of the code-length code.</summary>
  private static readonly byte[] _CodeLengthOrder = [17, 18, 19, 20, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16];

  public static bool IsOpaque(ReadOnlySpan<byte> rgba) {
    for (var i = 3; i < rgba.Length; i += 4)
      if (rgba[i] != 255)
        return false;
    return true;
  }

  #region block compression

  /// <summary>Compresses RGBA to DXT1 or DXT5 blocks, rows top first.</summary>
  public static byte[] CompressBlocks(ReadOnlySpan<byte> rgba, int width, int height, CrunchFormat format) {
    if (format is not (CrunchFormat.Dxt1 or CrunchFormat.Dxt5))
      throw new NotSupportedException($"Only DXT1 and DXT5 blocks are compressed here, not {format}.");
    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    var blockSize = format == CrunchFormat.Dxt1 ? 8 : 16;
    var blocks = new byte[blocksX * blocksY * blockSize];
    Span<byte> texels = stackalloc byte[64];
    for (var by = 0; by < blocksY; ++by)
      for (var bx = 0; bx < blocksX; ++bx) {
        // Pixels past the edge repeat the last row and column.
        for (var py = 0; py < 4; ++py)
          for (var px = 0; px < 4; ++px) {
            var x = Math.Min(bx * 4 + px, width - 1);
            var y = Math.Min(by * 4 + py, height - 1);
            rgba.Slice((y * width + x) * 4, 4).CopyTo(texels[((py * 4 + px) * 4)..]);
          }

        var block = blocks.AsSpan((by * blocksX + bx) * blockSize, blockSize);
        if (format == CrunchFormat.Dxt5) {
          _CompressAlpha(texels, 3, block);
          _CompressColor(texels, block[8..]);
        } else
          _CompressColor(texels, block);
      }

    return blocks;
  }

  private static void _CompressColor(ReadOnlySpan<byte> texels, Span<byte> block) {
    Span<int> min = [255, 255, 255];
    Span<int> max = [0, 0, 0];
    Span<int> sum = [0, 0, 0];
    for (var p = 0; p < 16; ++p)
      for (var c = 0; c < 3; ++c) {
        int v = texels[p * 4 + c];
        min[c] = Math.Min(min[c], v);
        max[c] = Math.Max(max[c], v);
        sum[c] += v;
      }

    // Turn the box diagonal to follow the spread: a channel falling while the widest one rises swaps ends.
    var major = 0;
    for (var c = 1; c < 3; ++c)
      if (max[c] - min[c] > max[major] - min[major])
        major = c;
    for (var c = 0; c < 3; ++c) {
      if (c == major)
        continue;
      long covariance = 0;
      for (var p = 0; p < 16; ++p)
        covariance += (long)(texels[p * 4 + major] * 16 - sum[major]) * (texels[p * 4 + c] * 16 - sum[c]);
      if (covariance < 0)
        (min[c], max[c]) = (max[c], min[c]);
    }

    var c0 = _To565(max[0], max[1], max[2]);
    var c1 = _To565(min[0], min[1], min[2]);
    if (c0 < c1)
      (c0, c1) = (c1, c0);
    var selectors = c0 == c1 ? 0u : FitColorSelectors(texels, c0, c1);
    BinaryPrimitives.WriteUInt16LittleEndian(block, c0);
    BinaryPrimitives.WriteUInt16LittleEndian(block[2..], c1);
    BinaryPrimitives.WriteUInt32LittleEndian(block[4..], selectors);
  }

  private static void _CompressAlpha(ReadOnlySpan<byte> texels, int channel, Span<byte> block) {
    int min = 255, max = 0;
    for (var p = 0; p < 16; ++p) {
      min = Math.Min(min, texels[p * 4 + channel]);
      max = Math.Max(max, texels[p * 4 + channel]);
    }

    block[0] = (byte)max;
    block[1] = (byte)min;
    var bits = max == min ? 0ul : FitAlphaSelectors(texels, channel, max, min);
    for (var i = 0; i < 6; ++i)
      block[2 + i] = (byte)(bits >> (8 * i));
  }

  private static ushort _To565(int r, int g, int b) => (ushort)(((r * 31 + 127) / 255) << 11 | ((g * 63 + 127) / 255) << 5 | ((b * 31 + 127) / 255));

  private static void _From565(int c, Span<int> rgb) {
    var r = c >> 11 & 31;
    var g = c >> 5 & 63;
    var b = c & 31;
    rgb[0] = r << 3 | r >> 2;
    rgb[1] = g << 2 | g >> 4;
    rgb[2] = b << 3 | b >> 2;
  }

  /// <summary>Picks each pixel's nearest colour of a DXT1 block with these endpoints; the 3-colour mode maps transparent pixels to code 3.</summary>
  internal static uint FitColorSelectors(ReadOnlySpan<byte> texels, int c0, int c1, bool allowTransparent = false) {
    Span<int> a = stackalloc int[3];
    Span<int> b = stackalloc int[3];
    _From565(c0, a);
    _From565(c1, b);
    var fourColors = c0 > c1;
    Span<int> palette = stackalloc int[12];
    for (var c = 0; c < 3; ++c) {
      palette[c] = a[c];
      palette[3 + c] = b[c];
      palette[6 + c] = fourColors ? (2 * a[c] + b[c]) / 3 : (a[c] + b[c]) / 2;
      palette[9 + c] = fourColors ? (a[c] + 2 * b[c]) / 3 : 0;
    }

    var entries = fourColors ? 4 : 3;
    uint selectors = 0;
    for (var p = 0; p < 16; ++p) {
      var best = 0;
      if (!fourColors && allowTransparent && texels[p * 4 + 3] < 128)
        best = 3;
      else {
        var bestError = int.MaxValue;
        for (var i = 0; i < entries; ++i) {
          var error = 0;
          for (var c = 0; c < 3; ++c) {
            var d = texels[p * 4 + c] - palette[i * 3 + c];
            error += d * d;
          }

          if (error < bestError) {
            bestError = error;
            best = i;
          }
        }
      }

      selectors |= (uint)best << (2 * p);
    }

    return selectors;
  }

  /// <summary>Picks each pixel's nearest value of a DXT5 alpha block with these endpoints, in either mode.</summary>
  internal static ulong FitAlphaSelectors(ReadOnlySpan<byte> texels, int channel, int a0, int a1) {
    Span<int> values = stackalloc int[8];
    values[0] = a0;
    values[1] = a1;
    if (a0 > a1)
      for (var i = 1; i < 7; ++i)
        values[i + 1] = ((7 - i) * a0 + i * a1) / 7;
    else {
      for (var i = 1; i < 5; ++i)
        values[i + 1] = ((5 - i) * a0 + i * a1) / 5;
      values[6] = 0;
      values[7] = 255;
    }

    ulong bits = 0;
    for (var p = 0; p < 16; ++p) {
      int v = texels[p * 4 + channel];
      var best = 0;
      for (var i = 1; i < 8; ++i)
        if (Math.Abs(values[i] - v) < Math.Abs(values[best] - v))
          best = i;
      bits |= (ulong)best << (3 * p);
    }

    return bits;
  }

  #endregion

  #region packing

  /// <summary>One block taken apart: endpoint and selector words of its colour part and of up to two alpha parts.</summary>
  private struct BlockParts {
    public uint ColorEndpoints;
    public uint ColorSelectors;
    public ushort Alpha0Endpoints;
    public ulong Alpha0Selectors;
    public ushort Alpha1Endpoints;
    public ulong Alpha1Selectors;
  }

  /// <summary>Writes the levels of a DXT crunch file as a Binomial stream; the header fields come from <paramref name="file"/>.</summary>
  public static byte[] Pack(CrunchFile file) {
    var format = file.Format;
    if (format is CrunchFormat.Dxt3 or > CrunchFormat.Dxt5A)
      throw new NotSupportedException($"Crunch {format} is not written; only the DXT formats Binomial's crunch transcodes are.");
    if (file.Width is < 1 or > CrunchHeader.MaxSide || file.Height is < 1 or > CrunchHeader.MaxSide)
      throw new InvalidDataException($"Crunch holds sides of 1 to {CrunchHeader.MaxSide} pixels, not {file.Width}x{file.Height}.");
    if (file.FaceCount is not (1 or 6))
      throw new InvalidDataException("Crunch holds 1 or 6 faces.");
    if (file.Levels.Count < 1 || file.Levels.Count > CrunchHeader.MaxLevels(file.Width, file.Height))
      throw new InvalidDataException($"{file.Levels.Count} levels do not suit {file.Width}x{file.Height}.");

    var hasColor = format is CrunchFormat.Dxt1 or >= CrunchFormat.Dxt5 and <= CrunchFormat.Dxt5AGBR;
    var alphaBlocks = format switch {
      CrunchFormat.Dxt1 => 0,
      CrunchFormat.DxnXY or CrunchFormat.DxnYX => 2,
      _ => 1,
    };
    var blockSize = CrunchTranscoder.BlockSize(format);
    var colorAt = alphaBlocks == 1 && hasColor ? 8 : 0;

    // Take every block apart.
    var parts = new BlockParts[file.Levels.Count][][];
    for (var l = 0; l < file.Levels.Count; ++l) {
      var level = file.Levels[l];
      var width = Math.Max(1, file.Width >> l);
      var height = Math.Max(1, file.Height >> l);
      if (level.Width != width || level.Height != height || level.Faces.Length != file.FaceCount)
        throw new InvalidDataException($"Crunch level {l} should be {width}x{height} with {file.FaceCount} faces.");
      var count = ((width + 3) / 4) * ((height + 3) / 4);
      parts[l] = new BlockParts[file.FaceCount][];
      for (var f = 0; f < file.FaceCount; ++f) {
        var blocks = level.Faces[f];
        if (blocks.Length != count * blockSize)
          throw new InvalidDataException($"Crunch level {l} face {f} should hold {count * blockSize} bytes of blocks.");
        var faceParts = parts[l][f] = new BlockParts[count];
        for (var i = 0; i < count; ++i) {
          var block = blocks.AsSpan(i * blockSize, blockSize);
          ref var part = ref faceParts[i];
          if (hasColor) {
            part.ColorEndpoints = BinaryPrimitives.ReadUInt32LittleEndian(block[colorAt..]);
            part.ColorSelectors = BinaryPrimitives.ReadUInt32LittleEndian(block[(colorAt + 4)..]);
          }

          if (alphaBlocks > 0) {
            part.Alpha0Endpoints = BinaryPrimitives.ReadUInt16LittleEndian(block);
            part.Alpha0Selectors = _Read48(block[2..]);
          }

          if (alphaBlocks > 1) {
            part.Alpha1Endpoints = BinaryPrimitives.ReadUInt16LittleEndian(block[8..]);
            part.Alpha1Selectors = _Read48(block[10..]);
          }
        }
      }
    }

    var all = parts.SelectMany(static l => l).ToArray();
    if (hasColor)
      _FitColorPalettes(all, format == CrunchFormat.Dxt1);
    if (alphaBlocks > 0)
      _FitAlphaPalettes(all, alphaBlocks);

    // Palettes, sorted so that neighbouring entries differ little.
    var colorEndpoints = hasColor ? all.SelectMany(static f => f).Select(static p => p.ColorEndpoints).Distinct().Order().ToArray() : [];
    var colorSelectors = hasColor ? all.SelectMany(static f => f).Select(static p => p.ColorSelectors).Distinct().Order().ToArray() : [];
    var alphaEndpoints = alphaBlocks > 0 ? all.SelectMany(static f => f).SelectMany(p => alphaBlocks > 1 ? new[] { p.Alpha0Endpoints, p.Alpha1Endpoints } : [p.Alpha0Endpoints]).Distinct().Order().ToArray() : [];
    var alphaSelectors = alphaBlocks > 0 ? all.SelectMany(static f => f).SelectMany(p => alphaBlocks > 1 ? new[] { p.Alpha0Selectors, p.Alpha1Selectors } : [p.Alpha0Selectors]).Distinct().Order().ToArray() : [];
    var colorEndpointIndex = _IndexOf(colorEndpoints);
    var colorSelectorIndex = _IndexOf(colorSelectors);
    var alphaEndpointIndex = _IndexOf(alphaEndpoints);
    var alphaSelectorIndex = _IndexOf(alphaSelectors);

    // The level streams as symbols of five models: chunk encodings, then endpoint and selector deltas for colour and alpha.
    var levelSymbols = new List<(int Model, int Symbol)>[file.Levels.Count];
    for (var l = 0; l < levelSymbols.Length; ++l) {
      var blocksX = (Math.Max(1, file.Width >> l) + 3) / 4;
      var blocksY = (Math.Max(1, file.Height >> l) + 3) / 4;
      levelSymbols[l] = _LevelSymbols(parts[l], blocksX, blocksY, hasColor, alphaBlocks,
        colorEndpointIndex, colorSelectorIndex, alphaEndpointIndex, alphaSelectorIndex);
    }

    var frequencies = new uint[5][];
    frequencies[0] = new uint[512];
    frequencies[1] = new uint[Math.Max(1, colorEndpoints.Length)];
    frequencies[2] = new uint[Math.Max(1, colorSelectors.Length)];
    frequencies[3] = new uint[Math.Max(1, alphaEndpoints.Length)];
    frequencies[4] = new uint[Math.Max(1, alphaSelectors.Length)];
    foreach (var symbols in levelSymbols)
      foreach (var (model, symbol) in symbols)
        ++frequencies[model][symbol];
    var models = frequencies.Select(static f => f.Any(static x => x != 0) ? new EncodingModel(f) : null).ToArray();

    // Sections: palettes, tables, levels.
    var sections = new List<byte[]>();
    var colorEndpointBytes = hasColor ? _ColorEndpointStream(colorEndpoints) : [];
    var colorSelectorBytes = hasColor ? _SelectorStream(colorSelectors.Select(static s => _ColorLinear(s)).ToArray(), 4) : [];
    var alphaEndpointBytes = alphaBlocks > 0 ? _AlphaEndpointStream(alphaEndpoints) : [];
    var alphaSelectorBytes = alphaBlocks > 0 ? _SelectorStream(alphaSelectors.Select(static s => _AlphaLinear(s)).ToArray(), 8) : [];
    var tables = new BitWriter();
    models[0]!.WriteTo(tables);
    if (hasColor) {
      models[1]!.WriteTo(tables);
      models[2]!.WriteTo(tables);
    }

    if (alphaBlocks > 0) {
      models[3]!.WriteTo(tables);
      models[4]!.WriteTo(tables);
    }

    var tableBytes = tables.ToArray();
    var levelBytes = levelSymbols.Select(symbols => {
      var writer = new BitWriter();
      foreach (var (model, symbol) in symbols)
        models[model]!.Write(writer, symbol);
      return writer.ToArray();
    }).ToArray();

    var headerSize = CrunchHeader.FixedSize + 4 * file.Levels.Count;
    var offset = headerSize;
    CrunchPalette Place(byte[] bytes, int count) {
      if (bytes.Length == 0)
        return new(0, 0, 0);
      var palette = new CrunchPalette(offset, bytes.Length, count);
      offset += bytes.Length;
      sections.Add(bytes);
      return palette;
    }

    var colorEndpointPalette = Place(colorEndpointBytes, colorEndpoints.Length);
    var colorSelectorPalette = Place(colorSelectorBytes, colorSelectors.Length);
    var alphaEndpointPalette = Place(alphaEndpointBytes, alphaEndpoints.Length);
    var alphaSelectorPalette = Place(alphaSelectorBytes, alphaSelectors.Length);
    var tablesOffset = offset;
    sections.Add(tableBytes);
    offset += tableBytes.Length;
    var levelOffsets = new int[levelBytes.Length];
    for (var l = 0; l < levelBytes.Length; ++l) {
      levelOffsets[l] = offset;
      sections.Add(levelBytes[l]);
      offset += levelBytes[l].Length;
    }

    if (tableBytes.Length > ushort.MaxValue || sections.Any(static s => s.Length > 0xFFFFFF))
      throw new InvalidDataException("Crunch stream sections outgrow their size fields.");

    var header = new CrunchHeader {
      HeaderSize = headerSize,
      DataSize = offset,
      Width = file.Width,
      Height = file.Height,
      Levels = file.Levels.Count,
      Faces = file.FaceCount,
      Format = format,
      Flags = file.Flags,
      UserData0 = file.UserData0,
      UserData1 = file.UserData1,
      ColorEndpoints = colorEndpointPalette,
      ColorSelectors = colorSelectorPalette,
      AlphaEndpoints = alphaEndpointPalette,
      AlphaSelectors = alphaSelectorPalette,
      TablesSize = tableBytes.Length,
      TablesOffset = tablesOffset,
      LevelOffsets = levelOffsets,
    };

    var result = new byte[offset];
    var at = headerSize;
    foreach (var section in sections) {
      section.CopyTo(result, at);
      at += section.Length;
    }

    header.WriteTo(result);
    return result;
  }

  private static ulong _Read48(ReadOnlySpan<byte> bytes) {
    ulong value = 0;
    for (var i = 0; i < 6; ++i)
      value |= (ulong)bytes[i] << (8 * i);
    return value;
  }

  private static Dictionary<T, int> _IndexOf<T>(T[] palette) where T : notnull {
    var index = new Dictionary<T, int>(palette.Length);
    for (var i = 0; i < palette.Length; ++i)
      index[palette[i]] = i;
    return index;
  }

  /// <summary>The 16 linear 2-bit selectors of a DXT1 selector word, 0 nearest the first endpoint.</summary>
  private static byte[] _ColorLinear(uint selectors) {
    var linear = new byte[16];
    for (var p = 0; p < 16; ++p)
      linear[p] = _ColorLinearOfCode[selectors >> (2 * p) & 3];
    return linear;
  }

  private static byte[] _AlphaLinear(ulong selectors) {
    var linear = new byte[16];
    for (var p = 0; p < 16; ++p)
      linear[p] = _AlphaLinearOfCode[(int)(selectors >> (3 * p) & 7)];
    return linear;
  }

  private static uint _ColorFromLinear(ReadOnlySpan<byte> linear) {
    uint selectors = 0;
    for (var p = 0; p < 16; ++p)
      selectors |= (uint)_ColorCodeOfLinear[linear[p]] << (2 * p);
    return selectors;
  }

  private static ulong _AlphaFromLinear(ReadOnlySpan<byte> linear) {
    ulong selectors = 0;
    for (var p = 0; p < 16; ++p)
      selectors |= (ulong)_AlphaCodeOfLinear[linear[p]] << (3 * p);
    return selectors;
  }

  /// <summary>Brings the colour palettes within crunch's limit, coarsening endpoints first and rare selectors second.</summary>
  private static void _FitColorPalettes(BlockParts[][] faces, bool dxt1) {
    Span<byte> texels = stackalloc byte[64];
    Span<int> a = stackalloc int[3];
    Span<int> b = stackalloc int[3];
    for (var shift = 1; _Distinct(faces, static p => p.ColorEndpoints) > MaxPaletteEntries; ++shift)
      foreach (var face in faces)
        for (var i = 0; i < face.Length; ++i) {
          ref var part = ref face[i];
          var c0 = (int)(part.ColorEndpoints & 0xFFFF);
          var c1 = (int)(part.ColorEndpoints >> 16);
          var transparentMode = dxt1 && c0 <= c1;
          _DecodeColorBlock(part.ColorEndpoints, part.ColorSelectors, dxt1, texels, a, b);
          var q0 = _Coarsen565(c0, shift);
          var q1 = _Coarsen565(c1, shift);
          if (transparentMode ? q0 > q1 : q0 < q1)
            (q0, q1) = (q1, q0);
          part.ColorEndpoints = (uint)(q0 | q1 << 16);
          part.ColorSelectors = q0 == q1 && !transparentMode ? 0 : FitColorSelectors(texels, q0, q1, dxt1);
        }

    _FitSelectors<uint>(faces, static p => p.ColorSelectors, static (ref p, s) => p.ColorSelectors = s,
      static s => _ColorLinear(s), static l => _ColorFromLinear(l), 4);
  }

  private static void _FitAlphaPalettes(BlockParts[][] faces, int alphaBlocks) {
    Span<byte> texels = stackalloc byte[64];
    var shift = 1;
    while (faces.SelectMany(static f => f).SelectMany(p => alphaBlocks > 1 ? new[] { p.Alpha0Endpoints, p.Alpha1Endpoints } : [p.Alpha0Endpoints]).Distinct().Count() > MaxPaletteEntries) {
      foreach (var face in faces)
        for (var i = 0; i < face.Length; ++i) {
          ref var part = ref face[i];
          _CoarsenAlpha(ref part.Alpha0Endpoints, ref part.Alpha0Selectors, shift, texels);
          if (alphaBlocks > 1)
            _CoarsenAlpha(ref part.Alpha1Endpoints, ref part.Alpha1Selectors, shift, texels);
        }

      ++shift;
    }

    _FitSelectors<ulong>(faces, static p => p.Alpha0Selectors, static (ref p, s) => p.Alpha0Selectors = s,
      static s => _AlphaLinear(s), static l => _AlphaFromLinear(l), 8, alphaBlocks > 1 ? static p => p.Alpha1Selectors : null,
      alphaBlocks > 1 ? static (ref p, s) => p.Alpha1Selectors = s : null);
  }

  private static void _CoarsenAlpha(ref ushort endpoints, ref ulong selectors, int shift, Span<byte> texels) {
    int a0 = endpoints & 0xFF, a1 = endpoints >> 8;
    Span<byte> block = stackalloc byte[8];
    block[0] = (byte)a0;
    block[1] = (byte)a1;
    for (var i = 0; i < 6; ++i)
      block[2 + i] = (byte)(selectors >> (8 * i));
    FileFormat.Core.BlockDecoders.Bc4Decoder.DecodeBlock(block, texels);
    var q0 = _CoarsenByte(a0, shift);
    var q1 = _CoarsenByte(a1, shift);
    if (a0 > a1 ? q0 < q1 : q0 > q1)
      (q0, q1) = (q1, q0);
    endpoints = (ushort)(q0 | q1 << 8);
    selectors = FitAlphaSelectors(texels, 0, q0, q1);
  }

  private static int _CoarsenByte(int value, int shift) => Math.Min(255, (value >> shift << shift) | (1 << (shift - 1)));

  private static int _Coarsen565(int color, int shift) {
    int Coarsen(int v, int bits) {
      var s = Math.Min(shift, bits - 1);
      return (v >> s << s) | (1 << (s - 1));
    }

    return Coarsen(color >> 11 & 31, 5) << 11 | Coarsen(color >> 5 & 63, 6) << 5 | Coarsen(color & 31, 5);
  }

  private static void _DecodeColorBlock(uint endpoints, uint selectors, bool dxt1, Span<byte> texels, Span<int> a, Span<int> b) {
    var c0 = (int)(endpoints & 0xFFFF);
    var c1 = (int)(endpoints >> 16);
    _From565(c0, a);
    _From565(c1, b);
    var fourColors = !dxt1 || c0 > c1;
    for (var p = 0; p < 16; ++p) {
      var code = (int)(selectors >> (2 * p) & 3);
      for (var c = 0; c < 3; ++c)
        texels[p * 4 + c] = (byte)(code switch {
          0 => a[c],
          1 => b[c],
          2 => fourColors ? (2 * a[c] + b[c]) / 3 : (a[c] + b[c]) / 2,
          _ => fourColors ? (a[c] + 2 * b[c]) / 3 : 0,
        });
      texels[p * 4 + 3] = (byte)(code == 3 && !fourColors ? 0 : 255);
    }
  }

  private static int _Distinct(BlockParts[][] faces, Func<BlockParts, uint> key) {
    var set = new HashSet<uint>();
    foreach (var face in faces)
      foreach (var part in face)
        set.Add(key(part));
    return set.Count;
  }

  private delegate void Setter<in T>(ref BlockParts part, T value);

  /// <summary>Keeps the commonest selector sets and replaces the rest with their 2x2-averaged form, of which there are few.</summary>
  private static void _FitSelectors<T>(BlockParts[][] faces, Func<BlockParts, T> get, Setter<T> set,
    Func<T, byte[]> toLinear, Func<byte[], T> fromLinear, int levels,
    Func<BlockParts, T>? get2 = null, Setter<T>? set2 = null) where T : notnull {
    var counts = new Dictionary<T, int>();
    foreach (var face in faces)
      foreach (var part in face) {
        counts[get(part)] = counts.GetValueOrDefault(get(part)) + 1;
        if (get2 != null)
          counts[get2(part)] = counts.GetValueOrDefault(get2(part)) + 1;
      }

    if (counts.Count <= MaxPaletteEntries)
      return;

    // Averaged sets have one value per 2x2 quad: levels^4 of them at most.
    var coarse = levels * levels * levels * levels;
    var keep = counts.OrderByDescending(static kv => kv.Value).Take(MaxPaletteEntries - coarse).Select(static kv => kv.Key).ToHashSet();
    T Map(T selectors) {
      if (keep.Contains(selectors))
        return selectors;
      var linear = toLinear(selectors);
      var averaged = new byte[16];
      for (var qy = 0; qy < 4; qy += 2)
        for (var qx = 0; qx < 4; qx += 2) {
          var sum = linear[qy * 4 + qx] + linear[qy * 4 + qx + 1] + linear[(qy + 1) * 4 + qx] + linear[(qy + 1) * 4 + qx + 1];
          var value = (byte)((sum + 2) / 4);
          averaged[qy * 4 + qx] = averaged[qy * 4 + qx + 1] = averaged[(qy + 1) * 4 + qx] = averaged[(qy + 1) * 4 + qx + 1] = value;
        }

      return fromLinear(averaged);
    }

    foreach (var face in faces)
      for (var i = 0; i < face.Length; ++i) {
        set(ref face[i], Map(get(face[i])));
        if (get2 != null && set2 != null)
          set2(ref face[i], Map(get2(face[i])));
      }
  }

  /// <summary>The symbols of one level in decoding order: chunks of 2x2 blocks, rows alternating direction.</summary>
  private static List<(int, int)> _LevelSymbols(BlockParts[][] faces, int blocksX, int blocksY, bool hasColor, int alphaBlocks,
    Dictionary<uint, int> colorEndpointIndex, Dictionary<uint, int> colorSelectorIndex,
    Dictionary<ushort, int> alphaEndpointIndex, Dictionary<ulong, int> alphaSelectorIndex) {
    var chunksX = (blocksX + 1) / 2;
    var chunksY = (blocksY + 1) / 2;
    var colorEndpointCount = colorEndpointIndex.Count;
    var colorSelectorCount = colorSelectorIndex.Count;
    var alphaEndpointCount = alphaEndpointIndex.Count;
    var alphaSelectorCount = alphaSelectorIndex.Count;

    // First every chunk's encoding and palette indices, then the symbols: a chunk-encoding symbol covers three chunks ahead.
    var chunks = new List<(int Encoding, int[] ColorEndpoint, int[] ColorSelector, int[,] AlphaEndpoint, int[,] AlphaSelector)>();
    foreach (var face in faces)
      for (var cy = 0; cy < chunksY; ++cy)
        for (var step = 0; step < chunksX; ++step) {
          var cx = (cy & 1) != 0 ? chunksX - 1 - step : step;
          var colorEndpoint = new int[4];
          var colorSelector = new int[4];
          var alphaEndpoint = new int[2, 4];
          var alphaSelector = new int[2, 4];
          var keys = new (int, int, int)[4];
          for (var b = 0; b < 4; ++b) {
            // A block past the edge copies its neighbour inside, so it never needs an endpoint of its own.
            var x = Math.Min(2 * cx + (b & 1), blocksX - 1);
            var y = Math.Min(2 * cy + (b >> 1), blocksY - 1);
            var part = face[y * blocksX + x];
            if (hasColor) {
              colorEndpoint[b] = colorEndpointIndex[part.ColorEndpoints];
              colorSelector[b] = colorSelectorIndex[part.ColorSelectors];
            }

            if (alphaBlocks > 0) {
              alphaEndpoint[0, b] = alphaEndpointIndex[part.Alpha0Endpoints];
              alphaSelector[0, b] = alphaSelectorIndex[part.Alpha0Selectors];
            }

            if (alphaBlocks > 1) {
              alphaEndpoint[1, b] = alphaEndpointIndex[part.Alpha1Endpoints];
              alphaSelector[1, b] = alphaSelectorIndex[part.Alpha1Selectors];
            }

            keys[b] = (colorEndpoint[b], alphaEndpoint[0, b], alphaEndpoint[1, b]);
          }

          var encoding = 7;
          for (var e = 0; e < 7 && encoding == 7; ++e) {
            var fits = true;
            for (var i = 0; i < 4 && fits; ++i)
              for (var j = i + 1; j < 4 && fits; ++j)
                if (_ChunkTiles[e][i] == _ChunkTiles[e][j] && keys[i] != keys[j])
                  fits = false;
            if (fits && (encoding == 7 || _ChunkTileCount[e] < _ChunkTileCount[encoding]))
              encoding = e;
          }

          chunks.Add((encoding, colorEndpoint, colorSelector, alphaEndpoint, alphaSelector));
        }

    var symbols = new List<(int, int)>();
    int previousColorEndpoint = 0, previousColorSelector = 0;
    var previousAlphaEndpoint = new int[2];
    var previousAlphaSelector = new int[2];
    for (var c = 0; c < chunks.Count; ++c) {
      if (c % 3 == 0) {
        var group = 0;
        for (var k = 0; k < 3 && c + k < chunks.Count; ++k)
          group |= chunks[c + k].Encoding << (3 * k);
        symbols.Add((0, group));
      }

      var chunk = chunks[c];
      var tiles = _ChunkTiles[chunk.Encoding];
      var tileCount = _ChunkTileCount[chunk.Encoding];
      for (var a = 0; a < alphaBlocks; ++a)
        for (var t = 0; t < tileCount; ++t) {
          var index = chunk.AlphaEndpoint[a, Array.IndexOf(tiles, (byte)t)];
          symbols.Add((3, _Delta(index, ref previousAlphaEndpoint[a], alphaEndpointCount)));
        }

      if (hasColor)
        for (var t = 0; t < tileCount; ++t) {
          var index = chunk.ColorEndpoint[Array.IndexOf(tiles, (byte)t)];
          symbols.Add((1, _Delta(index, ref previousColorEndpoint, colorEndpointCount)));
        }

      for (var b = 0; b < 4; ++b) {
        for (var a = 0; a < alphaBlocks; ++a)
          symbols.Add((4, _Delta(chunk.AlphaSelector[a, b], ref previousAlphaSelector[a], alphaSelectorCount)));
        if (hasColor)
          symbols.Add((2, _Delta(chunk.ColorSelector[b], ref previousColorSelector, colorSelectorCount)));
      }
    }

    return symbols;
  }

  private static int _Delta(int index, ref int previous, int count) {
    var delta = index - previous;
    if (delta < 0)
      delta += count;
    previous = index;
    return delta;
  }

  /// <summary>Colour endpoints as six running component deltas: 5-bit ones through one table, 6-bit green through another.</summary>
  private static byte[] _ColorEndpointStream(uint[] endpoints) {
    var symbols = new List<(int Model, int Symbol)>();
    var previous = new int[6];
    foreach (var e in endpoints) {
      // Decoding order a, b, c, d, e, f: first colour R, G, B, then second colour R, G, B.
      int[] values = [(int)(e >> 11 & 31), (int)(e >> 5 & 63), (int)(e & 31), (int)(e >> 27 & 31), (int)(e >> 21 & 63), (int)(e >> 16 & 31)];
      for (var i = 0; i < 6; ++i) {
        var green = i is 1 or 4;
        var modulus = green ? 64 : 32;
        symbols.Add((green ? 1 : 0, (values[i] - previous[i] + modulus) % modulus));
        previous[i] = values[i];
      }
    }

    var model5 = new EncodingModel(_Count(symbols, 0, 32));
    var model6 = new EncodingModel(_Count(symbols, 1, 64));
    var writer = new BitWriter();
    model5.WriteTo(writer);
    model6.WriteTo(writer);
    foreach (var (model, symbol) in symbols)
      (model == 0 ? model5 : model6).Write(writer, symbol);
    return writer.ToArray();
  }

  private static byte[] _AlphaEndpointStream(ushort[] endpoints) {
    var symbols = new List<(int Model, int Symbol)>();
    int previousA = 0, previousB = 0;
    foreach (var e in endpoints) {
      int a = e & 0xFF, b = e >> 8;
      symbols.Add((0, (a - previousA + 256) & 255));
      symbols.Add((0, (b - previousB + 256) & 255));
      previousA = a;
      previousB = b;
    }

    return _SingleModelStream(symbols, 256);
  }

  /// <summary>Selector palettes: each entry as eight symbols, each moving two linear selectors from the previous entry's.</summary>
  private static byte[] _SelectorStream(byte[][] entries, int levels) {
    var range = 2 * levels - 1;
    var bias = levels - 1;
    var symbols = new List<(int Model, int Symbol)>();
    var previous = new byte[16];
    foreach (var entry in entries) {
      for (var j = 0; j < 8; ++j) {
        var d0 = _Wrap(entry[2 * j] - previous[2 * j], levels);
        var d1 = _Wrap(entry[2 * j + 1] - previous[2 * j + 1], levels);
        symbols.Add((0, d0 + bias + (d1 + bias) * range));
      }

      previous = entry;
    }

    return _SingleModelStream(symbols, range * range);
  }

  /// <summary>A difference of selectors as the step of smallest size that reaches it modulo <paramref name="levels"/>.</summary>
  private static int _Wrap(int delta, int levels) {
    delta = ((delta % levels) + levels) % levels;
    return delta > levels / 2 ? delta - levels : delta;
  }

  private static byte[] _SingleModelStream(List<(int Model, int Symbol)> symbols, int alphabet) {
    var model = new EncodingModel(_Count(symbols, 0, alphabet));
    var writer = new BitWriter();
    model.WriteTo(writer);
    foreach (var (_, symbol) in symbols)
      model.Write(writer, symbol);
    return writer.ToArray();
  }

  private static uint[] _Count(List<(int Model, int Symbol)> symbols, int model, int alphabet) {
    var counts = new uint[alphabet];
    foreach (var (m, s) in symbols)
      if (m == model)
        ++counts[s];
    if (counts.All(static c => c == 0))
      counts[0] = 1;
    return counts;
  }

  #endregion

  #region bit stream

  /// <summary>Writes crunch's MSB-first bit stream, zero-padded to a byte.</summary>
  private sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _accumulator;
    private int _count;

    public void Write(uint value, int bits) {
      for (var i = bits - 1; i >= 0; --i) {
        this._accumulator = this._accumulator << 1 | (int)(value >> i & 1);
        if (++this._count == 8) {
          this._bytes.Add((byte)this._accumulator);
          this._accumulator = 0;
          this._count = 0;
        }
      }
    }

    public byte[] ToArray() {
      var bytes = new List<byte>(this._bytes);
      if (this._count > 0)
        bytes.Add((byte)(this._accumulator << (8 - this._count)));
      return bytes.Count == 0 ? [0] : bytes.ToArray();
    }
  }

  /// <summary>A canonical Huffman code built from symbol counts, limited to 16 bits, and its transmission.</summary>
  private sealed class EncodingModel {
    private readonly byte[] _lengths;
    private readonly uint[] _codes;

    public EncodingModel(uint[] frequencies) : this(frequencies, CrunchHuffmanModel.MaxCodeLength) { }

    private EncodingModel(uint[] frequencies, int maxLength) {
      var table = BasisEtc1sHuffmanEncodingTable.Create(frequencies, maxLength);
      this._lengths = table.CodeSizes[..table.TotalUsedCodes];
      this._codes = _Canonical(this._lengths);
    }

    private static uint[] _Canonical(byte[] lengths) {
      var count = new int[CrunchHuffmanModel.MaxCodeLength + 2];
      foreach (var l in lengths)
        if (l != 0)
          ++count[l];
      var next = new uint[CrunchHuffmanModel.MaxCodeLength + 2];
      uint code = 0;
      for (var l = 1; l <= CrunchHuffmanModel.MaxCodeLength; ++l) {
        next[l] = code;
        code = (code + (uint)count[l]) << 1;
      }

      var codes = new uint[lengths.Length];
      for (var s = 0; s < lengths.Length; ++s)
        if (lengths[s] != 0)
          codes[s] = next[lengths[s]]++;
      return codes;
    }

    public void Write(BitWriter writer, int symbol) {
      if (symbol >= this._lengths.Length || this._lengths[symbol] == 0)
        throw new InvalidOperationException($"Symbol {symbol} has no code.");
      writer.Write(this._codes[symbol], this._lengths[symbol]);
    }

    /// <summary>Sends the table as crunch's <c>decode_receive_static_data_model</c> reads it.</summary>
    public void WriteTo(BitWriter writer) {
      writer.Write((uint)this._lengths.Length, 14);

      // Run-length code the lengths: 17/18 for zero runs, 19/20 to repeat the previous length.
      var codes = new List<(int Code, int Extra, int ExtraBits)>();
      for (var i = 0; i < this._lengths.Length;) {
        var length = this._lengths[i];
        var run = 1;
        while (i + run < this._lengths.Length && this._lengths[i + run] == length)
          ++run;
        if (length == 0) {
          var left = run;
          while (left >= 3) {
            if (left >= 11) {
              var take = Math.Min(left, 138);
              codes.Add((18, take - 11, 7));
              left -= take;
            } else {
              codes.Add((17, left - 3, 3));
              left = 0;
            }
          }

          for (; left > 0; --left)
            codes.Add((0, 0, 0));
        } else {
          codes.Add((length, 0, 0));
          var left = run - 1;
          while (left >= 3) {
            if (left >= 7) {
              var take = Math.Min(left, 70);
              codes.Add((20, take - 7, 6));
              left -= take;
            } else {
              codes.Add((19, left - 3, 2));
              left = 0;
            }
          }

          for (; left > 0; --left)
            codes.Add((length, 0, 0));
        }

        i += run;
      }

      var frequencies = new uint[21];
      foreach (var (code, _, _) in codes)
        ++frequencies[code];
      var lengthModel = new EncodingModel(frequencies, 7);
      var sent = 1;
      for (var i = 0; i < _CodeLengthOrder.Length; ++i)
        if (_CodeLengthOrder[i] < lengthModel._lengths.Length && lengthModel._lengths[_CodeLengthOrder[i]] != 0)
          sent = i + 1;
      writer.Write((uint)sent, 5);
      for (var i = 0; i < sent; ++i)
        writer.Write(_CodeLengthOrder[i] < lengthModel._lengths.Length ? lengthModel._lengths[_CodeLengthOrder[i]] : 0u, 3);
      foreach (var (code, extra, extraBits) in codes) {
        lengthModel.Write(writer, code);
        writer.Write((uint)extra, extraBits);
      }
    }
  }

  #endregion
}
