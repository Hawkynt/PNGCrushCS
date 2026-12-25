using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Mpls;

/// <summary>
/// Reads the big-endian fields of a Blu-ray navigation file out of a span, refusing every read that
/// would leave it.
/// </summary>
/// <remarks>
/// Every structure in these files is a length followed by that many bytes, and every one of those
/// lengths is the file's own claim. A reader over a block is therefore a reader over exactly that
/// block: a field that would run past the end of the block it belongs to is refused there, by name,
/// rather than read out of whatever follows — which is what libbluray does, and why a damaged file
/// there yields values from the neighbouring structure instead of an error.
/// </remarks>
internal ref struct BluRayReader {

  private readonly ReadOnlySpan<byte> _data;
  private readonly string _what;

  public BluRayReader(ReadOnlySpan<byte> data, string what) {
    this._data = data;
    this._what = what;
    this.Position = 0;
  }

  /// <summary>Where the next field is read from, counted from the start of this block.</summary>
  public int Position { get; private set; }

  public readonly int Length => this._data.Length;

  public readonly int Remaining => this._data.Length - this.Position;

  /// <summary>Refuses unless <paramref name="count"/> more bytes are there.</summary>
  public readonly void Require(int count, string field) {
    if (count < 0 || count > this.Remaining)
      throw new InvalidDataException(
        $"{this._what}: {field} needs {count} byte(s) at offset {this.Position}, but only {this.Remaining} remain of its {this._data.Length}.");
  }

  public void Seek(int position, string field) {
    if (position < 0 || position > this._data.Length)
      throw new InvalidDataException($"{this._what}: {field} points at offset {position}, outside its {this._data.Length} bytes.");

    this.Position = position;
  }

  public byte U8(string field) {
    this.Require(1, field);
    return this._data[this.Position++];
  }

  public ushort U16(string field) {
    this.Require(2, field);
    var value = BinaryPrimitives.ReadUInt16BigEndian(this._data[this.Position..]);
    this.Position += 2;
    return value;
  }

  public uint U32(string field) {
    this.Require(4, field);
    var value = BinaryPrimitives.ReadUInt32BigEndian(this._data[this.Position..]);
    this.Position += 4;
    return value;
  }

  public ulong U64(string field) {
    this.Require(8, field);
    var value = BinaryPrimitives.ReadUInt64BigEndian(this._data[this.Position..]);
    this.Position += 8;
    return value;
  }

  public byte[] Bytes(int count, string field) {
    this.Require(count, field);
    var value = this._data.Slice(this.Position, count).ToArray();
    this.Position += count;
    return value;
  }

  /// <summary>A fixed-width text field, one character per byte so that writing it back gives the same bytes.</summary>
  public string Text(int count, string field) {
    this.Require(count, field);
    var value = Encoding.Latin1.GetString(this._data.Slice(this.Position, count));
    this.Position += count;
    return value;
  }

  /// <summary>Everything from here to the end of the block.</summary>
  public byte[] Rest() {
    var value = this._data[this.Position..].ToArray();
    this.Position = this._data.Length;
    return value;
  }

  /// <summary>The block a length field of <paramref name="lengthBytes"/> bytes introduces, stepping over it.</summary>
  public BluRayReader Block(int lengthBytes, string what) {
    var length = lengthBytes switch {
      1 => this.U8(what + " length"),
      2 => this.U16(what + " length"),
      _ => this.U32(what + " length"),
    };

    if (length > (uint)this.Remaining)
      throw new InvalidDataException(
        $"{this._what}: {what} declares {length} bytes at offset {this.Position}, but only {this.Remaining} remain.");

    var block = new BluRayReader(this._data.Slice(this.Position, (int)length), what);
    this.Position += (int)length;
    return block;
  }

  /// <summary>A block that begins at <paramref name="start"/> and ends <paramref name="length"/> bytes later.</summary>
  public readonly BluRayReader Slice(int start, int length, string what) {
    if (start < 0 || length < 0 || start > this._data.Length || length > this._data.Length - start)
      throw new InvalidDataException($"{this._what}: {what} spans {length} bytes from offset {start}, outside its {this._data.Length} bytes.");

    return new(this._data.Slice(start, length), what);
  }
}

