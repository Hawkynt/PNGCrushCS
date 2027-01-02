using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.C93;

internal readonly record struct C93Pcm(int Rate, int Channels, int Bits) {

  internal int Alignment => this.Channels * (this.Bits / 8);

  internal MediaStreamInfo Describe() {
    var wave = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(wave, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(2), (ushort)this.Channels);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), (uint)this.Rate);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(8), (uint)(this.Rate * this.Alignment));
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(12), (ushort)this.Alignment);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(14), (ushort)this.Bits);
    return new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      CodecId = this.Bits == 8 ? "pcm_u8" : "pcm_s16le",
      TimeBase = new(1, this.Rate), SampleRate = this.Rate, Channels = this.Channels,
      BitsPerSample = this.Bits, CodecPrivateData = wave,
    };
  }
}

/// <summary>Reads and writes the uncompressed sound of a Creative Voice file, as every sound field of a C93 film holds one.</summary>
/// <remarks>
/// Sound, continuation, marker, text and extended blocks are read. Silence, repeat loops and
/// compressed sound are not: such a field stays the opaque file it is.
/// </remarks>
internal static class C93Voc {

  private const int _HEADER = 26;
  private const int _MAX_RATE = 1000000;
  private const int _CLOCK = 1000000;
  private const int _EXTENDED_CLOCK = 256000000;

  /// <summary>The bytes that <see cref="Wrap"/> puts around the samples, at most.</summary>
  internal const int MaxOverhead = _HEADER + 4 + 12 + 1;

  private enum BlockType : byte {
    Terminator = 0,
    Sound = 1,
    Continuation = 2,
    Marker = 4,
    Text = 5,
    Extended = 8,
    NewSound = 9,
  }

  internal static bool IsVoc(ReadOnlySpan<byte> voc)
    => voc.Length >= _HEADER && voc[..19].SequenceEqual("Creative Voice File"u8) && voc[19] == 0x1A;

  /// <summary>Reads the samples of a complete file whose sound has one format throughout.</summary>
  internal static bool TryPcm(ReadOnlyMemory<byte> file, out C93Pcm format, out ReadOnlyMemory<byte> samples) {
    format = default;
    samples = default;
    if (_Runs(file, out format) is not { } runs)
      return false;

    if (runs is [var only])
      samples = only;
    else {
      using var joined = new MemoryStream();
      foreach (var run in runs)
        joined.Write(run.Span);
      samples = joined.ToArray();
    }

    return !samples.IsEmpty && samples.Length % format.Alignment == 0;
  }

  private static List<ReadOnlyMemory<byte>>? _Runs(ReadOnlyMemory<byte> file, out C93Pcm format) {
    format = default;
    var voc = file.Span;
    if (!IsVoc(voc))
      return null;

    var at = (int)BinaryPrimitives.ReadUInt16LittleEndian(voc[20..]);
    if (at < _HEADER)
      return null;

    var runs = new List<ReadOnlyMemory<byte>>();
    C93Pcm? known = null;
    (int Rate, int Channels)? extended = null;
    while (at < voc.Length && voc[at] != (byte)BlockType.Terminator) {
      if (at > voc.Length - 4)
        return null;
      var type = (BlockType)voc[at];
      var size = voc[at + 1] | voc[at + 2] << 8 | voc[at + 3] << 16;
      at += 4;
      if (size > voc.Length - at)
        return null;
      var body = file.Slice(at, size);
      at += size;
      var bytes = body.Span;

      C93Pcm? stated = null;
      switch (type) {
        case BlockType.Extended when size == 4 && bytes[2] == 0:
          var channels = bytes[3] + 1;
          extended = (_EXTENDED_CLOCK / (channels * (65536 - BinaryPrimitives.ReadUInt16LittleEndian(bytes))), channels);
          continue;
        case BlockType.Sound when size > 2 && bytes[1] == 0:
          stated = new(extended?.Rate ?? _CLOCK / (256 - bytes[0]), extended?.Channels ?? 1, 8);
          extended = null;
          body = body[2..];
          break;
        case BlockType.NewSound when size > 12:
          var rate = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
          var codec = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
          if (rate > _MAX_RATE || (bytes[4], codec) is not ((8, 0) or (16, 4)))
            return null;
          stated = new((int)rate, bytes[5], bytes[4]);
          body = body[12..];
          break;
        case BlockType.Continuation when known != null:
          stated = known;
          break;
        case BlockType.Marker or BlockType.Text:
          continue;
        default:
          return null;
      }

      if (stated is not { Rate: > 0 and <= _MAX_RATE, Channels: > 0 } || (known ?? stated) != stated)
        return null;
      known = stated;
      if (!body.IsEmpty)
        runs.Add(body);
    }

    if (known is not { } pcm)
      return null;
    format = pcm;
    return runs;
  }

  /// <summary>Writes one sound block: the kind the films have where it can state the format, else the newer one.</summary>
  internal static byte[] Wrap(ReadOnlySpan<byte> samples, C93Pcm format) {
    if (samples.IsEmpty || samples.Length > ushort.MaxValue - MaxOverhead || samples.Length % format.Alignment != 0)
      throw new InvalidDataException("C93 PCM samples do not fit a complete VOC field.");

    var divisor = format is { Channels: 1, Bits: 8 } && format.Rate >= _CLOCK / 256 ? _CLOCK / format.Rate : 0;
    var isPlain = divisor is > 0 and <= 256 && _CLOCK / divisor == format.Rate;
    var fields = isPlain ? 2 : 12;
    var voc = new byte[_HEADER + 4 + fields + samples.Length + 1];
    "Creative Voice File"u8.CopyTo(voc);
    voc[19] = 0x1A;
    voc[20] = _HEADER;
    var version = isPlain ? 0x010A : 0x0114;
    BinaryPrimitives.WriteUInt16LittleEndian(voc.AsSpan(22), (ushort)version);
    BinaryPrimitives.WriteUInt16LittleEndian(voc.AsSpan(24), (ushort)(~version + 0x1234));
    var size = samples.Length + fields;
    BinaryPrimitives.WriteUInt32LittleEndian(voc.AsSpan(_HEADER), (uint)size << 8 | (uint)(isPlain ? BlockType.Sound : BlockType.NewSound));
    var body = voc.AsSpan(_HEADER + 4);
    if (isPlain)
      body[0] = (byte)(256 - divisor);
    else {
      BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)format.Rate);
      body[4] = (byte)format.Bits;
      body[5] = (byte)format.Channels;
      body[6] = (byte)(format.Bits == 8 ? 0 : 4);
    }

    samples.CopyTo(body[fields..]);
    return voc;
  }
}
