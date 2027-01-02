using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Xan;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes pictures of <i>Wing Commander III</i>.</summary>
/// <remarks>
/// The coding itself is lossless; the colours are 256 for each picture, with the components the format has. A picture
/// that needs another palette starts a new shot, which a player can begin with. A palette takes up colours as long as it
/// has room, so the configuration is complete once the last picture is encoded.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class XanWc3VideoEncoder : IVideoCodecEncoder<XanWc3VideoEncoder> {

  /// <summary>A palette of the film as it is stored and shown, with what its colours have been mapped to so far.</summary>
  private sealed class Palette(byte[] stored, int count) {
    public byte[] Stored => stored;
    public byte[] Shown { get; private set; } = XanPalette.Show(stored);
    private readonly Dictionary<int, (byte Index, int Error)> _closest = [];
    private int _count = count;

    /// <summary>Takes up the colours it lacks, if there is room for all of them.</summary>
    public bool TryExtend(byte[] rgb) {
      HashSet<int> missing = [];
      for (var i = 0; i < rgb.Length; i += 3) {
        var color = _Color(rgb, i);
        if (this._Closest(color).Error == 0)
          continue;

        var storable = XanPalette.Closest(rgb[i]) << 16 | XanPalette.Closest(rgb[i + 1]) << 8 | XanPalette.Closest(rgb[i + 2]);
        if (this._Closest(storable).Error != 0 && missing.Add(storable) && missing.Count > 256 - this._count)
          return false;
      }

      if (missing.Count == 0)
        return true;

      foreach (var color in missing)
        XanPalette.Store([(byte)(color >> 16), (byte)(color >> 8), (byte)color]).AsSpan(0, 3).CopyTo(stored.AsSpan(3 * this._count++));
      this.Shown = XanPalette.Show(stored);
      this._closest.Clear();
      return true;
    }

    /// <summary>Whether it shows the given colours at all indices in use; if so, none of these takes up another colour from then on.</summary>
    public bool TryKeep(byte[] given, ReadOnlySpan<bool> isUsed) {
      for (var i = 0; i < 256; ++i)
        if (isUsed[i] && !this.Shown.AsSpan(3 * i, 3).SequenceEqual(given.AsSpan(3 * i, 3)))
          return false;

      this._count = Math.Max(this._count, isUsed.LastIndexOf(true) + 1);
      return true;
    }

    /// <summary>The closest index for every pixel and the sum of the squared errors, or null as soon as that passes the limit.</summary>
    public (byte[] Indices, long Error)? Map(byte[] rgb, long limit) {
      var indices = new byte[rgb.Length / 3];
      var total = 0L;
      for (var i = 0; i < indices.Length; ++i) {
        var closest = this._Closest(_Color(rgb, 3 * i));
        indices[i] = closest.Index;
        total += closest.Error;
        if (total > limit)
          return null;
      }

      return (indices, total);
    }

    private (byte Index, int Error) _Closest(int color) {
      if (this._closest.TryGetValue(color, out var known))
        return known;

      var (best, error) = (0, int.MaxValue);
      for (var i = 0; i < this._count && error > 0; ++i) {
        var (r, g, b) = (this.Shown[3 * i] - (color >> 16), this.Shown[3 * i + 1] - (color >> 8 & 255), this.Shown[3 * i + 2] - (color & 255));
        var distance = r * r + g * g + b * b;
        if (distance < error)
          (best, error) = (i, distance);
      }

      return this._closest[color] = ((byte)best, error);
    }

    private static int _Color(byte[] rgb, int at) => rgb[at] << 16 | rgb[at + 1] << 8 | rgb[at + 2];
  }

  private const string _TRANSPARENT = "Wing Commander III has no transparency; the picture holds pixels that are not opaque.";

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly List<Palette> _palettes = [];
  private int _current = -1;
  private byte[] _previous = [];

  private XanWc3VideoEncoder(MediaStreamInfo stream) {
    (this._width, this._height) = XanWc3Picture.SizeOf(stream);
    this._requested = stream;
    if (!XanWc3VideoDecoder.Accepts(stream))
      return;

    foreach (var palette in XanWc3Packet.PalettesOf(stream))
      this._palettes.Add(new(palette.ToArray(), 256));
  }

  public static string CodecName => XanWc3VideoDecoder.CodecName;
  public static CodecTag Codec => XanWc3VideoDecoder.Tag;

  public static XanWc3VideoEncoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"The stream needs complete pictures of {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");

    var (palette, indices) = this._KeepIndices(frame) ?? this._Map(frame);
    var isShot = palette != this._current;
    using var data = new MemoryStream();
    if (isShot)
      XanWc3Packet.WriteShot(data, (uint)palette);

    XanWc3Packet.WriteChunk(data, "VGA "u8, XanWc3Picture.Encode(indices, isShot ? null : this._previous, this._width));
    (this._current, this._previous) = (palette, indices);
    packet = new(this._requested.Index, data.ToArray(),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: isShot);
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = XanWc3VideoDecoder.CodecId,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 8,
    CodecPrivateData = this._palettes.SelectMany(static p => p.Stored).ToArray(),
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Keeps the indices of a picture under a palette that shows their colours exactly, if there is one or a new one does.</summary>
  private (int Palette, byte[] Indices)? _KeepIndices(RawImage frame) {
    if (frame.Format != PixelFormat.Indexed8 || frame.Palette is not { } given)
      return null;

    var indices = frame.PixelData[..(this._width * this._height)];
    Span<bool> isUsed = stackalloc bool[256];
    foreach (var index in indices)
      isUsed[index] = true;

    for (var i = 0; i < 256; ++i)
      if (!isUsed[i])
        continue;
      else if (i >= frame.PaletteCount || 3 * i + 3 > given.Length)
        throw new InvalidDataException("An indexed picture holds an index outside its palette.");
      else if (frame.AlphaTable is { } alpha && i < alpha.Length && alpha[i] != byte.MaxValue)
        throw new NotSupportedException(_TRANSPARENT);

    foreach (var number in this._CurrentFirst())
      if (this._palettes[number].TryKeep(given, isUsed))
        return (number, indices);

    Palette own = new(XanPalette.Store(given.AsSpan(0, Math.Min(given.Length, 3 * frame.PaletteCount))), 256);
    return own.TryKeep(given, isUsed) && this._Add(own) is { } added ? (added, indices) : null;
  }

  private (int Palette, byte[] Indices) _Map(RawImage frame) {
    var pixels = this._width * this._height;
    var bgra = frame.ToBgra32();
    for (var i = 3; i < 4 * pixels; i += 4)
      if (bgra[i] != byte.MaxValue)
        throw new NotSupportedException(_TRANSPARENT);

    var rgb = frame.ToRgb24();
    if (this._current >= 0 && this._palettes[this._current].TryExtend(rgb))
      return (this._current, this._palettes[this._current].Map(rgb, long.MaxValue)!.Value.Indices);

    var colors = ColorQuantizer.Quantize(bgra, pixels, 256);
    Palette own = new(XanPalette.Store(colors.Palette), colors.Count);
    var mapped = own.Map(rgb, long.MaxValue)!.Value;
    var isFull = this._palettes.Count == XanPalette.Most;
    var (best, limit) = ((Palette: -1, Indices: mapped.Indices), isFull ? long.MaxValue : 2 * mapped.Error);
    foreach (var number in this._CurrentFirst())
      if (this._palettes[number].Map(rgb, limit) is { } other) {
        best = (number, other.Indices);
        // The palette in use is good enough where it fits at all: another one would cost a whole new picture.
        if (!isFull || other.Error == 0)
          break;
        limit = other.Error - 1;
      }

    return best.Palette >= 0 ? best : (this._Add(own)!.Value, mapped.Indices);
  }

  /// <summary>The number of a new palette, or null where the film has as many as it can.</summary>
  private int? _Add(Palette palette) {
    if (this._palettes.Count == XanPalette.Most)
      return null;

    this._palettes.Add(palette);
    return this._palettes.Count - 1;
  }

  private IEnumerable<int> _CurrentFirst() {
    if (this._current >= 0)
      yield return this._current;
    for (var i = 0; i < this._palettes.Count; ++i)
      if (i != this._current)
        yield return i;
  }
}
