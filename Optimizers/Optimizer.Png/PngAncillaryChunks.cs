using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Png;

namespace Optimizer.Png;

/// <summary>
/// The ancillary chunks of the PNG being optimized, made fit for the pixel layout a candidate
/// writes them with.
/// </summary>
/// <remarks>
/// The optimizer rewrites IDAT and is free to change colour type, bit depth and palette, so the
/// chunks cannot simply be copied across. The PNG specification (section 14.2) says what may
/// travel: an unknown chunk only if its safe-to-copy bit (bit 5 of the fourth type byte) is set,
/// because an unsafe-to-copy chunk depends on the image data the encoder has just changed. Known
/// chunks are judged by what they refer to:
/// <list type="bullet">
///   <item><c>bKGD</c> is a palette index, a grey level or an RGB sample in the file's own layout,
///   so it is re-expressed in the new layout, or dropped when the new layout cannot name that
///   colour (a palette without it, a grey picture with a coloured background).</item>
///   <item><c>hIST</c> counts per palette entry, so its counts follow their colours into the new
///   palette, and it goes when there is no palette or an entry has no count to inherit.</item>
///   <item><c>sBIT</c> has one byte per channel of the colour type at the original depth, so it
///   is kept only for an unchanged colour type and depth.</item>
///   <item><c>iCCP</c> must describe a grey profile in a grey picture and a colour one in a colour
///   picture, so it is dropped when the colour type crosses that line.</item>
/// </list>
/// <c>tRNS</c> never arrives here: the optimizer writes its own for the layout it chose. Chunks
/// that do not depend on the samples (text, time, physical size, colour space, suggested palettes)
/// are kept whatever their copy bit says.
/// </remarks>
internal sealed class PngAncillaryChunks {

  /// <summary>Known chunks whose meaning does not depend on how the samples are stored.</summary>
  private static readonly HashSet<string> _LayoutIndependent = [
    "gAMA", "cHRM", "sRGB", "cICP", "mDCV", "cLLI", "pHYs", "sCAL", "oFFs", "pCAL", "sPLT",
    "tEXt", "zTXt", "iTXt", "tIME", "eXIf",
  ];

  private readonly PngChunkReader _chunks;
  private readonly PngColorType _colorType;
  private readonly int _bitDepth;
  private readonly byte[]? _palette;
  private readonly byte[]? _transparency;

  private PngAncillaryChunks(PngChunkReader chunks, PngColorType colorType, int bitDepth, byte[]? palette, byte[]? transparency) {
    this._chunks = chunks;
    this._colorType = colorType;
    this._bitDepth = bitDepth;
    this._palette = palette;
    this._transparency = transparency;
  }

  /// <summary>Collects the ancillary chunks of a PNG along with the layout they were written for.</summary>
  public static PngAncillaryChunks Parse(byte[] png) {
    var colorType = PngColorType.RGBA;
    var bitDepth = 8;
    byte[]? palette = null, transparency = null;

    for (var offset = 8; offset + 12 <= png.Length;) {
      var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
      if (length < 0 || offset + 12 + length > png.Length)
        break;

      var data = png.AsSpan(offset + 8, length);
      switch (Encoding.ASCII.GetString(png, offset + 4, 4)) {
        case "IHDR" when length >= 10:
          bitDepth = data[8];
          colorType = (PngColorType)data[9];
          break;
        case "PLTE":
          palette = data.ToArray();
          break;
        case "tRNS":
          transparency = data.ToArray();
          break;
      }

      offset += 12 + length;
    }

    return new(PngChunkReader.Parse(png), colorType, bitDepth, palette, transparency);
  }

  /// <summary>The chunks to write around a candidate stored in the given layout.</summary>
  public (List<PngChunk> BeforePlte, List<PngChunk> BetweenPlteAndIdat, List<PngChunk> AfterIdat) For(
    PngColorType colorType, int bitDepth, byte[]? palette, int paletteCount, byte[]? transparency) {
    var layout = new _Layout(colorType, bitDepth, palette, paletteCount, transparency);
    return (this._Adapt(this._chunks.BeforePlte, layout), this._Adapt(this._chunks.BetweenPlteAndIdat, layout),
      this._Adapt(this._chunks.AfterIdat, layout));
  }

