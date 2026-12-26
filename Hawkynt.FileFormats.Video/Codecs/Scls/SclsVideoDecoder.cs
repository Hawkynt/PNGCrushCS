using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes MSU Screen Capture Lossless (<c>SCLS</c>) video at 16, 24 and 32 bits per pixel.
/// </summary>
/// <remarks>
/// Range-coded colours with run lengths, predicted from the pixel above, above-left and
/// above-right on key frames, and 16×16 blocks that are kept, motion-copied or run-coded on inter
/// frames, with an optional colour substitution over the previous frame. The coding is described
/// in <c>Codecs/Scls/SPEC.md</c>, which was derived from the vendor's driver by static analysis
/// and checked against that driver's output frame by frame.
/// <para/>
/// Whether a packet is a key frame comes from the container's key-frame flag, as it does for the
/// vendor's driver: the same first byte means different things in key and inter frames.
/// <para/>
/// A 16-bit stream codes the three bit fields its stream format's masks select (5-5-5 when the
/// format carries none); its pictures are handed out as <see cref="PixelFormat.Bgr24"/> with each
/// field widened to eight bits by repeating its bits, the first mask taken as red.
/// <para/>
/// <b>Refused by name:</b> pictures over 16384 on a side, a 16-bit mask that is empty or wider
/// than eight bits, an inter frame with no key frame before it, and every damaged packet that
/// would make a run, block or motion vector leave the picture.
/// </remarks>
public sealed class SclsVideoDecoder : IVideoCodecDecoder<SclsVideoDecoder> {

  internal const int MaximumSide = 16384;

  private readonly MediaStreamInfo _stream;
  private readonly SclsState _state;

  private readonly bool _topDown;

  private SclsVideoDecoder(MediaStreamInfo stream, SclsState state, bool topDown) {
    this._stream = stream;
    this._state = state;
    this._topDown = topDown;
  }

