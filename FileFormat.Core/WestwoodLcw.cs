using System;
using System.IO;

namespace FileFormat.Core;

/// <summary>
/// Westwood's LCW ("format80") byte-stream compression, used by VQA codebooks, palettes and pointer
/// tables and by the frames of C&amp;C and Red Alert SHP sprites.
/// </summary>
/// <remarks>
/// The original algorithm has five commands: literal copy, short relative copy, long absolute copy,
/// fill and very-long absolute copy. HiColor VQA changes only the two absolute-copy commands: their
/// positions become distances backwards from the current output position. Both forms are kept here so
/// the video codec does not need a second decompressor for that one semantic difference.
/// <para/>
/// <see cref="CompressLiterals"/> emits only the format's literal command, the smallest deterministic
/// writer for a VQA syntax that requires a format80 envelope (notably VPTZ). <see cref="Compress"/>
/// uses fills and back-references as well, for payloads where the size matters.
/// </remarks>
public static class WestwoodLcw {

  private const byte _ENVELOPE_1 = 0xFE;
  private const byte _ENVELOPE_2 = 0xFF;
  private const int _MAX_LITERAL = 0x3F;

  /// <summary>Decompresses into an exactly sized, initially zero-filled buffer.</summary>
  public static byte[] Decompress(ReadOnlySpan<byte> source, int outputLength) {
    var output = new byte[outputLength];
    _Run(source, output, outputLength, relativeLongReferences: false);
    return output;
  }

  /// <summary>Decompresses a normal format80 stream whose output size is not known beforehand.</summary>
  public static byte[] Decompress(ReadOnlySpan<byte> source)
    => _DecompressVariable(source, relativeLongReferences: false);

  /// <summary>
  /// Decompresses HiColor VQA's modified format80 form, where command 3 and command 5 positions are
  /// backward distances from the current output pointer instead of absolute destination positions.
  /// </summary>
  public static byte[] DecompressRelative(ReadOnlySpan<byte> source)
    => _DecompressVariable(source, relativeLongReferences: true);

  /// <summary>
  /// Produces a valid normal format80 stream using literal runs only. The final <c>0x80</c> is the
  /// documented zero-length literal/end marker.
  /// </summary>
  public static byte[] CompressLiterals(ReadOnlySpan<byte> source) {
    using var output = new MemoryStream(source.Length + source.Length / _MAX_LITERAL + 2);
    var at = 0;
    while (at < source.Length) {
      var count = Math.Min(_MAX_LITERAL, source.Length - at);
      output.WriteByte((byte)(0x80 | count));
      output.Write(source.Slice(at, count));
      at += count;
    }

    output.WriteByte(0x80);
    return output.ToArray();
  }

  /// <summary>
  /// Produces a normal format80 stream with fills, short relative copies, absolute copies and
  /// literal runs, ended by <c>0x80</c>, for any decoder of the absolute form.
  /// </summary>
  /// <remarks>
  /// Greedy: at every position the longest earlier match found along a three-byte hash chain is
  /// taken when it is at least three bytes long, and a run of one byte becomes a fill when that is
  /// longer still. Absolute positions are sixteen bits, so a match beginning past 65535 bytes is
  /// only usable as a short relative copy.
  /// </remarks>
  public static byte[] Compress(ReadOnlySpan<byte> source) {
    using var output = new MemoryStream(source.Length / 2 + 16);
    var head = new int[1 << _HASH_BITS];
    Array.Fill(head, -1);
    var chain = new int[source.Length];
    var literalStart = 0;
    var at = 0;
    while (at < source.Length) {
      var run = _RunLength(source, at);
      var (length, from) = _LongestMatch(source, at, head, chain);
      if (run >= _MIN_FILL && run >= length) {
        _WriteLiterals(output, source[literalStart..at]);
        output.WriteByte(_ENVELOPE_1);
        output.WriteByte((byte)run);
        output.WriteByte((byte)(run >> 8));
        output.WriteByte(source[at]);
        _Insert(source, at, run, head, chain);
        at += run;
        literalStart = at;
      } else if (length >= _MIN_MATCH) {
        _WriteLiterals(output, source[literalStart..at]);
        _WriteCopy(output, at, from, length);
        _Insert(source, at, length, head, chain);
        at += length;
        literalStart = at;
      } else {
        _Insert(source, at, 1, head, chain);
        ++at;
      }
    }

    _WriteLiterals(output, source[literalStart..]);
    output.WriteByte(0x80);
    return output.ToArray();
  }