  private readonly record struct _Layout(PngColorType ColorType, int BitDepth, byte[]? Palette, int PaletteCount, byte[]? Transparency);

  private List<PngChunk> _Adapt(List<PngChunk> chunks, _Layout layout) {
    var result = new List<PngChunk>(chunks.Count);
    foreach (var chunk in chunks) {
      var adapted = chunk.Type switch {
        "bKGD" => this._Background(chunk.Data, layout),
        "hIST" => this._Histogram(chunk.Data, layout),
        "sBIT" => layout.ColorType == this._colorType && layout.BitDepth == this._bitDepth ? chunk.Data : null,
        "iCCP" => _IsGrey(layout.ColorType) == _IsGrey(this._colorType) || _ProfileFits(chunk.Data, layout.ColorType) ? chunk.Data : null,
        _ when _LayoutIndependent.Contains(chunk.Type) => chunk.Data,
        _ => IsSafeToCopy(chunk.Type) ? chunk.Data : null,
      };

      if (adapted != null)
        result.Add(new(chunk.Type, adapted));
    }

    return result;
  }

  /// <summary>Whether a chunk type has its safe-to-copy bit set: a lower-case fourth letter.</summary>
  internal static bool IsSafeToCopy(string type) => type.Length == 4 && (type[3] & 0x20) != 0;

  private static bool _IsGrey(PngColorType colorType) => colorType is PngColorType.Grayscale or PngColorType.GrayscaleAlpha;

  /// <summary>Whether an ICC profile's data colour space suits a picture of the given colour type.</summary>
  private static bool _ProfileFits(byte[] iccp, PngColorType colorType) {
    var nul = Array.IndexOf(iccp, (byte)0);
    if (nul < 0 || nul + 2 > iccp.Length)
      return false;

    try {
      using var input = new MemoryStream(iccp, nul + 2, iccp.Length - nul - 2);
      using var zlib = new ZLibStream(input, CompressionMode.Decompress);
      Span<byte> header = stackalloc byte[20];
      zlib.ReadExactly(header);
      var space = Encoding.ASCII.GetString(header[16..20]);
      return _IsGrey(colorType) ? space == "GRAY" : space == "RGB ";
    } catch (Exception e) when (e is InvalidDataException or EndOfStreamException) {
      return false;
    }
  }

  /// <summary>The background colour re-expressed for the new layout, or null if it cannot be.</summary>
  private byte[]? _Background(byte[] data, _Layout layout) {
    if (this._BackgroundRgb16(data) is not { } rgb)
      return null;

    var (r, g, b) = rgb;

    switch (layout.ColorType) {
      case PngColorType.Palette: {
        if (layout.Palette == null)
          return null;

        var (r8, g8, b8) = (_To8(r), _To8(g), _To8(b));
        if (_To16(r8) != r || _To16(g8) != g || _To16(b8) != b)
          return null;

        // Prefer an opaque entry: the background is drawn behind the picture, not through it.
        var found = -1;
        for (var i = 0; i < layout.PaletteCount; ++i) {
          if (layout.Palette[i * 3] != r8 || layout.Palette[i * 3 + 1] != g8 || layout.Palette[i * 3 + 2] != b8)
            continue;

          var opaque = layout.Transparency == null || i >= layout.Transparency.Length || layout.Transparency[i] == 255;
          if (opaque)
            return [(byte)i];
          if (found < 0)
            found = i;
        }

        return found < 0 ? null : [(byte)found];
      }
      case PngColorType.Grayscale or PngColorType.GrayscaleAlpha:
        if (r != g || g != b || _FromSample16(r, layout.BitDepth) is not { } grey)
          return null;

        return [(byte)(grey >> 8), (byte)grey];
      default: {
        if (_FromSample16(r, layout.BitDepth) is not { } r2 || _FromSample16(g, layout.BitDepth) is not { } g2
            || _FromSample16(b, layout.BitDepth) is not { } b2)
          return null;

        return [(byte)(r2 >> 8), (byte)r2, (byte)(g2 >> 8), (byte)g2, (byte)(b2 >> 8), (byte)b2];
      }
    }
  }

