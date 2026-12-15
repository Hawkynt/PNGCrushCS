using System;
using System.IO;

namespace FileFormat.MaelstromAnm;

/// <summary>
/// The documented indexed-picture commands of Maelstrom ANM, independent of its container framing.
/// See maelstrom-anm-format.md for the evidence and the unresolved parts of the format.
/// </summary>
internal static class MaelstromAnmPayload {

  internal static bool MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && header[..4].SequenceEqual("ANIM"u8) && header.Slice(8, 4).SequenceEqual("BPIC"u8);

  /// <summary>Expands isolated BPIC picture data into an exactly sized index span.</summary>
  internal static void DecodeIntra(byte mode, ReadOnlySpan<byte> source, Span<byte> picture) {
    switch (mode) {
      case 0:
        if (source.Length != picture.Length)
          throw new InvalidDataException("Maelstrom ANM raw BPIC data does not match the picture size.");
        source.CopyTo(picture);
        return;
      case 1:
        break;
      default:
        throw new NotSupportedException($"Maelstrom ANM BPIC coding mode {mode} is unsupported.");
    }

    var written = 0;
    while (!source.IsEmpty) {
      var command = _ReadByte(ref source);
      var literal = command < 128;
      var count = literal ? command + 1 : 257 - command;
      if (count > picture.Length - written)
        throw new InvalidDataException("Maelstrom ANM BPIC command exceeds the picture size.");

      var destination = picture.Slice(written, count);
      if (literal)
        _Take(ref source, count).CopyTo(destination);
      else
        destination.Fill(_ReadByte(ref source));
      written += count;
    }

    if (written != picture.Length)
      throw new InvalidDataException("Maelstrom ANM BPIC data ends before the picture is complete.");
  }

  /// <summary>Applies isolated DFRM commands to the previous picture in row-major index order.</summary>
  /// <remarks>The caller must discard partially updated output if an exception is raised.</remarks>
  internal static void ApplyDelta(ReadOnlySpan<byte> source, int width, int height, Span<byte> picture) {
    if (width <= 0 || height <= 0 || (long)width * height != picture.Length)
      throw new InvalidDataException("Maelstrom ANM DFRM dimensions do not match the picture size.");

    for (var column = 0; column < width; ++column) {
      var commands = _ReadByte(ref source);
      var row = 0;
      for (var i = 0; i < commands; ++i) {
        var command = _ReadByte(ref source);
        var count = command switch {
          0 => _ReadByte(ref source),
          < 128 => command,
          _ => 256 - command,
        };
        if (count == 0 || count > height - row)
          throw new InvalidDataException("Maelstrom ANM DFRM command has an invalid column run length.");

        if (command == 0) {
          var index = _ReadByte(ref source);
          for (var j = 0; j < count; ++j)
            picture[(row + j) * width + column] = index;
        } else if (command >= 128) {
          var indices = _Take(ref source, count);
          for (var j = 0; j < count; ++j)
            picture[(row + j) * width + column] = indices[j];
        }
        row += count;
      }
    }

    if (!source.IsEmpty)
      throw new InvalidDataException("Maelstrom ANM DFRM data remains after the final column.");
  }

  private static byte _ReadByte(ref ReadOnlySpan<byte> source) {
    if (source.IsEmpty)
      throw new InvalidDataException("Maelstrom ANM picture data ends inside a command.");
    var value = source[0];
    source = source[1..];
    return value;
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> source, int count) {
    if (count > source.Length)
      throw new InvalidDataException("Maelstrom ANM picture data ends inside a literal command.");
    var result = source[..count];
    source = source[count..];
    return result;
  }
}
