using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Cup;

/// <summary>A numbered mono unsigned 8-bit PCM sound effect from a CUP bank.</summary>
/// <param name="Number">One-based sound number referenced by playback commands.</param>
/// <param name="SampleRate">Native sample rate in Hz.</param>
/// <param name="Samples">Unsigned PCM bytes in source order.</param>
public sealed record CupSoundEffect(int Number, int SampleRate, ReadOnlyMemory<byte> Samples) {

  internal static IEnumerable<CupSoundEffect> Read(ReadOnlyMemory<byte> bank) {
    if (bank.IsEmpty)
      yield break;
    var wrap = _Child(bank, "SFXB"u8, out _);
    var offsetsAndSounds = _Child(wrap, "WRAP"u8, out _);
    var offsets = _Child(offsetsAndSounds, "OFFS"u8, out _);
    if ((offsets.Length & 3) != 0)
      throw new InvalidDataException("CUP OFFS is not a sequence of 32-bit offsets.");

    for (var i = 0; i < offsets.Length / 4; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(offsets.Span[(i * 4)..]);
      if (offset < offsets.Length + 8 || offset > offsetsAndSounds.Length - 8)
        throw new InvalidDataException("CUP OFFS points outside the sound bank.");
      var sound = _Child(offsetsAndSounds[(int)offset..], "DATA"u8, out _);
      if (sound.Length < 4 || !sound.Span[..4].SequenceEqual("TALK"u8)) {
        yield return new(i + 1, 11025, sound);
        continue;
      }

      var talk = _Child(sound, "TALK"u8, out var trailing);
      if (!trailing.IsEmpty)
        throw new InvalidDataException("Unexpected bytes after CUP TALK.");
      var header = _Child(talk, "HSHD"u8, out var rest);
      if (header.Length != 16)
        throw new InvalidDataException("Invalid CUP HSHD length.");
      var rate = BinaryPrimitives.ReadUInt16LittleEndian(header.Span[6..]);
      if (rate == 0)
        throw new InvalidDataException("CUP TALK has a zero sample rate.");
      var samples = _Child(rest, "SDAT"u8, out trailing);
      if (!trailing.IsEmpty)
        throw new InvalidDataException("Unexpected bytes after CUP SDAT.");
      yield return new(i + 1, rate, samples);
    }
  }

  private static ReadOnlyMemory<byte> _Child(ReadOnlyMemory<byte> bytes, ReadOnlySpan<byte> tag,
      out ReadOnlyMemory<byte> trailing) {
    if (bytes.Length < 8 || !bytes.Span[..4].SequenceEqual(tag))
      throw new InvalidDataException("Unexpected or truncated CUP sound-bank chunk.");
    var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.Span[4..]);
    if (length < 8 || length > bytes.Length)
      throw new InvalidDataException("Invalid CUP sound-bank chunk length.");
    trailing = bytes[(int)length..];
    return bytes.Slice(8, (int)length - 8);
  }
}
