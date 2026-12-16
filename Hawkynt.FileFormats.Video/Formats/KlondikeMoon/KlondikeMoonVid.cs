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

  /// <summary>Expands one complete update's pixel indices, without interpreting its image offset.</summary>
  /// <remarks>The caller determines the destination position. On malformed input the destination may contain partial output.</remarks>
  /// <exception cref="InvalidDataException">The chunk is malformed or its pixel count exceeds the destination or picture size.</exception>
  public static int DecodeUpdatePixels(ReadOnlySpan<byte> update, Span<byte> destination) {
    if (update.Length < 2)
      throw _Truncated(0);

    var at = 2;
    var written = 0;
    while (_ReadToken(update, ref at, 0, out var value, out var count)) {
      if (count > Math.Min(destination.Length, Width * Height) - written)
        throw new InvalidDataException("Klondike Moon VID update exceeds its available pixel range.");

      destination.Slice(written, count).Fill(value);
      written += count;
    }

    if (at != update.Length)
      throw new InvalidDataException("Klondike Moon VID update has trailing bytes after its terminator.");

    return written;
  }

  private static int _EndOfUpdate(ReadOnlySpan<byte> vid, int start) {
    if (vid.Length - start < 2)
      throw _Truncated(start);

    var at = start + 2;
    while (_ReadToken(vid, ref at, start, out _, out _)) { }

    return at;
  }

  private static bool _ReadToken(ReadOnlySpan<byte> data, ref int at, int start, out byte value, out int count) {
    if (at == data.Length)
      throw _Truncated(start);

    value = data[at++];
    count = 1;
    if (value != 0xFF)
      return true;

    if (at == data.Length)
      throw _Truncated(start);

    value = data[at++];
    if (value == 0xFF) {
      count = 0;
      return false;
    }

    if (at == data.Length)
      throw _Truncated(start);

    count = data[at++];
    return true;
  }

  private static InvalidDataException _Truncated(int start)
    => new($"Klondike Moon VID update at byte {start} is truncated.");
}
