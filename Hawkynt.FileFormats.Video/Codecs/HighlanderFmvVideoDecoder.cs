using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the nine independent 4x4 paint commands of Highlander FMV after two history expansion passes.</summary>
/// <remarks>Wire behavior and the fixed six-bit RGB palette were derived from the specification in
/// Formats/HighlanderFmv/SPEC.md, including the historical NihAV revision ff6a914f. No implementation
/// code is ported; the palette is format-defined numerical data.</remarks>
public sealed class HighlanderFmvVideoDecoder : IVideoCodecDecoder<HighlanderFmvVideoDecoder> {
  private const int _WIDTH = 320;
  private const int _HEIGHT = 240;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("HLFM");
  private static readonly byte[] _Palette = _CreatePalette();

  private HighlanderFmvVideoDecoder() { }

  public static string CodecName => "Highlander FMV Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static HighlanderFmvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException("Highlander FMV pictures must be 320x240 HLFM.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var payload = packet.Data.Span;
    if (payload.Length <= 4)
      throw new InvalidDataException("Highlander FMV picture has no compressed data.");

    var compressedLength = BinaryPrimitives.ReadUInt32LittleEndian(payload);
    if (compressedLength == 0 || compressedLength > payload.Length - 4)
      throw new InvalidDataException("Highlander FMV picture's compression size exceeds its packet or is empty.");

    // Fixed limits from the format: at most one byte per pixel after the first expansion,
    // and one command plus sixteen pixels per 4x4 block after the second expansion.
    var intermediate = new byte[_PIXELS];
    var commands = new byte[_PIXELS / 16 * 17];
    var history = new byte[32768];
    var intermediateLength = _Expand(payload.Slice(4, (int)compressedLength), intermediate, history);
    history.AsSpan().Clear();
    var commandLength = _Expand(intermediate.AsSpan(0, intermediateLength), commands, history);
    var pixels = new byte[_PIXELS];
    _Paint(commands.AsSpan(0, commandLength), pixels);

    frame = new() {
      Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = (byte[])_Palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static int _Expand(ReadOnlySpan<byte> encoded, Span<byte> decoded, Span<byte> history) {
    var context = 0;
    var read = 0;
    var written = 0;
    while (read < encoded.Length) {
      var flags = encoded[read++];
      for (var mask = 1; mask < 256; mask <<= 1) {
        var slot = ((context & 0xff00) >> 1) ^ (context & 0xff);
        if ((flags & mask) == 0) {
          if (read == encoded.Length)
            return written; // final partial control octet
          history[slot] = encoded[read++];
        }

        if (written == decoded.Length)
          throw new InvalidDataException("Highlander FMV history expansion exceeds its picture limit.");
        var value = history[slot];
        decoded[written++] = value;
        context = ((context & 0xff) << 8) | value;
      }
    }

    return written;
  }

  private static void _Paint(ReadOnlySpan<byte> commands, Span<byte> pixels) {
    var cursor = 0;
    for (var block = 0; block < _PIXELS / 16; ++block) {
      if (cursor >= commands.Length)
        throw new InvalidDataException("Highlander FMV picture ends before all blocks are painted.");
      var mode = commands[cursor++];
      var count = mode switch {
        0 => 1,
        >= 1 and <= 5 => 2,
        6 => 5,
        7 => 8,
        8 => 16,
        _ => throw new InvalidDataException($"Unknown Highlander FMV paint command {mode}."),
      };
      if (count > commands.Length - cursor)
        throw new InvalidDataException("Truncated Highlander FMV block color values.");

      var pattern = _Pattern(mode);
      var colors = commands.Slice(cursor, count);
      cursor += count;
      var origin = block / (_WIDTH / 4) * 4 * _WIDTH + block % (_WIDTH / 4) * 4;
      for (var y = 0; y < 4; ++y)
        for (var x = 0; x < 4; ++x)
          pixels[origin + y * _WIDTH + x] = colors[pattern[y * 4 + x]];
    }
  }

  // Row-major indexes into the command's following color values, specified in SPEC.md.
  private static ReadOnlySpan<byte> _Pattern(int mode) => mode switch {
    0 => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
    1 => [0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0],
    2 => [0, 1, 0, 1, 1, 1, 1, 1, 0, 1, 0, 1, 1, 1, 1, 1],
    3 => [0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0],
    4 => [0, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 1],
    5 => [1, 1, 1, 1, 0, 1, 0, 1, 1, 1, 1, 1, 0, 1, 0, 1],
    6 => [0, 1, 0, 2, 1, 3, 1, 4, 0, 1, 0, 2, 2, 4, 2, 4],
    7 => [0, 1, 2, 3, 1, 0, 3, 2, 4, 5, 6, 7, 5, 4, 7, 6],
    8 => [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15],
    _ => throw new ArgumentOutOfRangeException(nameof(mode)),
  };

  private static byte[] _CreatePalette() {
    // The game's fixed palette, not a program-generated approximation. Source: historical
    // NihAV ff6a914f, DEFAULT_PAL, 256 RGB triples of six-bit components.
    var components = Convert.FromHexString(
      "0000000000200020000020202000002000202020003030303037303C3229010101020202030303040404050505070707" +
      "0808080A0A0A1515151313131010100E0E0E20202000002000200000202020000020002020200000000C000019000026" +
      "000033000C00000C0C000C19000C26000C33000C3F00190000190C00191900192600193300193F00260000260C002619" +
      "00262600263300263F00330000330C00331900332600333300333F003F19003F26003F330C00000C000C0C00190C0026" +
      "0C00330C003F0C0C000C0C0C0C0C190C0C260C0C330C0C3F0C19000C190C0C19190C19260C19330C193F0C26000C260C" +
      "0C26190C26260C26330C263F0C33000C330C0C33190C33260C33330C333F0C3F0C0C3F190C3F260C3F330C3F3F190000" +
      "19000C19001919002619003319003F190C00190C0C190C19190C26190C33190C3F19190019190C191919191926191933" +
      "19260019260C19261919262619263319263F19330019330C19332619333319333F193F00193F0C193F26193F3333003F" +
      "3F0033262600260C26260026260033260000260C0C260019260C3326003F26190026190C260C19261926261933260C3F" +
      "26260C26261926262626263326263F26330026330C19331926332626333326333F263F00263F0C263319263F26263F33" +
      "263F3F33000026000C330019330026330033260C00330C0C330C19330C26330C33330C3F33190033190C261919331926" +
      "33193326193F33260033260C33261933262633263333263F33330033330C33331933332633333333333F333F00333F0C" +
      "263F19333F26333F33333F3F33000C3F00193F0026330C003F0C0C3F0C193F0C263F0C333F0C3F3F19003F190C331919" +
      "3F19263F193333193F3F26003F260C3F26193F26263F26333F263F3F33003F330C3F33193F33263F33333F333F3F3F0C" +
      "333F193F3F263F3F3319193F193F19193F3F3F19193F193F3F3F193030301717171D1D1D2121212525253232322C2C2C" +
      "3535353737373838383A3A3A3C3C3C3E3E3E3C3E3F29282820202000003F003F00003F3F3F00003F003F3F3F003F3F3F");
    for (var i = 0; i < components.Length; ++i)
      components[i] = ChannelScaling.Expand6(components[i]);
    return components;
  }
}