  public static string CodecName => "MSU Screen Capture Lossless (SCLS)";

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("SCLS");

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Tag);
  }

  public static SclsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SCLS can only decode a video stream.");

    var (width, height, depth) = (stream.Width, stream.Height, stream.BitsPerPixel);
    var topDown = false;
    var format = stream.CodecPrivateData.Span;
    if (format.Length >= 16) {
      width = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
      height = BinaryPrimitives.ReadInt32LittleEndian(format[8..]);
      topDown = height < 0;
      height = Math.Abs(height);
      depth = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
    }

    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"SCLS stream {stream.Index} states a picture of {width}x{height}.");
    if (width > MaximumSide || height > MaximumSide)
      throw new NotSupportedException(
        $"SCLS stream {stream.Index} states a picture of {width}x{height}; at most {MaximumSide} on a side is decoded.");
    if (depth is not (0 or 15 or 16 or 24 or 32))
      throw new NotSupportedException($"SCLS stream {stream.Index} states {depth} bits per pixel; SCLS codes 16, 24 and 32.");

    SclsWordLayout? words = null;
    if (depth is 15 or 16)
      // The driver takes the masks from offset 40 whatever biCompression says.
      words = format.Length >= 52
        ? new(BinaryPrimitives.ReadUInt32LittleEndian(format[40..]), BinaryPrimitives.ReadUInt32LittleEndian(format[44..]),
          BinaryPrimitives.ReadUInt32LittleEndian(format[48..]))
        : SclsWordLayout.Rgb555;

    return new(stream, new(width, height, words), topDown);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    var state = this._state;
    var picture = new byte[state.Bytes];
    if (packet.IsKeyFrame)
      _DecodeKey(state, data, picture);
    else {
      if (state.Previous == null)
        throw new InvalidDataException(
          $"SCLS stream {this._stream.Index} starts with an inter frame; there is no key frame to build it on.");
      _DecodeInter(state, data, picture);
    }

    state.Previous = picture;
    frame = _ToImage(state, picture, this._topDown);
    return true;
  }

  private static void _DecodeKey(SclsState state, ReadOnlySpan<byte> data, byte[] picture) {
    switch (data[0]) {
      case 1:
        if (data.Length - 1 < state.StoredBytes)
          throw new InvalidDataException(
            $"A stored SCLS frame carries {data.Length - 1} byte(s) of the {state.StoredBytes} its picture needs.");
        if (state.Words is { } words)
          for (var k = 0; k < picture.Length / 3; ++k)
            words.Split(BinaryPrimitives.ReadUInt16LittleEndian(data[(1 + 2 * k)..]), picture.AsSpan(k * 3, 3));
        else
          data.Slice(1, picture.Length).CopyTo(picture);
        state.ResetModels();
        return;
      case 0:
        state.SelectSmallIncrements();
        break;
    }

    state.ResetModels();
    var decoder = new SclsRangeDecoder(data, 1);
    DecodeIntra(state, ref decoder, picture);
  }

  internal static void DecodeIntra(SclsState state, ref SclsRangeDecoder decoder, byte[] picture) {
    state.Cx = state.Cx1 = 0;
    var width = state.Width;
    var pixels = state.Width * state.Height;
    var k = 0;
    while (k < pixels) {
      var type = k <= width ? 0 : decoder.Decode(state.Fill, state.P3);
      byte c0, c1, c2;
      if (type == 0)
        (c0, c1, c2) = _DecodeColour(state, ref decoder);
      else {
        // Up-left, up, up-right; k > width, so all three are inside the picture.
        var from = (k - width - 2 + type) * 3;
        (c0, c1, c2) = (picture[from], picture[from + 1], picture[from + 2]);
        state.AfterCopiedColour(c1, c2);
      }

      var run = decoder.Decode(state.RunModel, SclsState.ColourIncrement);
      if (run > pixels - k)
        throw new InvalidDataException("An SCLS key frame codes a run past the end of the picture.");

      for (var end = k + run; k < end; ++k) {
        picture[k * 3] = c0;
        picture[k * 3 + 1] = c1;
        picture[k * 3 + 2] = c2;
      }
    }
  }

  private static (byte, byte, byte) _DecodeColour(SclsState state, ref SclsRangeDecoder decoder) {
    var c0 = decoder.Decode(state.C0[state.Cx + state.Cx1], SclsState.ColourIncrement);
    state.AfterComponent(c0);
    var c1 = decoder.Decode(state.C1[state.Cx + state.Cx1], SclsState.ColourIncrement);
    state.AfterComponent(c1);
    var c2 = decoder.Decode(state.C2[state.Cx + state.Cx1], SclsState.ColourIncrement);
    state.AfterComponent(c2);
    return ((byte)c0, (byte)c1, (byte)c2);
  }

  private static void _DecodeInter(SclsState state, ReadOnlySpan<byte> data, byte[] picture) {
    var previous = state.Previous!;
    var flags = data[0];
    if (flags == 0) {
      previous.CopyTo(picture);
      return;
    }

    SclsRangeDecoder decoder;
    // The 16-bit coder has no colour substitution: any other first byte means block coding.
    if ((flags & 2) == 0 || state.Words != null)
      decoder = new(data, 1);
    else {
      if (data.Length < 4)
        throw new InvalidDataException("An SCLS colour substitution ends before its count.");

      var count = data[1] << 16 | data[2] << 8 | data[3];
      decoder = new(data, 4);
      var substitutions = new Dictionary<int, int>();
      for (var i = 0; i < count; ++i) {
        state.Cx = state.Cx1 = 0;
        var (a0, a1, a2) = _DecodeColour(state, ref decoder);
        state.Cx = state.Cx1 = 0;
        var (b0, b1, b2) = _DecodeColour(state, ref decoder);
        substitutions[a0 << 16 | a1 << 8 | a2] = b0 << 16 | b1 << 8 | b2;
      }

      if (substitutions.Count != 0)
        for (var at = 0; at < previous.Length; at += 3)
          if (substitutions.TryGetValue(previous[at] << 16 | previous[at + 1] << 8 | previous[at + 2], out var colour)) {
            previous[at] = (byte)(colour >> 16);
            previous[at + 1] = (byte)(colour >> 8);
            previous[at + 2] = (byte)colour;
          }

      if ((flags & 1) == 0) {
        previous.CopyTo(picture);
        return;
      }
    }

    DecodeBlocks(state, ref decoder, previous, picture);
  }

  internal static void DecodeBlocks(SclsState state, ref SclsRangeDecoder decoder, byte[] previous, byte[] picture) {
    var blocks = state.BlocksWide * state.BlocksHigh;
    var first = decoder.Decode(state.Bound, SclsState.BoundIncrement);
    first |= decoder.Decode(state.Bound, SclsState.BoundIncrement) << 8;
    var last = decoder.Decode(state.Bound, SclsState.BoundIncrement);
    last |= decoder.Decode(state.Bound, SclsState.BoundIncrement) << 8;

    var types = new byte[blocks];
    for (var i = first; i <= last;) {
      var type = decoder.Decode(state.BlockType, state.P0);
      var run = decoder.Decode(state.BlockRun, SclsState.BlockRunIncrement);
      if (run > blocks - i)
        throw new InvalidDataException("An SCLS inter frame codes block types past its last block.");
      for (var end = i + run; i < end; ++i)
        types[i] = (byte)type;
    }

    state.Cx = state.Cx1 = 0;
    var (width, height) = (state.Width, state.Height);
    for (var by = 0; by < state.BlocksHigh; ++by)
    for (var bx = 0; bx < state.BlocksWide; ++bx) {
      var x0 = bx * SclsState.BlockSize;
      var y0 = by * SclsState.BlockSize;
      var x1 = Math.Min(x0 + SclsState.BlockSize, width);
      var y1 = Math.Min(y0 + SclsState.BlockSize, height);
      var type = types[by * state.BlocksWide + bx];
      if (type == 0) {
        _Copy(previous, picture, width, x0, y0, x1, y1, 0, 0);
        continue;
      }

      var kind = type - 1;
      if ((kind & 1) != 0) {
        _Copy(previous, picture, width, x0, y0, x1, y1, 0, 0);
        var sx1 = decoder.Decode(state.Sx1, state.P1);
        var sy1 = decoder.Decode(state.Sy1, state.P1);
        var sx2 = decoder.Decode(state.Sx2, state.P1);
        var sy2 = decoder.Decode(state.Sy2, state.P1);
        (x0, y0, x1, y1) = (x0 + sx1, y0 + sy1, x0 + sx2 + 1, y0 + sy2 + 1);
        if (x1 > width || y1 > height || x0 >= x1 || y0 >= y1)
          throw new InvalidDataException("An SCLS inter frame codes a block rectangle outside its picture.");
      }

      if ((kind & 2) != 0) {
        var mvx = decoder.Decode(state.Mvx, state.P2) - 8;
        var mvy = decoder.Decode(state.Mvy, state.P2) - 8;
        if (x0 + mvx < 0 || y0 + mvy < 0 || x1 + mvx > width || y1 + mvy > height)
          throw new InvalidDataException("An SCLS inter frame codes a motion vector reaching outside its picture.");
        _Copy(previous, picture, width, x0, y0, x1, y1, mvx, mvy);
        continue;
      }

      _DecodeRuns(state, ref decoder, previous, picture, x0, y0, x1, y1);
    }
  }

  private static void _DecodeRuns(SclsState state, ref SclsRangeDecoder decoder, byte[] previous, byte[] picture, int x0, int y0, int x1, int y1) {
    var width = state.Width;
    var height = state.Height;
    var (x, y) = (x0, y0);
    while (y < y1) {
      var at = (y * width + x) * 3;
      var type = x < 1 || y < 1 ? 0 : decoder.Decode(state.Fill, state.P3);
      byte c0, c1, c2;
      switch (type) {
        case 0:
          (c0, c1, c2) = _DecodeColour(state, ref decoder);
          break;
        case 3:
          (c0, c1, c2) = (previous[at], previous[at + 1], previous[at + 2]);
          state.AfterCopiedColour(c1, c2);
          break;
        default:
          // Up-left or up in the frame being built; x and y are at least 1 here.
          var from = at - width * 3 - 6 + type * 3;
          (c0, c1, c2) = (picture[from], picture[from + 1], picture[from + 2]);
          state.AfterCopiedColour(c1, c2);
          break;
      }

      // A run is not stopped at the rectangle's last row: like the driver, it carries on in the
      // rectangle's columns below it, which is only refused once it would leave the picture.
      var run = decoder.Decode(state.RunModel, SclsState.ColourIncrement);
      for (var i = 0; i < run; ++i) {
        if (y >= height)
          throw new InvalidDataException("An SCLS inter frame codes a run past the end of the picture.");

        at = (y * width + x) * 3;
        picture[at] = c0;
        picture[at + 1] = c1;
        picture[at + 2] = c2;
        if (++x >= x1) {
          x = x0;
          ++y;
        }
      }
    }
  }

  private static void _Copy(byte[] from, byte[] to, int width, int x0, int y0, int x1, int y1, int dx, int dy) {
    var length = (x1 - x0) * 3;
    for (var y = y0; y < y1; ++y)
      Array.Copy(from, ((y + dy) * width + x0 + dx) * 3, to, (y * width + x0) * 3, length);
  }

  /// <summary>The packed bottom-up (or top-down) buffer as a top-down BGR picture.</summary>
  private static RawImage _ToImage(SclsState state, byte[] picture, bool topDown) {
    var stride = state.Width * 3;
    var pixels = new byte[picture.Length];
    for (var y = 0; y < state.Height; ++y)
      Array.Copy(picture, (topDown ? y : state.Height - 1 - y) * stride, pixels, y * stride, stride);

    // 16-bit components come red, green, blue and narrower than a byte.
    if (state.Words is { } words)
      for (var at = 0; at < pixels.Length; at += 3)
        (pixels[at], pixels[at + 1], pixels[at + 2]) =
          (words.Widen(2, pixels[at + 2]), words.Widen(1, pixels[at + 1]), words.Widen(0, pixels[at]));

    return new() { Width = state.Width, Height = state.Height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }
}