  private const int _HASH_BITS = 16;
  private const int _MIN_MATCH = 3;
  private const int _MIN_FILL = 5;
  private const int _MAX_CHAIN = 64;
  private const int _MAX_WORD = 0xFFFF;
  private const int _MAX_SHORT_COPY = 10;
  private const int _MAX_SHORT_DISTANCE = 0xFFF;
  private const int _MAX_MEDIUM_COPY = 64;

  private static int _Hash(ReadOnlySpan<byte> source, int at)
    => (source[at] << 8 ^ source[at + 1] << 4 ^ source[at + 2]) & ((1 << _HASH_BITS) - 1);

  private static int _RunLength(ReadOnlySpan<byte> source, int at) {
    var limit = Math.Min(source.Length, at + _MAX_WORD);
    var end = at + 1;
    while (end < limit && source[end] == source[at])
      ++end;

    return end - at;
  }

  private static (int Length, int From) _LongestMatch(ReadOnlySpan<byte> source, int at, int[] head, int[] chain) {
    if (source.Length - at < _MIN_MATCH)
      return (0, 0);

    var best = 0;
    var bestFrom = 0;
    var limit = Math.Min(source.Length - at, _MAX_WORD);
    var candidate = head[_Hash(source, at)];
    for (var steps = 0; candidate >= 0 && steps < _MAX_CHAIN; ++steps, candidate = chain[candidate]) {
      var distance = at - candidate;
      var cap = candidate <= _MAX_WORD ? limit : distance <= _MAX_SHORT_DISTANCE ? Math.Min(limit, _MAX_SHORT_COPY) : 0;
      var length = 0;
      while (length < cap && source[candidate + length] == source[at + length])
        ++length;

      if (length > best) {
        best = length;
        bestFrom = candidate;
        if (length == limit)
          break;
      }
    }

    return (best, bestFrom);
  }

  private static void _Insert(ReadOnlySpan<byte> source, int at, int count, int[] head, int[] chain) {
    var end = Math.Min(at + count, source.Length - _MIN_MATCH + 1);
    for (var i = at; i < end; ++i) {
      var hash = _Hash(source, i);
      chain[i] = head[hash];
      head[hash] = i;
    }
  }

  private static void _WriteCopy(Stream output, int at, int from, int length) {
    var distance = at - from;
    if (length <= _MAX_SHORT_COPY && distance <= _MAX_SHORT_DISTANCE) {
      output.WriteByte((byte)((length - 3) << 4 | distance >> 8));
      output.WriteByte((byte)distance);
    } else if (length <= _MAX_MEDIUM_COPY) {
      output.WriteByte((byte)(0xC0 | (length - 3)));
      output.WriteByte((byte)from);
      output.WriteByte((byte)(from >> 8));
    } else {
      output.WriteByte(_ENVELOPE_2);
      output.WriteByte((byte)length);
      output.WriteByte((byte)(length >> 8));
      output.WriteByte((byte)from);
      output.WriteByte((byte)(from >> 8));
    }
  }

  private static void _WriteLiterals(Stream output, ReadOnlySpan<byte> literals) {
    while (literals.Length > 0) {
      var count = Math.Min(_MAX_LITERAL, literals.Length);
      output.WriteByte((byte)(0x80 | count));
      output.Write(literals[..count]);
      literals = literals[count..];
    }
  }

  private static byte[] _DecompressVariable(ReadOnlySpan<byte> source, bool relativeLongReferences) {
    var buffer = new byte[1 << 20];
    while (true) {
      var written = _TryRun(source, buffer, relativeLongReferences);
      if (written >= 0)
        return buffer[..written];

      buffer = new byte[checked(buffer.Length * 2)];
    }
  }

