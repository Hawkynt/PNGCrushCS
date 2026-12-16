using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.KlondikeMoon;

/// <summary>Structural access to a Klondike Moon FMV triplet, without interpreting its playback sequence.</summary>
/// <remarks>
/// Update chunks are not necessarily frames. SEQ and SFX are retained as opaque companion bytes.
/// Until their semantics are established this is not a registered video container.
/// </remarks>
public sealed class KlondikeMoonVid {

  public const int Width = 320;
  public const int Height = 200;

  private const int _PALETTE_SIZE = 256 * 3;
  private const int _INITIAL_SIZE = _PALETTE_SIZE + Width * Height;

  private readonly ReadOnlyMemory<byte> _vid;

  private KlondikeMoonVid(ReadOnlyMemory<byte> vid, ReadOnlyMemory<byte> sequence, ReadOnlyMemory<byte> sound) {
    if (vid.Length < _INITIAL_SIZE)
      throw new InvalidDataException("Klondike Moon VID is missing its initial palette or indexed picture.");

    this._vid = vid;
    this.Sequence = sequence;
    this.Sound = sound;
  }

  /// <summary>The palette bytes exactly as stored, without component scaling.</summary>
  public ReadOnlyMemory<byte> InitialPalette => this._vid[.._PALETTE_SIZE];

  /// <summary>The uncompressed 320 by 200 initial picture's palette indices.</summary>
  public ReadOnlyMemory<byte> InitialIndices => this._vid[_PALETTE_SIZE.._INITIAL_SIZE];

  /// <summary>The companion SEQ bytes, without interpreting the playback commands.</summary>
  public ReadOnlyMemory<byte> Sequence { get; }

  /// <summary>The companion SFX bytes, without interpreting the audio format or timing.</summary>
  public ReadOnlyMemory<byte> Sound { get; }

  /// <summary>Opens the explicitly supplied triplet. The caller must not modify the arrays afterwards.</summary>
  public static KlondikeMoonVid FromBytes(byte[] vid, byte[] sequence, byte[] sound) {
    ArgumentNullException.ThrowIfNull(vid);
    ArgumentNullException.ThrowIfNull(sequence);
    ArgumentNullException.ThrowIfNull(sound);

    return new(vid, sequence, sound);
  }

  /// <summary>Opens the three explicitly selected files.</summary>
  public static KlondikeMoonVid FromFiles(FileInfo vid, FileInfo sequence, FileInfo sound) {
    ArgumentNullException.ThrowIfNull(vid);
    ArgumentNullException.ThrowIfNull(sequence);
    ArgumentNullException.ThrowIfNull(sound);

    return FromBytes(File.ReadAllBytes(vid.FullName), File.ReadAllBytes(sequence.FullName), File.ReadAllBytes(sound.FullName));
  }

  /// <summary>Walks complete encoded update chunks in file order, including their offsets and terminators.</summary>
  /// <exception cref="InvalidDataException">The next chunk is truncated.</exception>
  public IEnumerable<ReadOnlyMemory<byte>> ReadUpdates() {
    var at = _INITIAL_SIZE;
    while (at < this._vid.Length) {
      var end = _EndOfUpdate(this._vid.Span, at);
      yield return this._vid[at..end];
      at = end;
    }
  }

  private static int _EndOfUpdate(ReadOnlySpan<byte> vid, int start) {
    if (vid.Length - start < 2)
      throw _Truncated(start);

    var at = start + 2;
    while (at < vid.Length) {
      if (vid[at++] != 0xFF)
        continue;

      if (at == vid.Length)
        throw _Truncated(start);
      if (vid[at++] == 0xFF)
        return at;

      if (at == vid.Length)
        throw _Truncated(start);
      ++at; // The repeat count is part of the token, even when it is FF.
    }

    throw _Truncated(start);
  }

  private static InvalidDataException _Truncated(int start)
    => new($"Klondike Moon VID update at byte {start} is truncated.");
}
