using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Vssv;

/// <summary>Reads the most-significant-bit-first fields of a VSSV header, refusing to run past its stated length.</summary>
internal ref struct VssvBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private readonly string _what;
  private int _position;

  internal VssvBitReader(ReadOnlySpan<byte> data, string what) {
    this._data = data;
    this._what = what;
  }

  internal int Read(int count) {
    if (this._position + count > this._data.Length * 8)
      throw new InvalidDataException($"A VSSV {this._what} of {this._data.Length} byte(s) ends before its fields do.");
    var value = 0L;
    for (var i = 0; i < count; ++i, ++this._position)
      value = value << 1 | (uint)((this._data[this._position >> 3] >> (7 - (this._position & 7))) & 1);
    return unchecked((int)value);
  }

  internal bool ReadFlag() => this.Read(1) != 0;
}

/// <summary>Collects most-significant-bit-first header fields.</summary>
internal sealed class VssvBitWriter {

  private readonly List<byte> _bytes = [];
  private int _bits;

  internal void Write(long value, int count) {
    for (var k = count - 1; k >= 0; --k) {
      if ((this._bits & 7) == 0)
        this._bytes.Add(0);
      if (((value >> k) & 1) != 0)
        this._bytes[^1] |= (byte)(0x80 >> (this._bits & 7));
      ++this._bits;
    }
  }

  /// <summary>The fields written so far, zero-padded to a whole byte and then to at least <paramref name="length"/> bytes.</summary>
  internal byte[] ToArray(int length = 0) {
    var result = new byte[Math.Max(length, this._bytes.Count)];
    this._bytes.CopyTo(result);
    return result;
  }
}

/// <summary>The sequence header chunk (SPEC.md §1.3).</summary>
internal sealed record VssvSequenceHeader(
  int Version,
  int Width,
  int Height,
  int Scale,
  bool Simple,
  bool DctIntra,
  bool DoubleStrength,
  bool Vlc) {

  /// <summary>The newest stream version the format revision described here writes.</summary>
  internal const int SupportedVersion = 19;

  /// <summary>The coded picture is the stated one rounded up to whole macroblocks.</summary>
  internal int PaddedWidth => (this.Width + 15) & ~15;

  internal int PaddedHeight => (this.Height + 15) & ~15;

  internal static VssvSequenceHeader Parse(ReadOnlySpan<byte> bytes) {
    var reader = new VssvBitReader(bytes, "sequence header");
    var version = reader.Read(8);
    var width = reader.Read(12);
    var height = reader.Read(12);
    var scale = reader.Read(3);
    var simple = reader.ReadFlag();
    if (simple)
      reader.Read(1);
    else
      reader.Read(24);
    reader.Read(4 + 4 + 5 + 8 + 1 + 1);
    var dctIntra = reader.ReadFlag();
    var doubleStrength = reader.ReadFlag();
    var vlc = reader.ReadFlag();
    var timing = reader.ReadFlag();
    reader.Read(12);
    if (timing) {
      reader.Read(32);
      reader.Read(32);
    }

    return new(version, width, height, scale, simple, dctIntra, doubleStrength, vlc);
  }

  /// <summary>
  /// The sequence header this package writes: the field values the vendor encoder writes, with
  /// macroblock-coded intra frames and the time-base pair it uses.
  /// </summary>
  internal static byte[] Write(int width, int height) {
    var writer = new VssvBitWriter();
    writer.Write(SupportedVersion, 8);
    writer.Write(width, 12);
    writer.Write(height, 12);
    writer.Write(0, 3);         // full-resolution coding
    writer.Write(0, 1);         // not simple
    writer.Write(1, 8);
    writer.Write(1, 8);
    writer.Write(1, 4);
    writer.Write(1, 4);
    writer.Write(2, 4);
    writer.Write(0, 4);
    writer.Write(1, 5);
    writer.Write(0, 8);
    writer.Write(0, 1);
    writer.Write(0, 1);
    writer.Write(1, 1);         // macroblock-coded intra frames
    writer.Write(0, 1);         // single deblocking strength
    writer.Write(0, 1);         // range-coded macroblock layer
    writer.Write(1, 1);         // a time base follows
    writer.Write(0, 4);
    writer.Write(0, 8);
    writer.Write(150000, 32);
    writer.Write(300, 32);
    return writer.ToArray();
  }
}