  private static void _Run(ReadOnlySpan<byte> source, byte[] output, int outputLength, bool relativeLongReferences) {
    var written = _TryRun(source, output, relativeLongReferences);
    if (written < 0)
      throw new InvalidDataException(
        $"A format80 stream needs more than the {outputLength} bytes its destination was sized for.");
  }

  /// <summary>Returns bytes written, or -1 when the supplied output buffer is too small.</summary>
  private static int _TryRun(ReadOnlySpan<byte> source, byte[] output, bool relativeLongReferences) {
    var readPos = 0;
    var writePos = 0;
    var sourceLength = source.Length;
    var outputLength = output.Length;

    while (readPos < sourceLength) {
      var command = source[readPos];

      if (command == 0x80)
        break;

      int count;
      if ((command & 0x80) == 0) {
        if (readPos + 1 >= sourceLength)
          throw new InvalidDataException("A format80 stream ends mid-way through a short back-reference command.");

        count = ((command >> 4) & 0x07) + 3;
        var distance = ((command & 0x0F) << 8) | source[readPos + 1];
        readPos += 2;

        if (writePos + count > outputLength)
          return -1;

        var from = writePos - distance;
        if (from < 0)
          throw new InvalidDataException("A format80 short back-reference points before the start of the output.");

        for (var i = 0; i < count; ++i)
          output[writePos + i] = output[from + i];
        writePos += count;
      } else if ((command & 0xC0) == 0x80) {
        count = command & 0x3F;
        ++readPos;

        if (readPos + count > sourceLength)
          throw new InvalidDataException("A format80 stream ends mid-way through a literal run.");
        if (writePos + count > outputLength)
          return -1;

        source.Slice(readPos, count).CopyTo(output.AsSpan(writePos, count));
        readPos += count;
        writePos += count;
      } else if (command == _ENVELOPE_1) {
        if (readPos + 3 >= sourceLength)
          throw new InvalidDataException("A format80 stream ends mid-way through a fill command.");

        count = source[readPos + 1] | (source[readPos + 2] << 8);
        var value = source[readPos + 3];
        readPos += 4;

        if (writePos + count > outputLength)
          return -1;

        output.AsSpan(writePos, count).Fill(value);
        writePos += count;
      } else if (command == _ENVELOPE_2) {
        if (readPos + 4 >= sourceLength)
          throw new InvalidDataException("A format80 stream ends mid-way through a long back-reference command.");

        count = source[readPos + 1] | (source[readPos + 2] << 8);
        var encodedPosition = source[readPos + 3] | (source[readPos + 4] << 8);
        readPos += 5;

        if (writePos + count > outputLength)
          return -1;

        var from = relativeLongReferences ? writePos - encodedPosition : encodedPosition;
        _ValidateLongCopy(from, count, writePos, outputLength, relativeLongReferences);
        for (var i = 0; i < count; ++i)
          output[writePos + i] = output[from + i];
        writePos += count;
      } else {
        if (readPos + 2 >= sourceLength)
          throw new InvalidDataException("A format80 stream ends mid-way through a long back-reference command.");

        count = (command & 0x3F) + 3;
        var encodedPosition = source[readPos + 1] | (source[readPos + 2] << 8);
        readPos += 3;

        if (writePos + count > outputLength)
          return -1;

        var from = relativeLongReferences ? writePos - encodedPosition : encodedPosition;
        _ValidateLongCopy(from, count, writePos, outputLength, relativeLongReferences);
        for (var i = 0; i < count; ++i)
          output[writePos + i] = output[from + i];
        writePos += count;
      }
    }

    return writePos;
  }

  private static void _ValidateLongCopy(int from, int count, int writePos, int outputLength, bool relative) {
    if (from < 0 || from + count > outputLength || relative && from >= writePos)
      throw new InvalidDataException(
        relative
          ? "A modified format80 back-reference points outside data already produced."
          : "A format80 long back-reference points past the destination buffer.");
  }
}
