using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Reconstructs the indexed tile pictures of Interplay's Lord of the Rings AV.</summary>
/// <remarks>Format behavior from Michal Benes's LGPL-2.1-or-later engine (av.c and lotr_sdl.c);
/// see Formats/LotrAv/FORMAT.md for the byte layout and provenance.</remarks>
public sealed class LotrAvVideoDecoder : IVideoCodecDecoder<LotrAvVideoDecoder> {

  private const int _WIDTH = 224, _HEIGHT = 144, _TILES = 504, _TABLE = _TILES * 2;
  private readonly byte[] _palette;
  private byte[] _previous = new byte[_WIDTH * _HEIGHT];
  private byte[] _older = new byte[_WIDTH * _HEIGHT];
  private long _nextFrame;

  private LotrAvVideoDecoder(ReadOnlySpan<byte> palette) {
    this._palette = new byte[768];
    for (var i = 0; i < this._palette.Length; ++i)
      this._palette[i] = ChannelScaling.Expand6(palette[i]);
  }

  public static string CodecName => "Lord of the Rings AV video";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("LOTR"));

  public static LotrAvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.CodecPrivateData.Length != 768)
      throw new NotSupportedException("Lord of the Rings AV video requires 224x144 pictures and the initial 768-byte palette.");
    return new(stream.CodecPrivateData.Span);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < _TABLE)
      throw new InvalidDataException("Lord of the Rings AV tile descriptor table is truncated.");
    var ordinal = packet.PresentationTimestamp ?? this._nextFrame;
    if (ordinal < 0 || ordinal == long.MaxValue)
      throw new InvalidDataException("Lord of the Rings AV picture ordinal is invalid.");

    // A picture alternates between two buffers; current-frame references see raw tiles already
    // installed and then any earlier reference tiles, in raster order.
    var current = (byte[])this._older.Clone();
    var payload = _TABLE;
    for (var tile = 0; tile < _TILES; ++tile) {
      if (data[2 * tile] != 255 || data[2 * tile + 1] != 255)
        continue;
      if (data.Length - payload < 64)
        throw new InvalidDataException("Lord of the Rings AV raw tile is truncated.");
      var destination = _Destination(tile);
      for (var row = 0; row < 8; ++row)
        data.Slice(payload + row * 8, 8).CopyTo(current.AsSpan(destination + row * _WIDTH, 8));
      payload += 64;
    }
    if (payload != data.Length)
      throw new InvalidDataException("Lord of the Rings AV picture has trailing bytes.");

    for (var tile = 0; tile < _TILES; ++tile) {
      var low = data[2 * tile];
      var high = data[2 * tile + 1];
      if (low == 255 && high == 255)
        continue;
      var encoded = low + 256 * high;
      var quotient = Math.DivRem(encoded, _WIDTH, out var x);
      var source = quotient / 2 * _WIDTH + x;
      if (source + 7 * _WIDTH + 7 >= current.Length)
        throw new InvalidDataException("Lord of the Rings AV tile reference runs beyond its picture buffer.");
      var reference = ((quotient ^ ordinal) & 1) == 0 ? current : this._previous;
      var destination = _Destination(tile);
      for (var row = 0; row < 8; ++row)
        reference.AsSpan(source + row * _WIDTH, 8).CopyTo(current.AsSpan(destination + row * _WIDTH, 8));
    }

    this._older = this._previous;
    this._previous = current;
    this._nextFrame = ordinal + 1;
    frame = new() {
      Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8,
      PixelData = (byte[])current.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static int _Destination(int tile) => tile / 28 * 8 * _WIDTH + tile % 28 * 8;
}
