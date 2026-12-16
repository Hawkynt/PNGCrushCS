using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Flk;

/// <summary>The documented structural portion of an FLK frame block, without interpreting payload offsets.</summary>
internal sealed class FlkBlockHeader {

  private const int _HEADER_SIZE = 52;
  private const int _RECORD_SIZE = 64;
  private const int _PALETTE_SIZE = 512;

  private readonly ReadOnlyMemory<byte> _envelope;

  private FlkBlockHeader(ReadOnlyMemory<byte> envelope) => this._envelope = envelope;

  public int FrameCount => (int)_Word(this._envelope.Span, 0);
  public uint VideoSize => _Word(this._envelope.Span, 4);
  public int Width => (int)_Word(this._envelope.Span, 8);
  public int Height => (int)_Word(this._envelope.Span, 12);
  public uint SuggestedBufferSize => _Word(this._envelope.Span, 32);
  public int EnvelopeSize => this._envelope.Length;
  public ReadOnlyMemory<byte> Palette => this._envelope[^_PALETTE_SIZE..];

  /// <summary>A structural check, not a unique file signature.</summary>
  public static bool MatchesStructure(ReadOnlySpan<byte> data) {
    if (data.Length < 20)
      return false;

    var count = _Word(data, 0);
    return count is >= 1 and <= 1000
      && _Word(data, 8) is >= 1 and <= 1000
      && _Word(data, 12) is >= 1 and <= 1000
      && _Word(data, 16) == count * _RECORD_SIZE;
  }

  public static FlkBlockHeader Parse(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (header.Length < _HEADER_SIZE)
      throw new InvalidDataException("Truncated FLK block header.");

    var count = _Word(header, 0);
    var width = _Word(header, 8);
    var height = _Word(header, 12);
    var tableSize = _Word(header, 16);
    if (count is 0 or > int.MaxValue || width is 0 or > int.MaxValue
      || height is 0 or > int.MaxValue || (long)count * _RECORD_SIZE != tableSize)
      throw new InvalidDataException("Invalid FLK block frame count, dimensions or frame table size.");

    var envelopeSize = _HEADER_SIZE + (long)tableSize + _PALETTE_SIZE;
    if (envelopeSize > data.Length)
      throw new InvalidDataException("Truncated FLK block header, frame table or palette.");

    return new(data[..(int)envelopeSize]);
  }

  public FlkFrameRecord GetFrame(int index) {
    if ((uint)index >= (uint)this.FrameCount)
      throw new ArgumentOutOfRangeException(nameof(index));

    return new(this._envelope.Slice(_HEADER_SIZE + index * _RECORD_SIZE, _RECORD_SIZE));
  }

  private static uint _Word(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}

/// <summary>Raw FLK frame table fields; the origin of the stored offsets is not established.</summary>
internal readonly record struct FlkFrameRecord(ReadOnlyMemory<byte> Raw) {

  public uint OpcodeOffset => this._Word(8);
  public uint OpcodeSize => this._Word(12);
  public uint PixelOffset => this._Word(24);
  public uint PixelSize => this._Word(28);
  public uint AudioOffset => this._Word(32);
  public uint AudioSize => this._Word(36);

  private uint _Word(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(this.Raw.Span[offset..]);
}
