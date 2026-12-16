using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the 640x429 indexed video of Discworld II BMV.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/bmvvideo.c, copyright (c) 2011 Konstantin Shishkov,
/// LGPL-2.1-or-later. See Codecs/Bmv/SPEC.md for the packet and run contract.</remarks>
public sealed class BmvVideoDecoder : IVideoCodecDecoder<BmvVideoDecoder> {

  internal const int Width = 640;
  internal const int Height = 429;
  internal const int PixelCount = Width * Height;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("BMVV");

  private byte[] _canvas = new byte[Width + PixelCount];
  private byte[] _palette = new byte[768];
  private bool _hasFrame;

  /// <inheritdoc />
  public static string CodecName => "Discworld II BMV video";

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag)
      || string.Equals(stream.CodecId, "bmv_video", StringComparison.OrdinalIgnoreCase));

  /// <inheritdoc />
  public static BmvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateStream(stream);
    return new();
  }

  internal static void ValidateStream(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video || stream.Width != Width || stream.Height != Height
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Discworld II BMV requires 640x429 PAL8 video.");
  }

  private BmvVideoDecoder() { }

  /// <inheritdoc />
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = this._hasFrame ? this._Snapshot() : null!;
      return this._hasFrame;
    }

    var type = data[0];
    if ((type & 3) is not (2 or 3))
      throw new InvalidDataException("A BMV video packet must have an inter or intra frame type.");

    data = data[1..];
    if ((type & 0x20) != 0) {
      var count = _Take(ref data, 1)[0];
      _Take(ref data, count * 65);
    }

    if ((type & 0x10) != 0)
      _Take(ref data, (type & 0x80) != 0 ? 8 : 10);

    var palette = (type & 8) != 0 ? _Take(ref data, 768).ToArray() : this._palette;
    var offset = (type & 4) != 0 ? BinaryPrimitives.ReadInt16LittleEndian(_Take(ref data, 2))
      : (type & 3) == 3 ? -Width : 0;

    var canvas = (byte[])this._canvas.Clone();
    _DecodeRuns(data, canvas, offset);
    this._canvas = canvas;
    this._palette = palette;
    this._hasFrame = true;
    frame = this._Snapshot();
    return true;
  }

  private RawImage _Snapshot() => new() {
    Width = Width, Height = Height, Format = PixelFormat.Indexed8,
    PixelData = this._canvas.AsSpan(Width, PixelCount).ToArray(),
    Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
  };

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> data, int length) {
    if (data.Length < length)
      throw new InvalidDataException("Truncated BMV video packet field.");

    var result = data[..length];
    data = data[length..];
    return result;
  }

  private static void _DecodeRuns(ReadOnlySpan<byte> data, byte[] canvas, int offset) {
    var forward = offset <= -Width || offset >= 0;
    var cursor = forward ? Width : canvas.Length - 1;
    var end = forward ? canvas.Length : Width - 1;
    var reader = new RunReader(data, forward);
    var mode = 0;
    while (cursor != end) {
      var code = reader.ReadCode();
      var length = (code >> 1) - 1;
      if (length <= 0 || length > Math.Abs(end - cursor))
        throw new InvalidDataException("BMV run exceeds the remaining canvas.");

      mode = (mode + (code & 1)) % 3 + 1;
      var start = forward ? cursor : cursor - length;
      switch (mode) {
        case 1: {
          var source = start + offset;
          if (source < 0 || source > canvas.Length - length || start < offset)
            throw new InvalidDataException("BMV copy addresses outside the reference canvas.");

          // Copy in traversal order: a run can refer to pixels it has just written.
          if (forward) {
            for (var i = 0; i < length; ++i)
              canvas[start + i] = canvas[source + i];
          } else {
            for (var i = length - 1; i >= 0; --i)
              canvas[start + i] = canvas[source + i];
          }

          break;
        }
        case 2:
          reader.ReadLiteral(length).CopyTo(canvas.AsSpan(start, length));
          break;
        case 3: {
          var neighbor = forward ? cursor - 1 : cursor + 1;
          if ((uint)neighbor >= (uint)canvas.Length)
            throw new InvalidDataException("BMV fill has no neighboring pixel.");

          canvas.AsSpan(start, length).Fill(canvas[neighbor]);
          break;
        }
      }

      cursor += forward ? length : -length;
    }
  }

  // Code nibbles and literal bytes share a cursor. The held high nibble survives
  // literal reads, and is consumed before fetching the next code byte.
  private ref struct RunReader {
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _forward;
    private int _cursor;
    private int _held;

    public RunReader(ReadOnlySpan<byte> data, bool forward) {
      this._data = data;
      this._forward = forward;
      this._cursor = forward ? 0 : data.Length - 1;
      this._held = -1;
    }

    private int _ReadNibble() {
      if (this._held >= 0) {
        var result = this._held;
        this._held = -1;
        return result;
      }

      if ((uint)this._cursor >= (uint)this._data.Length)
        throw new InvalidDataException("Truncated BMV run code.");

      var value = this._data[this._cursor];
      this._cursor += this._forward ? 1 : -1;
      this._held = value >> 4;
      return value & 15;
    }

    public int ReadCode() {
      var code = 0;
      for (var shift = 0; shift <= 22; shift += 2) {
        var nibble = this._ReadNibble();
        code |= nibble << shift;
        if (nibble >= 4)
          return code;
      }

      throw new InvalidDataException("BMV run code is too long.");
    }

    // Backward, the reference decoder steps the cursor back by the run length and copies from
    // there, so the literal ends just before the byte the cursor stood on and the next code is
    // read from the lowest literal byte.
    public ReadOnlySpan<byte> ReadLiteral(int length) {
      var start = this._forward ? this._cursor : this._cursor - length;
      if (start < 0 || start > this._data.Length - length)
        throw new InvalidDataException("Truncated BMV literal run.");

      this._cursor = this._forward ? start + length : start;
      return this._data.Slice(start, length);
    }
  }
}