  /// <summary>The original background colour as 16-bit samples, or null if the chunk is malformed.</summary>
  private (int R, int G, int B)? _BackgroundRgb16(byte[] data) {
    switch (this._colorType) {
      case PngColorType.Palette:
        if (data.Length != 1 || this._palette == null || data[0] * 3 + 2 >= this._palette.Length)
          return null;

        var entry = data[0] * 3;
        return (_To16(this._palette[entry]), _To16(this._palette[entry + 1]), _To16(this._palette[entry + 2]));
      case PngColorType.Grayscale or PngColorType.GrayscaleAlpha:
        if (data.Length != 2)
          return null;

        var grey = _ToSample16(BinaryPrimitives.ReadUInt16BigEndian(data), this._bitDepth);
        return (grey, grey, grey);
      default:
        if (data.Length != 6)
          return null;

        return (_ToSample16(BinaryPrimitives.ReadUInt16BigEndian(data), this._bitDepth),
          _ToSample16(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)), this._bitDepth),
          _ToSample16(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4)), this._bitDepth));
    }
  }

  /// <summary>
  /// The palette histogram carried over to the new palette: each new entry inherits the counts of
  /// the old entries with the same colour and alpha.
  /// </summary>
  private byte[]? _Histogram(byte[] data, _Layout layout) {
    if (layout.ColorType != PngColorType.Palette || layout.Palette == null || this._palette == null)
      return null;

    var oldCount = this._palette.Length / 3;
    if (data.Length != oldCount * 2)
      return null;

    var counts = new Dictionary<int, long>();
    for (var i = 0; i < oldCount; ++i) {
      var key = _Rgba(this._palette, this._transparency, i);
      counts[key] = counts.GetValueOrDefault(key) + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i * 2));
    }

    var inherited = new long[layout.PaletteCount];
    var largest = 0L;
    for (var i = 0; i < inherited.Length; ++i) {
      if (!counts.TryGetValue(_Rgba(layout.Palette, layout.Transparency, i), out inherited[i]))
        return null;

      largest = Math.Max(largest, inherited[i]);
    }

    // Merged entries may add up past a 16-bit count; scale them back, keeping a used entry non-zero.
    var result = new byte[inherited.Length * 2];
    for (var i = 0; i < inherited.Length; ++i) {
      var value = largest <= ushort.MaxValue ? inherited[i] : inherited[i] == 0 ? 0 : Math.Max(1, inherited[i] * ushort.MaxValue / largest);
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 2), (ushort)value);
    }

    return result;
  }

  private static int _Rgba(byte[] palette, byte[]? transparency, int index)
    => palette[index * 3] << 24 | palette[index * 3 + 1] << 16 | palette[index * 3 + 2] << 8
      | (transparency != null && index < transparency.Length ? transparency[index] : 255);

  private static int _To16(int value8) => value8 * 257;

  private static int _To8(int value16) => (value16 * 255 + 32767) / 65535;

  /// <summary>Widens a sample of the given depth to sixteen bits.</summary>
  private static int _ToSample16(int sample, int bitDepth) {
    var max = (1 << bitDepth) - 1;
    return (int)((long)Math.Min(sample, max) * 65535 / max);
  }

  /// <summary>Narrows a sixteen-bit sample to the given depth, or null if that depth cannot hold it exactly.</summary>
  private static int? _FromSample16(int sample16, int bitDepth) {
    var max = (1 << bitDepth) - 1;
    var sample = (int)(((long)sample16 * max + 32767) / 65535);
    return _ToSample16(sample, bitDepth) == sample16 ? sample : null;
  }
}
