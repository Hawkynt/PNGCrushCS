using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Rl2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes RL2 pictures without loss of colour.</summary>
/// <remarks>
/// A stream that brings its own configuration is written over that palette and background. Otherwise the first picture
/// becomes the background and the others are painted where they differ from it. Its 128 most frequent colours are the background's;
/// the 127 indices left for painting are given out as pictures need them, so the configuration
/// is complete once the last picture is encoded. Pictures that need more colours are refused.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Rl2VideoEncoder : IVideoCodecEncoder<Rl2VideoEncoder> {

  private const int _LONGEST_RUN = 255;
  private const int _SHORTEST_RUN = 3;

  private readonly MediaStreamInfo _requested;
  private readonly bool _isGiven;
  private readonly Dictionary<int, byte> _paintable = [];
  private Rl2Canvas? _canvas;
  private byte[] _codedBackground = [];

  private Rl2VideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    if (stream.CodecPrivateData.IsEmpty || !Rl2VideoDecoder.Accepts(stream))
      return;

    this._isGiven = true;
    this._canvas = Rl2Canvas.Parse(stream.CodecPrivateData.Span);
    var (first, end) = this._canvas.Background is null ? (0, 128) : (Rl2Canvas.HighHalf + 1, 256);
    for (var i = first; i < end; ++i)
      this._paintable.TryAdd(_Color(this._canvas.Palette, i), (byte)i);
  }

  public static string CodecName => Rl2VideoDecoder.CodecName;
  public static CodecTag Codec => Rl2VideoDecoder.Tag;

  public static Rl2VideoEncoder Create(MediaStreamInfo stream) {
    Rl2Canvas.Validate(stream);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != Rl2Canvas.Width || frame.Height != Rl2Canvas.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"RL2 needs complete pictures of {Rl2Canvas.Width}x{Rl2Canvas.Height}; received {frame.Width}x{frame.Height}.");

    var rgb = frame.ToRgb24();
    var canvas = this._canvas ??= this._StartFrom(rgb);
    var wished = this._isGiven && frame.Format == PixelFormat.Indexed8 ? frame.PixelData : null;
    var codes = new byte[Rl2Canvas.Pixels - canvas.Start];
    var isLeft = new bool[codes.Length];
    for (var i = 0; i < Rl2Canvas.Pixels; ++i) {
      var color = _Color(rgb, i);
      if (i >= canvas.Start)
        (codes[i - canvas.Start], isLeft[i - canvas.Start]) = this._Code(canvas, i, color, wished);
      else if (_Color(canvas.Palette, canvas.Background?[i] ?? 0) != color)
        throw new NotSupportedException($"RL2 cannot paint pixel {i}: the stream's drawing offset is {canvas.Start}.");
    }

    packet = new(this._requested.Index, _Write(codes, isLeft),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = Rl2VideoDecoder.CodecId,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = Rl2Canvas.Width,
    Height = Rl2Canvas.Height,
    BitsPerPixel = 8,
    CodecPrivateData = this._isGiven ? this._requested.CodecPrivateData : this._Configuration(),
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>How to paint one pixel, and whether the background may be left there; code 0 over a background says it has to.</summary>
  private (byte Code, bool IsLeft) _Code(Rl2Canvas canvas, int at, int color, byte[]? wished) {
    // An index the source already has is kept where the code can say it, even if its colour is there twice.
    if (wished != null && _Color(canvas.Palette, wished[at]) == color) {
      var index = wished[at];
      if (canvas.Background is null ? index < Rl2Canvas.HighHalf : index > Rl2Canvas.HighHalf)
        return ((byte)(index & 0x7F), false);

      if (canvas.Background?[at] == index)
        return (0, true);
    }

    var isLeft = canvas.Background is { } background && _Color(canvas.Palette, background[at]) == color;
    if (isLeft || this._paintable.ContainsKey(color))
      return ((byte)(this._paintable.GetValueOrDefault(color) & 0x7F), isLeft);

    var next = Rl2Canvas.HighHalf + 1 + this._paintable.Count;
    if (this._isGiven || next > byte.MaxValue)
      throw new NotSupportedException(this._isGiven
        ? $"RL2 cannot paint the colour #{color:X6}: the stream's palette has no index for it."
        : "RL2 cannot paint more than 127 colours over its background; reduce the colours of the film first.");

    this._Add(canvas.Palette, color, (byte)next);
    return ((byte)(next & 0x7F), false);
  }

  /// <summary>Makes the first picture the background, as far as its 128 colours go.</summary>
  private Rl2Canvas _StartFrom(byte[] rgb) {
    var counts = new Dictionary<int, int>();
    for (var i = 0; i < Rl2Canvas.Pixels; ++i) {
      var color = _Color(rgb, i);
      counts[color] = counts.GetValueOrDefault(color) + 1;
      if (counts.Count > 255)
        throw new NotSupportedException("RL2 cannot hold more than 255 colours in its first picture; reduce the colours of the film first.");
    }

    var palette = new byte[Rl2Canvas.PaletteBytes];
    var indices = new Dictionary<int, byte>();
    foreach (var (color, _) in counts.OrderByDescending(static c => c.Value)) {
      var isPainted = indices.Count == Rl2Canvas.HighHalf;
      if (isPainted)
        this._Add(palette, color, (byte)(Rl2Canvas.HighHalf + 1 + this._paintable.Count));
      else {
        _SetColor(palette, indices.Count, color);
        indices.Add(color, (byte)indices.Count);
      }
    }

    var background = new byte[Rl2Canvas.Pixels];
    for (var i = 0; i < background.Length; ++i)
      background[i] = indices.GetValueOrDefault(_Color(rgb, i));

    this._codedBackground = _Write(background, new bool[background.Length]);
    return new(0, palette, background);
  }

  private void _Add(byte[] palette, int color, byte index) {
    _SetColor(palette, index, color);
    this._paintable.Add(color, index);
  }

  private byte[] _Configuration() {
    if (this._canvas is not { } canvas)
      return [];

    var result = new byte[Rl2Canvas.FixedBytes + this._codedBackground.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), 256);
    canvas.Palette.CopyTo(result, 6);
    this._codedBackground.CopyTo(result, Rl2Canvas.FixedBytes);
    return result;
  }

  /// <summary>Writes runs of three pixels and more as runs, as the films of the game do, and leaves out what the background completes.</summary>
  private static byte[] _Write(ReadOnlySpan<byte> codes, ReadOnlySpan<bool> isLeft) {
    isLeft = isLeft.TrimEnd(true);
    codes = codes[..isLeft.Length];

    using var output = new MemoryStream();
    while (!codes.IsEmpty) {
      var left = _Run(isLeft, true);
      var painted = codes[0] == 0 && left > 0 ? 0 : _Run(codes, codes[0]);
      var length = Math.Min(Math.Max(left, painted), _LONGEST_RUN);
      var value = left >= painted ? (byte)0 : codes[0];
      if (length >= _SHORTEST_RUN) {
        output.WriteByte((byte)(value | Rl2Canvas.HighHalf));
        output.WriteByte((byte)length);
      } else
        for (var i = 0; i < length; ++i)
          output.WriteByte(value);

      codes = codes[length..];
      isLeft = isLeft[length..];
    }

    output.WriteByte(Rl2Canvas.HighHalf);
    output.WriteByte(0);
    return output.ToArray();
  }

  private static int _Run<T>(ReadOnlySpan<T> values, T value) where T : IEquatable<T> {
    var length = values.IndexOfAnyExcept(value);
    return length < 0 ? values.Length : length;
  }

  private static int _Color(byte[] rgb, int index) => rgb[index * 3] << 16 | rgb[index * 3 + 1] << 8 | rgb[index * 3 + 2];

  private static void _SetColor(byte[] palette, int index, int color) {
    palette[index * 3] = (byte)(color >> 16);
    palette[index * 3 + 1] = (byte)(color >> 8);
    palette[index * 3 + 2] = (byte)color;
  }
}