/// <summary>Writes the big-endian fields of a Blu-ray navigation file, with lengths patched in afterwards.</summary>
internal sealed class BluRayWriter {

  private readonly MemoryStream _output = new();

  public int Position => (int)this._output.Position;

  public void U8(int value) => this._output.WriteByte((byte)value);

  public void U16(int value) {
    Span<byte> buffer = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)value);
    this._output.Write(buffer);
  }

  public void U32(uint value) {
    Span<byte> buffer = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
    this._output.Write(buffer);
  }

  public void U64(ulong value) {
    Span<byte> buffer = stackalloc byte[8];
    BinaryPrimitives.WriteUInt64BigEndian(buffer, value);
    this._output.Write(buffer);
  }

  public void Bytes(ReadOnlySpan<byte> value) => this._output.Write(value);

  /// <summary>A fixed-width text field. Refuses a value that is not exactly that wide, rather than padding or cutting it.</summary>
  public void Text(string value, int width, string field) {
    ArgumentNullException.ThrowIfNull(value);
    if (value.Length != width)
      throw new ArgumentException($"{field} must be exactly {width} characters; \"{value}\" is {value.Length}.", field);

    foreach (var c in value)
      if (c > 0xFF)
        throw new ArgumentException($"{field} \"{value}\" holds a character that is not one byte wide.", field);

    this._output.Write(Encoding.Latin1.GetBytes(value));
  }

  /// <summary>Reserves a length field of <paramref name="lengthBytes"/> bytes, answering where it is.</summary>
  public int BeginBlock(int lengthBytes) {
    var at = this.Position;
    for (var i = 0; i < lengthBytes; ++i)
      this._output.WriteByte(0);

    return at;
  }

  /// <summary>Fills in a length reserved by <see cref="BeginBlock"/> with the bytes written since.</summary>
  public void EndBlock(int at, int lengthBytes, string what) {
    var length = (long)this.Position - at - lengthBytes;
    var limit = lengthBytes switch { 1 => 0xFFL, 2 => 0xFFFFL, _ => 0xFFFFFFFFL };
    if (length > limit)
      throw new NotSupportedException($"{what} is {length} bytes long, more than its {lengthBytes * 8}-bit length field holds.");

    this.Patch(at, lengthBytes, (uint)length);
  }

  public void Patch(int at, int width, uint value) {
    var buffer = this._output.GetBuffer();
    for (var i = width - 1; i >= 0; --i) {
      buffer[at + i] = (byte)value;
      value >>= 8;
    }
  }

  public byte[] ToArray() => this._output.ToArray();
}

/// <summary>Checks shared by the playlist and clip information layouts.</summary>
internal static class BluRayLayout {

  /// <summary>The bytes from the reader up to a section's address, refusing an address behind the reader.</summary>
  /// <remarks>
  /// libbluray seeks to each address wherever it points. Sections that overlap or come out of order
  /// are refused here instead: no authoring tool writes them, and a file whose sections overlap
  /// could not be written back as the bytes it was read from.
  /// </remarks>
  public static byte[] Gap(ref BluRayReader file, uint address, string section) {
    if (address < (uint)file.Position || address > (uint)file.Length)
      throw new InvalidDataException(address < (uint)file.Position
        ? $"The {section} address {address} lies before the end of the preceding section at {file.Position}."
        : $"The {section} address {address} lies beyond the end of the {file.Length}-byte file.");

    return file.Bytes((int)(address - (uint)file.Position), $"bytes before the {section}");
  }

  /// <summary>Writes a fixed-width run of bytes, refusing one of the wrong width.</summary>
  public static void Fixed(BluRayWriter w, byte[] value, int width, string field) {
    ArgumentNullException.ThrowIfNull(value);
    if (value.Length != width)
      throw new ArgumentException($"{field} must be exactly {width} bytes; it is {value.Length}.", field);

    w.Bytes(value);
  }

  /// <summary>A count, refused where it does not fit the field it is written to.</summary>
  public static int Count(int count, int limit, string what) {
    if (count > limit)
      throw new NotSupportedException($"{count} {what} do not fit the format's count field, which holds at most {limit}.");

    return count;
  }
}
