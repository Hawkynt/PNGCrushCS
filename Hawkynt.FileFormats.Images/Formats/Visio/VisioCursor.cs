using System;
using System.Buffers.Binary;

namespace FileFormat.Visio;

/// <summary>Reads numbers one after the other; past the end there are only noughts, and it says so.</summary>
internal sealed class VisioCursor(byte[] data) {

  public int Position { get; private set; }
  public int Length => data.Length;
  public int Remaining => data.Length - this.Position;

  /// <summary>Whether something has been read that was not there.</summary>
  public bool IsOver { get; private set; }

  public VisioCursor At(long position) {
    this.IsOver = position < 0 || position > data.Length;
    this.Position = (int)Math.Clamp(position, 0, data.Length);
    return this;
  }

  public VisioCursor Skip(int count) {
    if (count > this.Remaining)
      this.IsOver = true;
    this.Position = Math.Min(this.Position + count, data.Length);
    return this;
  }

  /// <summary>The next bytes, fewer where the data ends.</summary>
  public ReadOnlySpan<byte> Bytes(int count) {
    var from = this.Position;
    this.Skip(Math.Max(count, 0));
    return data.AsSpan(from, this.Position - from);
  }

  public byte Byte() => this.Bytes(1) is [var value] ? value : (byte)0;
  public ushort Word() => this.Bytes(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;
  public int Integer() => this.Bytes(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : 0;

  /// <summary>A number that is kept in doubles; what is none of any use is nought.</summary>
  public double Double() => this.Bytes(8) is { Length: 8 } bytes && BinaryPrimitives.ReadDoubleLittleEndian(bytes) is var value && double.IsFinite(value) ? value : 0;

  /// <summary>A number after the byte that says which unit it was typed in.</summary>
  public double Cell() => this.Skip(1).Double();
}
