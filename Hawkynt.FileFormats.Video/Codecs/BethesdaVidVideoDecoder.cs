using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Bethesda VID intra runs, predicted skips and row-offset predicted pictures.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/bethsoftvideo.c, copyright (C) 2007 Nicholas Tung,
/// LGPL-2.1-or-later. This adaptation is distributed under LGPL-3.0-or-later.
/// The native container removes frame delays before supplying packets.</remarks>
public sealed class BethesdaVidVideoDecoder : IVideoCodecDecoder<BethesdaVidVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("VID\0");
  internal const int PaletteBytes = 256 * 3;
  private readonly int _width;
  private readonly int _height;
  private byte[] _pixels;
  private byte[] _palette = new byte[PaletteBytes];
  private bool _hasFrame;

  private BethesdaVidVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._pixels = new byte[this._width * this._height];
  }

  public static string CodecName => "Bethesda VID video";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag)
      || string.Equals(stream.CodecId, "bethsoftvid", StringComparison.OrdinalIgnoreCase));

  internal static void ValidateStream(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Bethesda VID requires an eight-bit video stream.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue || (long)stream.Width * stream.Height > 16_777_216)
      throw new NotSupportedException($"Bethesda VID picture size {stream.Width}x{stream.Height} is outside the supported bounds.");
  }

  public static BethesdaVidVideoDecoder Create(MediaStreamInfo stream) {
    ValidateStream(stream);
    return new(stream);
  }

  /// <summary>Whether the packet supplies both a complete intra picture and its own palette.</summary>
  public static bool IsIndependentFrame(CodedPacket packet) {
    var data = packet.Data.Span;
    return packet.IsKeyFrame && data.Length > PaletteBytes + 1
      && data[0] == 2 && data[PaletteBytes + 1] == 3;
  }

  internal static byte Expand(byte value) => (byte)((value << 2) | (value >> 4));

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (!this._hasFrame)
        return false;
      frame = this._Snapshot();
      return true;
    }

    var palette = this._palette;
    if (data[0] == 2) {
      if (data.Length < PaletteBytes + 1)
        throw new InvalidDataException("Truncated Bethesda VID palette.");
      palette = new byte[PaletteBytes];
      for (var i = 0; i < PaletteBytes; ++i) {
        var value = data[i + 1];
        if (value > 63)
          throw new InvalidDataException("Bethesda VID palette component exceeds six bits.");
        palette[i] = Expand(value);
      }
      data = data[(PaletteBytes + 1)..];
      if (data.IsEmpty) {
        this._palette = palette;
        return false;
      }
    }

    var kind = data[0];
    data = data[1..];
    if (kind is not (1 or 3 or 4))
      throw new InvalidDataException($"Unknown Bethesda VID frame block {kind}.");
    var pos = 0;
    if (kind == 4) {
      if (data.Length < 2)
        throw new InvalidDataException("Truncated Bethesda VID starting row.");
      var row = BinaryPrimitives.ReadUInt16LittleEndian(data);
      if (row >= this._height)
        throw new InvalidDataException("Bethesda VID starting row is outside the picture.");
      pos = row * this._width;
      data = data[2..];
    }

    var pixels = kind == 3 ? new byte[this._pixels.Length] : (byte[])this._pixels.Clone();
    var terminated = false;
    while (!data.IsEmpty) {
      var code = data[0];
      data = data[1..];
      if (code == 0) {
        terminated = true;
        break;
      }
      var count = code & 127;
      if (count > pixels.Length - pos)
        throw new InvalidDataException("Bethesda VID run exceeds the picture.");
      if (code < 128) {
        if (data.Length < count)
          throw new InvalidDataException("Truncated Bethesda VID literal run.");
        data[..count].CopyTo(pixels.AsSpan(pos, count));
        data = data[count..];
      } else if (kind == 3) {
        if (data.IsEmpty)
          throw new InvalidDataException("Truncated Bethesda VID repeat run.");
        pixels.AsSpan(pos, count).Fill(data[0]);
        data = data[1..];
      }
      pos += count;
    }

    if (!data.IsEmpty || (!terminated && pos != pixels.Length) || (kind == 3 && pos != pixels.Length))
      throw new InvalidDataException("Bethesda VID frame is incomplete or has trailing data.");

    this._pixels = pixels;
    this._palette = palette;
    this._hasFrame = true;
    frame = this._Snapshot();
    return true;
  }

  private RawImage _Snapshot() => new() {
    Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
    PixelData = (byte[])this._pixels.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
  };
}
