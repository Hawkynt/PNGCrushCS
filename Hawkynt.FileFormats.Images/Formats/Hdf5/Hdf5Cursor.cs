using System;
using System.IO;
using System.Text;

namespace FileFormat.Hdf5;

/// <summary>Reads numbers and names one after the other, low byte first, and never beyond the end of its piece.</summary>
internal sealed class Hdf5Cursor(byte[] data, int start, int length) {

  private readonly int _end = start + length;

  public Hdf5Cursor(byte[] data) : this(data, 0, data.Length) { }

  /// <summary>Where in the buffer the next byte is.</summary>
  public int Position { get; private set; } = start;

  public int Left => this._end - this.Position;

  /// <summary>Another one at the same place, to look ahead with.</summary>
  public Hdf5Cursor Fork() => new(data, this.Position, this.Left);

  public ReadOnlySpan<byte> Take(long count) {
    if (count < 0 || count > this.Left)
      throw new InvalidDataException($"The HDF5 file breaks off: {count} bytes are needed at {this.Position}, and {this.Left} are left.");

    var result = data.AsSpan(this.Position, (int)count);
    this.Position += (int)count;
    return result;
  }

  public void Skip(long count) => this.Take(count);

  /// <summary>Goes on at the next multiple of 8 bytes, counted from <paramref name="origin"/>; the last piece may lack its padding.</summary>
  public void Align(int origin) => this.Skip(Math.Min(-(this.Position - origin) & 7, this.Left));

  public byte Byte() => this.Take(1)[0];

  public int Short() => (int)this.Number(2);

  public uint Int() => (uint)this.Number(4);

  /// <summary>A number of up to eight bytes without a sign.</summary>
  public ulong Number(int size) {
    var bytes = this.Take(size);
    var result = 0UL;
    for (var i = bytes.Length - 1; i >= 0; --i)
      result = result << 8 | bytes[i];

    return result;
  }

  /// <summary>An address, or -1 where there is none, which the file says with all bits set.</summary>
  public long Address(int size) {
    var value = this.Number(size);
    return value == ulong.MaxValue >> (64 - size * 8) ? -1 : value > long.MaxValue ? throw new InvalidDataException($"The HDF5 file has the address {value:X}.") : (long)value;
  }

  /// <summary>A length or a count.</summary>
  public long Length(int size) {
    var value = this.Number(size);
    return value > long.MaxValue ? throw new InvalidDataException($"The HDF5 file has a length of {value}.") : (long)value;
  }

  /// <summary>Text up to the zero byte that ends it.</summary>
  public string Name() {
    var rest = data.AsSpan(this.Position, this.Left);
    var end = rest.IndexOf((byte)0);
    if (end < 0)
      throw new InvalidDataException("A name in the HDF5 file does not end.");

    this.Position += end + 1;
    return Encoding.UTF8.GetString(rest[..end]);
  }

  public void Expect(ReadOnlySpan<byte> signature) {
    var at = this.Position;
    if (!this.Take(signature.Length).SequenceEqual(signature))
      throw new InvalidDataException($"The HDF5 file should have {Encoding.ASCII.GetString(signature)} at {at}.");
  }

  /// <summary>Reads the checksum that follows, and compares it with that of everything since <paramref name="from"/>.</summary>
  public void Verify(int from) {
    var stated = Hdf5Checksum.Lookup3(data.AsSpan(from, this.Position - from));
    if (this.Int() != stated)
      throw new InvalidDataException($"The checksum of the HDF5 structure at {from} is wrong.");
  }
}
