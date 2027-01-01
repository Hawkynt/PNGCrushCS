using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.DosCodePageFont;

/// <summary>A DOS program packed with UPX, which is how FreeDOS keeps its code pages. See SPEC.md.</summary>
internal readonly record struct UpxProgram(int Start, byte Method, byte Filter, uint UnpackedSum, uint PackedSum, ushort UnpackedSize, ushort PackedSize) {

  /// <summary>How far into the file the head may start.</summary>
  private const int _Window = 64;

  private const int _HeadSize = 22;
  private const byte _DosProgram = 1;
  private const byte _Nrv2bWords = 4;
  private const byte _CallFilter = 6;

  /// <summary>Where DOS loads a program, and so the position of its first byte.</summary>
  private const int _LoadAddress = 0x100;

  /// <summary>Copies from further away than this are one byte longer.</summary>
  private const int _FarDistance = 0xD00;

  /// <summary>Finds the head. Its own sum makes sure that it is one.</summary>
  public static UpxProgram? Find(ReadOnlySpan<byte> data) {
    var start = data[..Math.Min(data.Length, _Window)].IndexOf("UPX!"u8);
    if (start < 0 || data.Length < start + _HeadSize)
      return null;

    var head = data.Slice(start + 4, _HeadSize - 4);
    var sum = 0;
    foreach (var value in head[..^1])
      sum += value;

    return head[1] != _DosProgram || sum % 251 != head[^1] ? null : new(
      start + _HeadSize,
      head[2],
      head[16],
      BinaryPrimitives.ReadUInt32LittleEndian(head[4..]),
      BinaryPrimitives.ReadUInt32LittleEndian(head[8..]),
      BinaryPrimitives.ReadUInt16LittleEndian(head[12..]),
      BinaryPrimitives.ReadUInt16LittleEndian(head[14..]));
  }

  /// <summary>Unpacks as many of the first bytes as what is there of the file holds.</summary>
  public byte[] Peek(ReadOnlySpan<byte> data, int count) {
    if (this.Method != _Nrv2bWords)
      return [];

    var unpacked = new byte[Math.Min(count, this.UnpackedSize)];
    return unpacked[.._Expand(data[this.Start..], unpacked)];
  }

  public byte[] Unpack(ReadOnlySpan<byte> data) {
    if (this.Method != _Nrv2bWords || this.Filter is not (0 or _CallFilter))
      throw new InvalidDataException($"The file is packed with method {this.Method} and filter {this.Filter} of UPX, which no known file of code pages is.");
    if (data.Length - this.Start < this.PackedSize)
      throw new InvalidDataException("The packed code page file is cut off.");

    var packed = data.Slice(this.Start, this.PackedSize);
    var unpacked = new byte[this.UnpackedSize];
    if (_Sum(packed) != this.PackedSum || _Expand(packed, unpacked) != unpacked.Length || _Sum(unpacked) != this.UnpackedSum)
      throw new InvalidDataException("The packed code page file is damaged: its checksums are not right.");

    if (this.Filter == _CallFilter)
      _RestoreCalls(unpacked);

    return unpacked;
  }

  /// <summary>Unpacks NRV2B until the output is full or the input ends, and returns how many bytes came out.</summary>
  private static int _Expand(ReadOnlySpan<byte> packed, Span<byte> output) {
    var input = new _Input(packed);
    var distance = 1L;
    for (var count = 0; ;) {
      if (count >= output.Length)
        return count;

      if (input.ReadBit() != 0) {
        var value = input.ReadByte();
        if (input.IsOver)
          return count;

        output[count++] = value;
        continue;
      }

      var number = input.ReadNumber();
      if (number != 2)
        distance = (number - 3L) * 256 + input.ReadByte() + 1;

      long length = input.ReadBit() * 2 + input.ReadBit();
      if (length == 0)
        length = input.ReadNumber() + 2L;

      length += distance > _FarDistance ? 2 : 1;
      if (input.IsOver || distance > count)
        return count;

      for (var end = Math.Min(output.Length, count + length); count < end; ++count)
        output[count] = output[count - (int)distance];
    }
  }

  /// <summary>Turns the targets behind the bytes E8 and E9, which a program uses for calls and jumps, back into distances.</summary>
  private static void _RestoreCalls(Span<byte> data) {
    for (var i = 0; i + 2 < data.Length; ++i) {
      if (data[i] is not (0xE8 or 0xE9))
        continue;

      var operand = data.Slice(i + 1, 2);
      BinaryPrimitives.WriteUInt16LittleEndian(operand, (ushort)(BinaryPrimitives.ReadUInt16BigEndian(operand) - (_LoadAddress + i + 1)));
      i += 2;
    }
  }

  private static uint _Sum(ReadOnlySpan<byte> data) {
    var (a, b) = (1u, 0u);
    foreach (var value in data) {
      a = (a + value) % 65521;
      b = (b + a) % 65521;
    }

    return b << 16 | a;
  }

  /// <summary>Bytes and, between them, words of 16 bits that are read bit by bit.</summary>
  private ref struct _Input(ReadOnlySpan<byte> data) {

    private readonly ReadOnlySpan<byte> _data = data;
    private int _offset;
    private int _word;
    private int _bits;

    /// <summary>Whether more was asked for than there is.</summary>
    public bool IsOver { get; private set; }

    public byte ReadByte() {
      if (this._offset < this._data.Length)
        return this._data[this._offset++];

      this.IsOver = true;
      return 0;
    }

    public int ReadBit() {
      if (this._bits == 0) {
        this._word = this.ReadByte() | this.ReadByte() << 8;
        this._bits = 16;
      }

      return this._word >> --this._bits & 1;
    }

    /// <summary>Reads a number of 2 or more. Ends with the input, and at numbers beyond any distance or length.</summary>
    public int ReadNumber() {
      var number = 1;
      do {
        number = number << 1 | this.ReadBit();
        if (number >= 1 << 24)
          this.IsOver = true;
      } while (!this.IsOver && this.ReadBit() == 0);

      return number;
    }
  }
}
