using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented palettised Infogrames MUX modes 0, 1, 2, 3, 4 and 6.</summary>
/// <remarks>Mode 8 is unsupported. The picture is a persistent canvas that each picture command
/// paints from its output start to the last pixel, as na_game_tool renders it; that tool agrees
/// with this decoder on the Chaos Control movies.</remarks>
public sealed class MuxVideoDecoder : IVideoCodecDecoder<MuxVideoDecoder> {

  private const int _MAX_PIXELS = 16_777_216;
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _palette = new byte[768];
  private byte[]? _picture;
  private bool _hasPalette;

  public static string CodecName => "Infogrames MUX Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MUX "));
  }

  public static MuxVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Infogrames MUX video.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new InvalidDataException("MUX picture dimensions exceed the supported pixel limit.");
    return new(stream.Width, stream.Height);
  }

  private MuxVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = default!;
    var command = packet.Data.Span;
    if (command.Length < 6 || BinaryPrimitives.ReadUInt32LittleEndian(command[2..]) != command.Length - 6)
      throw new InvalidDataException("MUX video packet is not a complete native command.");
    var payload = command[6..];
    switch (command[0]) {
      case 0x65 or 0x70:
        if (payload.Length != this._palette.Length)
          throw new InvalidDataException("MUX palette must contain 256 RGB triples.");
        payload.CopyTo(this._palette);
        this._hasPalette = true;
        return false;
      case 0x64 or 0x6F:
        this._DecodePicture(payload);
        return false;
      case 0x05:
        if (payload.Length != 2)
          throw new InvalidDataException("MUX sync payload must contain two bytes.");
        if (this._picture == null || !this._hasPalette)
          throw new InvalidDataException("MUX sync precedes its first picture or palette.");
        frame = new() {
          Width = this._width,
          Height = this._height,
          Format = PixelFormat.Indexed8,
          PixelData = (byte[])this._picture.Clone(),
          Palette = (byte[])this._palette.Clone(),
          PaletteCount = 256,
        };
        return true;
      case 0x04:
        return false;
      default:
        throw new NotSupportedException($"Unsupported MUX video command 0x{command[0]:X2}.");
    }
  }

  private void _DecodePicture(ReadOnlySpan<byte> payload) {
    if (payload.Length < 13)
      throw new InvalidDataException("Truncated MUX picture header.");
    var mode = payload[0];
    if (mode is not (0 or 1 or 2 or 3 or 4 or 6))
      throw new NotSupportedException($"MUX picture coding mode {mode} is not supported.");
    var pixelCount = this._width * this._height;
    var start = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
    if (start > pixelCount)
      throw new InvalidDataException("MUX picture output start lies outside the picture.");
    var predicted = (mode & 2) != 0;
    if (predicted && this._picture == null)
      throw new InvalidDataException("MUX inter picture has no reference picture.");
    // An output start at the end of the picture changes nothing.
    if (start == pixelCount) {
      this._picture ??= new byte[pixelCount];
      return;
    }

    var controlLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[5..]);
    var colourLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[9..]);
    if (controlLength > 2L * pixelCount + 4 || colourLength > pixelCount)
      throw new InvalidDataException("MUX picture declares oversized control or colour buffers.");
    var controls = (int)controlLength;
    var colours = (int)colourLength;
    var input = payload[13..];
    // The canvas persists: an intra picture paints every pixel from its start on, and pixels
    // before a nonzero start keep the previous picture.
    var picture = this._picture != null ? (byte[])this._picture.Clone() : new byte[pixelCount];

    switch (mode & ~2) {
      case 0:
        if (input.Length != controls + colours)
          throw new InvalidDataException("MUX uncompressed picture buffers do not match their declared lengths.");
        _Render(input[..controls], input[controls..], picture, (int)start, predicted);
        break;
      case 1:
        // The control stream is whatever follows the packed colours; the original movies'
        // declared control length does not describe it, and na_game_tool ignores it too.
        var unpackedColours = new byte[colours];
        var consumed = _ExpandColours(input, unpackedColours);
        _Render(input[consumed..], unpackedColours, picture, (int)start, predicted);
        break;
      case 4:
        var expanded = new byte[controls + colours];
        _ExpandCombined(input, expanded);
        _Render(expanded.AsSpan(0, controls), expanded.AsSpan(controls), picture, (int)start, predicted);
        break;
    }

    this._picture = picture;
  }

  private static int _ExpandColours(ReadOnlySpan<byte> input, Span<byte> output) {
    var source = new _PackedInput(input);
    var position = 0;
    while (position < output.Length) {
      var token = unchecked((sbyte)source.Byte());
      if (token >= 0)
        output[position++] = (byte)token;
      else
        _Repeat(output, ref position, -token, 2 + source.Nibble());
    }
    return source.Consumed;
  }

  private static void _ExpandCombined(ReadOnlySpan<byte> input, Span<byte> output) {
    var source = new _PackedInput(input, markedWords: true);
    var position = 0;
    while (position < output.Length) {
      if (source.Bit()) {
        var length = 1 + source.Nibble();
        if (length > output.Length - position)
          throw new InvalidDataException("MUX literal compression run exceeds its output buffer.");
        for (var i = 0; i < length; ++i)
          output[position++] = source.Byte();
      } else {
        var distance = source.Byte();
        _Repeat(output, ref position, distance, 2 + source.Nibble());
      }
    }
  }

  private static void _Repeat(Span<byte> output, ref int position, int distance, int length) {
    if (distance <= 0 || distance > position || length > output.Length - position)
      throw new InvalidDataException("MUX compression back-reference lies outside its output buffer.");
    var end = position + length;
    while (position < end) {
      output[position] = output[position - distance];
      ++position;
    }
  }

  // Paints runs from the output start until the last pixel. An inter skip may be zero or reach
  // past the end, which ends the picture.
  private static void _Render(ReadOnlySpan<byte> control, ReadOnlySpan<byte> colours, Span<byte> picture, int start, bool predicted) {
    var source = new _PackedInput(control);
    var cursor = start;
    var colour = 0;
    while (cursor < picture.Length) {
      // The prefix is determined by the number of consecutive one bits.
      var prefix = 0;
      var limit = predicted ? 5 : 4;
      while (prefix < limit && source.Bit())
        ++prefix;

      if (prefix == 5) {
        cursor += source.Byte();
        continue;
      }
      var length = prefix switch {
        0 => 1,
        1 => _LongRun(ref source),
        _ => prefix,
      };
      if (length > picture.Length - cursor)
        throw new InvalidDataException("MUX picture run reaches outside the picture.");
      if (colour >= colours.Length)
        throw new InvalidDataException("MUX picture runs out of colours.");
      picture.Slice(cursor, length).Fill(colours[colour++]);
      cursor += length;
    }
  }

  private static int _LongRun(ref _PackedInput source) {
    var nibble = source.Nibble();
    return nibble == 0 ? 20 + source.Byte() : 4 + nibble;
  }

  /// <summary>Interleaved byte, nibble and little-endian word input; each packed field has its own cursor state.</summary>
  private ref struct _PackedInput(ReadOnlySpan<byte> input, bool markedWords = false) {
    private readonly ReadOnlySpan<byte> _input = input;
    private int _position;
    private uint _word;
    private int _bits;
    private int _lowNibble = -1;

    public readonly int Consumed => this._position;

    public byte Byte() {
      if (this._position >= this._input.Length)
        throw new InvalidDataException("Truncated MUX compressed data.");
      return this._input[this._position++];
    }

    public int Nibble() {
      if (this._lowNibble >= 0) {
        var value = this._lowNibble;
        this._lowNibble = -1;
        return value;
      }
      var pair = this.Byte();
      this._lowNibble = pair & 15;
      return pair >> 4;
    }

    public bool Bit() {
      if (this._bits == 0) {
        if (this._input.Length - this._position < 4)
          throw new InvalidDataException("Truncated MUX control word.");
        this._word = BinaryPrimitives.ReadUInt32LittleEndian(this._input[this._position..]);
        this._position += 4;
        this._bits = markedWords ? 31 - BitOperations.TrailingZeroCount(this._word) : 32;
        if (this._bits <= 0)
          throw new InvalidDataException("MUX compression word contains no command bits.");
      }
      var bit = (this._word & 0x80000000) != 0;
      this._word <<= 1;
      --this._bits;
      return bit;
    }
  }
}
