using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Writes MSU Screen Capture Lossless (<c>SCLS</c>) video at 24 bits per pixel, or at 16 (5-5-5)
/// when the requested stream asks for 15 or 16 bits per pixel.
/// </summary>
/// <remarks>
/// Uses a plain subset of the coding in <c>Codecs/Scls/SPEC.md</c>: key frames are intra frames
/// (first byte 2) predicting each pixel from the one above, above-left or above-right; inter
/// frames are a single byte 0 when nothing changed, and otherwise mark each changed 16×16 block
/// for run coding (type 1), each pixel taken from the previous frame, the pixel above or
/// above-left, or coded. Sub-rectangles, motion and colour substitution are not written. The
/// coding is lossless, so the decoder returns exactly the pictures given. A key frame is written
/// first and then every <see cref="KeyFrameInterval"/> frames.
/// <para/>
/// A 16-bit stream keeps the top five bits of each colour channel, so it returns exactly the
/// pictures given only when every channel is already a five-bit value widened by repeating its
/// bits (as the decoder hands 16-bit pictures out).
/// </remarks>
public sealed class SclsVideoEncoder : IVideoCodecEncoder<SclsVideoEncoder> {

  /// <summary>How many frames apart key frames are written.</summary>
  public const int KeyFrameInterval = 100;

  /// <summary>The largest block count the inter frame's 16-bit block bounds can address.</summary>
  private const int _MAXIMUM_INTER_BLOCKS = 65536;

  private readonly MediaStreamInfo _requested;
  private readonly SclsState _state;
  private int _sinceKey;

  private SclsVideoEncoder(MediaStreamInfo requested) {
    this._requested = requested;
    this._state = new(requested.Width, requested.Height, requested.BitsPerPixel is 15 or 16 ? SclsWordLayout.Rgb555 : null);
  }

  /// <summary>Bits per pixel of the written stream: 16 or 24.</summary>
  private int _Depth => this._state.Words == null ? 24 : 16;

  public static string CodecName => SclsVideoDecoder.CodecName;

  public static CodecTag Codec => SclsVideoDecoder.Tag;

  public static SclsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SCLS can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException($"An SCLS encoder needs the picture size up front; {stream.Width}x{stream.Height} was supplied.");
    if (stream.Width > SclsVideoDecoder.MaximumSide || stream.Height > SclsVideoDecoder.MaximumSide)
      throw new NotSupportedException(
        $"A picture of {stream.Width}x{stream.Height} is larger than the {SclsVideoDecoder.MaximumSide} on a side SCLS is written at.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var state = this._state;
    if (frame.Width != state.Width || frame.Height != state.Height)
      throw new InvalidDataException(
        $"SCLS geometry is fixed at {state.Width}x{state.Height}; received {frame.Width}x{frame.Height}.");

    var picture = _BottomUp(frame, state);
    var key = state.Previous == null
              || this._sinceKey >= KeyFrameInterval - 1
              || state.BlocksWide * state.BlocksHigh > _MAXIMUM_INTER_BLOCKS;
    var output = new List<byte>(1024);
    if (key) {
      output.Add(2);
      state.ResetModels();
      var encoder = new SclsRangeEncoder(output);
      _EncodeIntra(state, encoder, picture);
      encoder.Finish();
      this._sinceKey = 0;
    } else {
      _EncodeInter(state, output, picture);
      ++this._sinceKey;
    }

    state.Previous = picture;
    packet = new(
      this._requested.Index,
      output.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: key);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    // A 16-bit stream format carries the three masks after the header, as the vendor's encoder writes it.
    var words = this._state.Words;
    var size = BitmapInfoHeader.StructSize + (words == null ? 0 : 12);
    var header = new BitmapInfoHeader(
      HeaderSize: size,
      Width: this._state.Width,
      Height: this._state.Height,
      Planes: 1,
      BitsPerPixel: (short)this._Depth,
      Compression: (int)Codec.Value,
      ImageSize: this._state.StoredBytes,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);
    var format = new byte[size];
    header.WriteTo(format);
    if (words != null)
      for (var i = 0; i < 3; ++i)
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(BitmapInfoHeader.StructSize + 4 * i), words.Masks[i]);

    return new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      Handler = Codec,
      Width = this._state.Width,
      Height = this._state.Height,
      BitsPerPixel = this._Depth,
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      CodecPrivateData = format,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private static byte[] _BottomUp(RawImage frame, SclsState state) {
    var bgr = frame.Format == PixelFormat.Bgr24 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Bgr24);
    var stride = state.Width * 3;
    if (bgr.PixelData.Length < stride * state.Height)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared size.");

    var picture = new byte[stride * state.Height];
    for (var y = 0; y < state.Height; ++y)
      Array.Copy(bgr.PixelData, y * stride, picture, (state.Height - 1 - y) * stride, stride);

