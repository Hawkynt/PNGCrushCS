using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes CDToons (QkBk) paletted sprite animation in QuickTime.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/cdtoons.c, copyright (C) 2020 Alyssa Milburn
/// &lt;amilburn@zall.org&gt;, LGPL-2.1-or-later. This adaptation is distributed under
/// LGPL-3.0-or-later, without warranty. See the accompanying CDToons specification.
/// </remarks>
public sealed class CDToonsVideoDecoder : IVideoCodecDecoder<CDToonsVideoDecoder> {

  private const int _HEADER = 44;
  private const int _MAX_SPRITES = 1200;
  private const int _MAX_CANVAS = 64 * 1024 * 1024;
  private const int _MAX_CACHE = 256 * 1024 * 1024;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("QkBk");

  private sealed record Sprite(int EndFrame, byte[] Data);

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _canvas;
  private readonly byte[] _palette = new byte[768];
  private readonly byte[] _alpha = new byte[256];
  private readonly Sprite?[] _sprites = new Sprite?[_MAX_SPRITES];
  private int _cachedBytes;
  private int _lastPalette;
  private bool _hasFrame;

  private CDToonsVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._canvas = new byte[width * height];
  }

  public static string CodecName => "CDToons (Broderbund Living Books)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static CDToonsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("CDToons requires a QkBk video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > _MAX_CANVAS)
      throw new InvalidDataException("CDToons canvas dimensions are invalid or exceed 64 Mi pixels.");
    // The sample entry's declared depth does not control the bitstream: QkBk always decodes PAL8.
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty)
      _Require(this._hasFrame, "repeat before the first frame");
    else {
      this._Decode(data);
      this._hasFrame = true;
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._canvas.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
      AlphaTable = (byte[])this._alpha.Clone(),
    };
    return true;
  }

  private void _Decode(ReadOnlySpan<byte> data) {
    _Require(data.Length >= _HEADER, "frame header");
    var frameId = _Word(data, 2);
    var count = _Word(data, 28);
    var offset = _Word(data, 30);
    var placements = data[34];
    var paletteId = _Word(data, 36);
    _Require(offset >= _HEADER + placements * 10 && offset <= data.Length, "definition offset");

    var remaining = data[offset..];
    for (var i = 0; i < count; ++i) {
      _Require(remaining.Length >= 14, "sprite definition");
      var id = _Word(remaining, 0);
      var size = _Dword(remaining, 4);
      _Require(id < _MAX_SPRITES && this._sprites[id] == null, "sprite ID");
      _Require(size >= 14 && size <= remaining.Length, "sprite definition size");
      var length = (int)size - 14;
      _Require(length <= _MAX_CACHE - this._cachedBytes, "sprite cache exceeds 256 MiB");
      this._sprites[id] = new(_Word(remaining, 10), remaining.Slice(14, length).ToArray());
      this._cachedBytes += length;
      remaining = remaining[(int)size..];
    }

    var hasDiff = false;
    while (!remaining.IsEmpty) {
      _Require(remaining.Length >= 8, "embedded block header");
      var tag = _Dword(remaining, 0);
      var size = _Dword(remaining, 4);
      remaining = remaining[8..];
      if (tag == 0x44696666) {
        remaining = this._DecodeDiff(remaining);
        hasDiff = true;
      } else {
        _Require(size >= 8 && size - 8 <= remaining.Length, "embedded block size");
        remaining = remaining[((int)size - 8)..];
      }
    }

    if (!hasDiff) {
      for (var i = 0; i < placements; ++i) {
        var placement = data.Slice(_HEADER + i * 10, 10);
        var id = _Word(placement, 0);
        if (i == 0 && id == 0)
          this._canvas.AsSpan().Fill(data[7]);
        if (_Word(placement, 8) == 0)
          continue;
        _Require(id < _MAX_SPRITES, "placement ID");
        if (this._sprites[id] is not { Data: var sprite } || sprite.Length < 14)
          continue; // Missing definitions are possible after a seek.
        this._Render(sprite.AsSpan(14), _Signed(placement, 4), _Signed(placement, 2),
          _Word(sprite, 2), _Word(sprite, 0));
      }

      if (paletteId != 0 && paletteId != this._lastPalette) {
        _Require(paletteId < _MAX_SPRITES, "palette ID");
        if (this._sprites[paletteId] is { Data: var palette }) {
          _Require(palette.Length == 1536, "palette size");
          this._lastPalette = paletteId;
          if (data[38] == 0) {
            for (var i = 0; i < 768; ++i)
              this._palette[i] = palette[i * 2];
            this._palette.AsSpan(0, 3).Clear();
            this._alpha.AsSpan(1).Fill(255);
          }
        }
      }
    }

    for (var i = 0; i < this._sprites.Length; ++i)
      if (this._sprites[i] is { } sprite && sprite.EndFrame <= frameId) {
        this._cachedBytes -= sprite.Data.Length;
        this._sprites[i] = null;
      }
  }

  private ReadOnlySpan<byte> _DecodeDiff(ReadOnlySpan<byte> data) {
    _Require(data.Length >= 10, "Diff header");
    var count = _Word(data, 0);
    data = data[10..];
    for (var i = 0; i < count; ++i) {
      _Require(data.Length >= 16, "Diff rectangle");
      var top = _Signed(data, 0);
      var left = _Signed(data, 2);
      // The reference decoder truncates this 32-bit field to sixteen bits.
      var size = (ushort)_Dword(data, 8);
      var width = _Word(data, 12);
      var height = _Word(data, 14);
      data = data[16..];
      _Require(size >= 8 && size - 4 <= data.Length, "Diff rectangle size");
      this._Render(data.Slice(4, size - 8), left, top, width, height);
      data = data[(size - 4)..];
    }
    return data;
  }

  private void _Render(ReadOnlySpan<byte> data, int left, int top, int width, int height) {
    var visibleRight = Math.Min(width, this._width - left);
    var visibleBottom = Math.Min(height, this._height - top);
    var visibleLeft = Math.Max(0, -left);
    if (visibleRight <= visibleLeft || visibleBottom <= 0)
      return;

    for (var y = 0; y < visibleBottom; ++y) {
      _Require(data.Length >= 2, "sprite row length");
      var length = _Word(data, 0);
      data = data[2..];
      _Require(length <= data.Length, "sprite row bytes");
      var row = data[..length];
      data = data[length..];
      if (top + y < 0)
        continue;

      var x = 0;
      while (x < visibleRight) {
        _Require(!row.IsEmpty, "sprite opcode");
        var opcode = row[0];
        row = row[1..];
        var run = (opcode & 127) + 1;
        var end = Math.Min(x + run, visibleRight);
        var start = Math.Max(x, visibleLeft);
        var repeat = (opcode & 128) != 0;
        var consumed = repeat ? 1 : end - x;
        _Require(row.Length >= consumed, "sprite run data");
        if (end > start) {
          var target = this._canvas.AsSpan((top + y) * this._width + left + start, end - start);
          if (!repeat)
            row.Slice(start - x, end - start).CopyTo(target);
          else if (row[0] != 0)
            target.Fill(row[0]);
        }
        row = row[consumed..];
        x = end;
      }
    }
  }

  private static int _Word(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

  private static int _Signed(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadInt16BigEndian(data[offset..]);

  private static uint _Dword(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

  private static void _Require(bool valid, string field) {
    if (!valid)
      throw new InvalidDataException($"Invalid or truncated CDToons {field}.");
  }
}