/// <summary>The frame header of a frame chunk (SPEC.md §1.4).</summary>
internal sealed record VssvFrameHeader(
  int Number,
  int Type,
  int Quantiser,
  int[] References,
  int EnabledPartitions,
  bool AlternativeLayer,
  bool Coded) {

  internal const int Intra = 0;
  internal const int Predicted = 1;

  internal static VssvFrameHeader Parse(ReadOnlySpan<byte> bytes) {
    var reader = new VssvBitReader(bytes, "frame header");
    var number = reader.Read(8);
    var type = reader.Read(2);
    var quantiser = reader.Read(type == Intra ? 7 : 5);
    reader.Read(1);
    if (type == Intra)
      return new(number, type, quantiser, [], 0, false, true);

    var references = new int[reader.Read(2)];
    for (var i = 0; i < references.Length; ++i) {
      var later = reader.ReadFlag();
      var distance = reader.Read(3);
      references[i] = (later ? number + distance : number - distance) & 0xFF;
    }

    var enabled = 0;
    for (var i = 0; i < 7; ++i)
      enabled += reader.Read(1);
    var alternative = reader.ReadFlag();
    var coded = reader.ReadFlag();
    return new(number, type, quantiser, references, enabled, alternative, coded);
  }

  /// <summary>An intra frame header as the vendor encoder writes it: five bytes.</summary>
  internal static byte[] WriteIntra(int number, int quantiser) {
    var writer = new VssvBitWriter();
    writer.Write(number & 0xFF, 8);
    writer.Write(Intra, 2);
    writer.Write(quantiser, 7);
    writer.Write(1, 1);
    writer.Write(1, 1);
    return writer.ToArray(5);
  }

  /// <summary>A predicted frame header on the frame before, 16x16 partitions only: six bytes.</summary>
  internal static byte[] WritePredicted(int number, int quantiser) {
    var writer = new VssvBitWriter();
    writer.Write(number & 0xFF, 8);
    writer.Write(Predicted, 2);
    writer.Write(quantiser, 5);
    writer.Write(1, 1);
    writer.Write(1, 2);         // one reference
    writer.Write(0, 1);         // earlier ...
    writer.Write(1, 3);         // ... by one frame
    writer.Write(0b1000000, 7); // 16x16 partitions
    writer.Write(0, 1);
    writer.Write(1, 1);         // coded
    return writer.ToArray(6);
  }
}

/// <summary>One frame chunk of a packet: its header bytes and the sections that follow it (SPEC.md §1.2, §1.5).</summary>
internal readonly record struct VssvFrameChunk(int HeaderOffset, int HeaderLength, int WaveletOffset, int WaveletLength,
  int MacroblockOffset, int MacroblockLength, bool HasVlcSection);

/// <summary>Splits a packet into its <c>STC</c> chunks, checking every length against what is left.</summary>
internal static class VssvPacket {

  internal const byte SequenceChunk = 1;
  internal const byte FrameChunk = 2;
  internal const byte EndChunk = 3;

  internal const byte MacroblockSection = 0;
  internal const byte WaveletSection = 1;
  internal const byte VlcSection = 3;

  internal static bool IsChunkStart(ReadOnlySpan<byte> data, int position)
    => position + 4 <= data.Length && data[position] == (byte)'S' && data[position + 1] == (byte)'T' && data[position + 2] == (byte)'C';

  /// <summary>Reads a length-prefixed header at <paramref name="position"/>, returning its offset and length.</summary>
  internal static (int Offset, int Length) ReadHeader(ReadOnlySpan<byte> data, ref int position, string what) {
    if (position >= data.Length)
      throw new InvalidDataException($"A VSSV {what} chunk ends before its length byte.");
    var length = data[position];
    if (length > data.Length - position - 1)
      throw new InvalidDataException(
        $"A VSSV {what} states {length} byte(s), but only {data.Length - position - 1} remain in the packet.");
    var offset = position + 1;
    position = offset + length;
    return (offset, length);
  }

  /// <summary>Reads the sections after a frame header up to the next chunk or the end of the packet.</summary>
  internal static VssvFrameChunk ReadFrame(ReadOnlySpan<byte> data, ref int position) {
    var (headerOffset, headerLength) = ReadHeader(data, ref position, "frame header");
    int waveletOffset = 0, waveletLength = 0, macroblockOffset = 0, macroblockLength = 0;
    var vlc = false;
    while (position + 5 <= data.Length && !IsChunkStart(data, position)) {
      var kind = data[position];
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 1)..]);
      var offset = position + 5;
      if (length > (uint)(data.Length - offset))
        throw new InvalidDataException(
          $"A VSSV frame section states {length} byte(s), but only {data.Length - offset} remain in the packet.");
      switch (kind) {
        case MacroblockSection:
          macroblockOffset = offset;
          macroblockLength = (int)length;
          break;
        case WaveletSection:
          waveletOffset = offset;
          waveletLength = (int)length;
          break;
        case VlcSection:
          vlc = true;
          break;
        default:
          throw new InvalidDataException($"VSSV frame section kind {kind} is not defined.");
      }

      position = offset + (int)length;
    }

    return new(headerOffset, headerLength, waveletOffset, waveletLength, macroblockOffset, macroblockLength, vlc);
  }
}