    // 16 bits: the components are red, green, blue, five bits each.
    if (state.Words != null)
      for (var at = 0; at < picture.Length; at += 3)
        (picture[at], picture[at + 1], picture[at + 2]) = ((byte)(picture[at + 2] >> 3), (byte)(picture[at + 1] >> 3), (byte)(picture[at] >> 3));
    return picture;
  }

  private static bool _Same(byte[] a, int at, byte[] b, int from)
    => a[at] == b[from] && a[at + 1] == b[from + 1] && a[at + 2] == b[from + 2];

  private static void _EncodeColour(SclsState state, SclsRangeEncoder encoder, byte[] picture, int at) {
    encoder.Encode(state.C0[state.Cx + state.Cx1], picture[at], SclsState.ColourIncrement);
    state.AfterComponent(picture[at]);
    encoder.Encode(state.C1[state.Cx + state.Cx1], picture[at + 1], SclsState.ColourIncrement);
    state.AfterComponent(picture[at + 1]);
    encoder.Encode(state.C2[state.Cx + state.Cx1], picture[at + 2], SclsState.ColourIncrement);
    state.AfterComponent(picture[at + 2]);
  }

  private static void _EncodeIntra(SclsState state, SclsRangeEncoder encoder, byte[] picture) {
    state.Cx = state.Cx1 = 0;
    var width = state.Width;
    var pixels = width * state.Height;
    var k = 0;
    while (k < pixels) {
      var at = k * 3;
      var type = 0;
      if (k > width) {
        if (_Same(picture, at, picture, (k - width) * 3))
          type = 2;
        else if (_Same(picture, at, picture, (k - width - 1) * 3))
          type = 1;
        else if (_Same(picture, at, picture, (k - width + 1) * 3))
          type = 3;
        encoder.Encode(state.Fill, type, state.P3);
      }

      if (type == 0)
        _EncodeColour(state, encoder, picture, at);
      else
        state.AfterCopiedColour(picture[at + 1], picture[at + 2]);

      var run = 1;
      while (run < 255 && k + run < pixels && _Same(picture, (k + run) * 3, picture, at))
        ++run;

      encoder.Encode(state.RunModel, run, SclsState.ColourIncrement);
      k += run;
    }
  }

  private static void _EncodeInter(SclsState state, List<byte> output, byte[] picture) {
    var previous = state.Previous!;
    var (width, height) = (state.Width, state.Height);
    var blocks = state.BlocksWide * state.BlocksHigh;
    var changed = new bool[blocks];
    int first = -1, last = -1;
    for (var by = 0; by < state.BlocksHigh; ++by)
    for (var bx = 0; bx < state.BlocksWide; ++bx) {
      var x0 = bx * SclsState.BlockSize;
      var x1 = Math.Min(x0 + SclsState.BlockSize, width);
      var y0 = by * SclsState.BlockSize;
      var y1 = Math.Min(y0 + SclsState.BlockSize, height);
      var differs = false;
      for (var y = y0; y < y1 && !differs; ++y)
        differs = !picture.AsSpan((y * width + x0) * 3, (x1 - x0) * 3).SequenceEqual(previous.AsSpan((y * width + x0) * 3, (x1 - x0) * 3));
      if (!differs)
        continue;

      var index = by * state.BlocksWide + bx;
      changed[index] = true;
      if (first < 0)
        first = index;
      last = index;
    }

    if (first < 0) {
      output.Add(0);
      return;
    }

    output.Add(1);
    var encoder = new SclsRangeEncoder(output);
    encoder.Encode(state.Bound, first & 0xFF, SclsState.BoundIncrement);
    encoder.Encode(state.Bound, first >> 8, SclsState.BoundIncrement);
    encoder.Encode(state.Bound, last & 0xFF, SclsState.BoundIncrement);
    encoder.Encode(state.Bound, last >> 8, SclsState.BoundIncrement);
    for (var i = first; i <= last;) {
      var value = changed[i];
      var run = 1;
      while (run < 255 && i + run <= last && changed[i + run] == value)
        ++run;
      encoder.Encode(state.BlockType, value ? 1 : 0, state.P0);
      encoder.Encode(state.BlockRun, run, SclsState.BlockRunIncrement);
      i += run;
    }

    state.Cx = state.Cx1 = 0;
    for (var index = first; index <= last; ++index) {
      if (!changed[index])
        continue;

      var x0 = index % state.BlocksWide * SclsState.BlockSize;
      var y0 = index / state.BlocksWide * SclsState.BlockSize;
      var x1 = Math.Min(x0 + SclsState.BlockSize, width);
      var y1 = Math.Min(y0 + SclsState.BlockSize, height);
      var (x, y) = (x0, y0);
      while (y < y1) {
        var at = (y * width + x) * 3;
        var type = 0;
        if (x >= 1 && y >= 1) {
          if (_Same(picture, at, previous, at))
            type = 3;
          else if (_Same(picture, at, picture, at - width * 3))
            type = 2;
          else if (_Same(picture, at, picture, at - width * 3 - 3))
            type = 1;
          encoder.Encode(state.Fill, type, state.P3);
        }

        if (type == 0)
          _EncodeColour(state, encoder, picture, at);
        else
          state.AfterCopiedColour(picture[at + 1], picture[at + 2]);

        // The run covers following positions of the block with the same colour, never leaving it.
        var run = 0;
        var (rx, ry) = (x, y);
        while (run < 255 && ry < y1 && _Same(picture, (ry * width + rx) * 3, picture, at)) {
          ++run;
          if (++rx >= x1) {
            rx = x0;
            ++ry;
          }
        }

        encoder.Encode(state.RunModel, run, SclsState.ColourIncrement);
        (x, y) = (rx, ry);
      }
    }

    encoder.Finish();
  }
}
