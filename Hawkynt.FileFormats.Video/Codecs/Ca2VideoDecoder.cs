using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Microcosm CA2's five scalable-RLE modes into indexed pictures.</summary>
/// <remarks>
/// Four quarter-width groups are interleaved by column. Even and odd pictures have independent
/// prediction histories. The documented opcode semantics are implemented independently; the
/// selector width, palette precision and 16-bit command order remain unverified against real
/// files. See ca2-container-spec.md. No encoder or independent conformance is claimed.
/// </remarks>
public sealed class Ca2VideoDecoder : IVideoCodecDecoder<Ca2VideoDecoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;
  private const int _GROUPS = 4;
  private const int _GROUP_WIDTH = _WIDTH / _GROUPS;
  private const int _GROUP_PIXELS = _GROUP_WIDTH * _HEIGHT;
  private readonly int _streamIndex;
  private readonly int _paletteCount;
  private readonly byte[] _palette;
  private readonly byte[][] _references = [new byte[_WIDTH * _HEIGHT], new byte[_WIDTH * _HEIGHT]];
  private int _chain;

  private Ca2VideoDecoder(MediaStreamInfo stream, ReadOnlySpan<byte> palette) {
    this._streamIndex = stream.Index;
    this._paletteCount = palette[0];
    this._palette = new byte[this._paletteCount * 3];
    for (var i = 0; i < this._paletteCount; ++i) {
      this._palette[3 * i] = palette[2 + 3 * i];
      this._palette[3 * i + 1] = palette[3 + 3 * i];
      this._palette[3 * i + 2] = palette[1 + 3 * i];
    }

    // The initial picture is unspecified. An invalid palette index marks positions that have
    // not yet been initialized, rather than fabricating a background for either chain.
    foreach (var reference in this._references)
      reference.AsSpan().Fill(byte.MaxValue);
  }

  /// <summary>The codec's name in the registry.</summary>
  public static string CodecName => "Microcosm CA2 (scalable RLE)";

  /// <summary>Whether this stream carries the CA2 codec tag.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(FileFormat.Ca2.Ca2Container.Tag);
  }

  /// <summary>Creates a decoder with the original palette and two independent reference pictures.</summary>
  public static Ca2VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.BitsPerPixel != 8)
      throw new NotSupportedException("CA2 scalable RLE requires a 320x200 indexed video stream.");

    var palette = stream.CodecPrivateData.Span;
    if (palette.IsEmpty || palette[0] == 0 || palette.Length != 1 + 3 * palette[0])
      throw new InvalidDataException("CA2 scalable RLE requires the original count and BRG palette.");

    return new(stream, palette);
  }

  /// <summary>Applies a complete update; malformed packets leave both prediction histories intact.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.StreamIndex != this._streamIndex)
      throw new InvalidDataException("CA2 picture belongs to a different stream.");

    var littleValid = this._TryPicture(packet.Data.Span, false, out var little, out var usesWords, out var error);
    byte[] picture;
    if (!usesWords) {
      if (!littleValid)
        throw new InvalidDataException(error);
      picture = little;
    } else {
      var bigValid = this._TryPicture(packet.Data.Span, true, out var big, out _, out var bigError);
      if (!littleValid && !bigValid)
        throw new InvalidDataException($"CA2 picture is invalid in either 16-bit command order: {error}; {bigError}");
      if (littleValid && bigValid && !little.AsSpan().SequenceEqual(big))
        throw new InvalidDataException("CA2 16-bit commands admit two different valid pictures.");
      picture = littleValid ? little : big;
    }

    var pixels = new byte[_WIDTH * _HEIGHT];
    for (var group = 0; group < _GROUPS; ++group)
      for (var p = 0; p < _GROUP_PIXELS; ++p)
        pixels[p * _GROUPS + group] = picture[group * _GROUP_PIXELS + p];

    frame = new() {
      Width = _WIDTH,
      Height = _HEIGHT,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = this._paletteCount,
    };

    this._references[this._chain] = picture;
    this._chain ^= 1;
    return true;
  }

  private bool _TryPicture(ReadOnlySpan<byte> data, bool bigEndian, out byte[] picture, out bool usesWords, out string? error) {
    picture = (byte[])this._references[this._chain].Clone();
    usesWords = false;
    var at = 0;
    try {
      for (var group = 0; group < _GROUPS; ++group) {
        var mode = _Byte(data, ref at);
        usesWords |= mode == 3;
        _ReadGroup(data, ref at, picture.AsSpan(group * _GROUP_PIXELS, _GROUP_PIXELS), mode, bigEndian, this._paletteCount);
      }

      if (at != data.Length)
        throw new InvalidDataException("CA2 picture has bytes after its fourth group terminator.");
      foreach (var pixel in picture)
        if (pixel >= this._paletteCount)
          throw new InvalidDataException("CA2 picture skips positions without an initialized prediction reference.");

      error = null;
      return true;
    } catch (InvalidDataException ex) {
      error = ex.Message;
      return false;
    }
  }

  private static void _ReadGroup(ReadOnlySpan<byte> data, ref int at, Span<byte> group, int mode, bool bigEndian, int paletteCount) {
    if (mode is < 0 or > 4)
      throw new InvalidDataException($"CA2 compression method {mode} is not defined.");

    var position = 0;
    while (true) {
      int command = _Byte(data, ref at);
      if (mode == 3) {
        var second = _Byte(data, ref at);
        command = bigEndian ? command << 8 | second : command | second << 8;
      }

      if (mode == 0) {
        if (command == 0) {
          var count = _Byte(data, ref at);
          if (count == 0)
            return;
          var colour = _Index(data, ref at, paletteCount);
          _Take(group, ref position, count).Fill(colour);
        } else if (command < 0x80)
          _Take(group, ref position, command);
        else {
          var destination = _Take(group, ref position, 256 - command);
          foreach (ref var pixel in destination)
            pixel = _Index(data, ref at, paletteCount);
        }
        continue;
      }

      if (mode == 2) {
        if (command == 0x81)
          return;
        if (command < 0x80) {
          var destination = _Take(group, ref position, 1);
          if (command >= paletteCount)
            throw new InvalidDataException("CA2 picture refers to a missing palette entry.");
          destination[0] = (byte)command;
        } else
          _Take(group, ref position, 256 - command);
        continue;
      }

      // Modes 1, 3 and 4 share masked updates, alternating-colour runs and a terminator.
      var maskBits = mode == 3 ? 15 : 7;
      var maskLimit = 1 << maskBits;
      var terminator = mode == 3 ? 0xC000 : 0xC0;
      if (command < maskLimit) {
        var destination = _Take(group, ref position, maskBits);
        for (var i = 0; i < maskBits; ++i)
          if ((command & (1 << (maskBits - i - 1))) != 0)
            destination[i] = _Index(data, ref at, paletteCount);
      } else if (command == terminator)
        return;
      else if (command < terminator) {
        var skip = mode == 4
          ? command < 0xA0 ? command - 0x80 : (command - 0xA0) * 2 * _GROUP_WIDTH
          : terminator - command;
        _Take(group, ref position, skip);
      } else {
        var first = _Index(data, ref at, paletteCount);
        var second = _Index(data, ref at, paletteCount);
        var destination = _Take(group, ref position, command - terminator);
        for (var i = 0; i < destination.Length; ++i)
          destination[i] = (i & 1) == 0 ? first : second;
      }
    }
  }

  private static Span<byte> _Take(Span<byte> group, ref int position, int count) {
    if (count > group.Length - position)
      throw new InvalidDataException("CA2 command exceeds its 80x200 group.");
    var result = group.Slice(position, count);
    position += count;
    return result;
  }

  private static byte _Byte(ReadOnlySpan<byte> data, ref int at) {
    if (at >= data.Length)
      throw new InvalidDataException("CA2 group or command is truncated.");
    return data[at++];
  }

  private static byte _Index(ReadOnlySpan<byte> data, ref int at, int paletteCount) {
    var value = _Byte(data, ref at);
    if (value >= paletteCount)
      throw new InvalidDataException("CA2 picture refers to a missing palette entry.");
    return value;
  }
}
