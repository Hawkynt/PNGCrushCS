using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Stateful CD+G graphics command interpreter, with FFmpeg-compatible packet output.</summary>
/// <remarks>Adapted from Michael Tison's LGPL-2.1-or-later FFmpeg cdgraphics.c. See the notice and CD+G wire contract.</remarks>
public sealed class CdgVideoDecoder : IVideoCodecDecoder<CdgVideoDecoder> {

  private const int _WIDTH = 300, _HEIGHT = 216, _TILE_WIDTH = 6, _TILE_HEIGHT = 12;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("CDG ");
  private readonly byte[] _indices = new byte[_WIDTH * _HEIGHT];
  private readonly byte[] _palette = new byte[16 * 4];
  private readonly byte[] _alpha = new byte[16];
  private int _horizontal, _vertical;

  private CdgVideoDecoder() => Array.Fill(this._alpha, (byte)255);

  public static string CodecName => "CD+G karaoke graphics";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "cdgraphics", StringComparison.OrdinalIgnoreCase)
      || string.Equals(stream.CodecId, "cdg", StringComparison.OrdinalIgnoreCase));

  public static CdgVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException("CD+G graphics require a 300x216 canvas.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var bytes = packet.Data.Span;
    if (bytes.Length != 24)
      throw new InvalidDataException("A CD+G graphics command is exactly 24 bytes.");

    if ((bytes[0] & 63) != 9) {
      frame = null!;
      return false;
    }

    var data = bytes.Slice(4, 16);
    switch (bytes[1] & 63) {
      case 1:
        if ((data[1] & 15) == 0)
          this._indices.AsSpan().Fill((byte)(data[0] & 15));
        break;
      case 2:
        if ((data[1] & 15) == 0)
          this._Border((byte)(data[0] & 15));
        break;
      case 6:
      case 38:
        this._Tile(data, (bytes[1] & 63) == 38);
        break;
      case 20:
      case 24:
        this._Scroll(data, (bytes[1] & 63) == 24);
        break;
      case 28:
        for (var i = 0; i < 16; ++i)
          this._alpha[i] = (byte)(255 - ((data[i] & 63) << 2));
        break;
      case 30:
      case 31:
        this._LoadPalette(data, (bytes[1] & 63) == 30 ? 0 : 8);
        break;
    }

    var pixels = new byte[this._indices.Length * 4];
    for (var i = 0; i < this._indices.Length; ++i)
      this._palette.AsSpan(this._indices[i] * 4, 4).CopyTo(pixels.AsSpan(i * 4, 4));
    frame = new() { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgba32, PixelData = pixels };
    return true;
  }

  private void _LoadPalette(ReadOnlySpan<byte> data, int first) {
    for (var i = 0; i < 8; ++i) {
      var rgb = (data[i * 2] & 63) << 6 | (data[i * 2 + 1] & 63);
      var at = (first + i) * 4;
      this._palette[at] = (byte)((rgb >> 8) * 17);
      this._palette[at + 1] = (byte)(((rgb >> 4) & 15) * 17);
      this._palette[at + 2] = (byte)((rgb & 15) * 17);
      this._palette[at + 3] = this._alpha[first + i];
    }
  }

  private void _Border(byte color) {
    for (var y = 0; y < _HEIGHT; ++y) {
      var row = this._indices.AsSpan(y * _WIDTH, _WIDTH);
      if (y < _TILE_HEIGHT || y >= _HEIGHT - _TILE_HEIGHT)
        row.Fill(color);
      else {
        row[.._TILE_WIDTH].Fill(color);
        row[^_TILE_WIDTH..].Fill(color);
      }
    }
  }

  private void _Tile(ReadOnlySpan<byte> data, bool xor) {
    var top = (data[2] & 31) * _TILE_HEIGHT + this._vertical;
    var left = (data[3] & 63) * _TILE_WIDTH + this._horizontal;
    if (top > _HEIGHT - _TILE_HEIGHT || left > _WIDTH - _TILE_WIDTH)
      throw new InvalidDataException("CD+G tile is outside the canvas.");

    for (var y = 0; y < _TILE_HEIGHT; ++y)
      for (var x = 0; x < _TILE_WIDTH; ++x) {
        var index = (byte)(data[(data[4 + y] >> (5 - x)) & 1] & 15);
        ref var pixel = ref this._indices[(top + y) * _WIDTH + left + x];
        pixel = xor ? (byte)(pixel ^ index) : index;
      }
  }

  private void _Scroll(ReadOnlySpan<byte> data, bool wrap) {
    var horizontal = Math.Min(data[1] & 7, 5);
    var vertical = Math.Min(data[2] & 15, 11);
    // Offset changes are distinct from the coarse tile-direction commands.
    var dx = horizontal - this._horizontal + (((data[1] >> 4) & 3) switch { 1 => 6, 2 => -6, _ => 0 });
    var dy = this._vertical - vertical + (((data[2] >> 4) & 3) switch { 1 => 12, 2 => -12, _ => 0 });
    this._horizontal = horizontal;
    this._vertical = vertical;
    if (dx == 0 && dy == 0)
      return;

    var previous = (byte[])this._indices.Clone();
    var color = (byte)(data[0] & 15);
    // FFmpeg fills exposed vertical strips before horizontal strips; in the corners the horizontal strip wins.
    for (var y = 0; y < _HEIGHT; ++y)
      for (var x = 0; x < _WIDTH; ++x) {
        var sx = x - dx;
        var sy = y - dy;
        this._indices[y * _WIDTH + x] = (uint)sx >= _WIDTH
          ? wrap ? previous[y * _WIDTH + (sx + _WIDTH) % _WIDTH] : color
          : (uint)sy >= _HEIGHT
            ? wrap ? previous[((sy + _HEIGHT) % _HEIGHT) * _WIDTH + x] : color
            : previous[sy * _WIDTH + sx];
      }
  }
}
