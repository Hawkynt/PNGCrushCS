using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace FileFormat.DosCodePageFont.Tests;

/// <summary>Packs data as UPX packs a DOS program, for tests: runs become copies, everything else stays as it is.</summary>
internal static class PackedCodePages {

  /// <summary>As much program as stands in front of the head in the files of FreeDOS.</summary>
  public const int HeadStart = 0x24;

  public static byte[] Pack(byte[] data, byte filter = 0, byte method = 4) {
    if (filter == 6)
      data = _SwapCalls(data);

    var stream = new _Stream();
    for (var i = 0; i < data.Length;) {
      var (distance, length) = _Find(data, i);
      if (length == 0) {
        stream.WriteBit(1);
        stream.Bytes.Add(data[i++]);
        continue;
      }

      stream.WriteBit(0);
      if (distance == stream.LastDistance)
        stream.WriteNumber(2);
      else {
        stream.WriteNumber((distance - 1) / 256 + 3);
        stream.Bytes.Add((byte)(distance - 1));
        stream.LastDistance = distance;
      }

      var rest = length - (distance > 0xD00 ? 2 : 1);
      stream.WriteBit(rest < 4 ? rest >> 1 : 0);
      stream.WriteBit(rest < 4 ? rest & 1 : 0);
      if (rest >= 4)
        stream.WriteNumber(rest - 2);

      i += length;
    }

    var packed = stream.Bytes.ToArray();
    var file = new byte[HeadStart + 22 + packed.Length];
    new byte[] { 0x81, 0xFC, 0xCE, 0xE7, 0x77, 0x02, 0xCD, 0x20 }.CopyTo(file, 0);
    "UPX!"u8.CopyTo(file.AsSpan(HeadStart));
    var head = file.AsSpan(HeadStart + 4, 18);
    (head[0], head[1], head[2], head[3], head[16]) = (11, 1, method, 8, filter);
    BinaryPrimitives.WriteUInt32LittleEndian(head[4..], _Sum(data));
    BinaryPrimitives.WriteUInt32LittleEndian(head[8..], _Sum(packed));
    BinaryPrimitives.WriteUInt16LittleEndian(head[12..], checked((ushort)data.Length));
    BinaryPrimitives.WriteUInt16LittleEndian(head[14..], (ushort)packed.Length);
    var sum = 0;
    foreach (var value in head[..17])
      sum += value;

    head[17] = (byte)(sum % 251);
    packed.CopyTo(file, HeadStart + 22);
    return file;
  }

  /// <summary>Finds a copy of at least 3 bytes at a few distances: short and far ones.</summary>
  private static (int Distance, int Length) _Find(byte[] data, int start) {
    var best = (Distance: 0, Length: 0);
    foreach (var distance in new[] { 1, 2, 16, 256, 0xD00, 0xD01, 4136 }) {
      var length = 0;
      while (distance <= start && start + length < data.Length && data[start + length] == data[start + length - distance])
        ++length;

      if (length >= 3 && length > best.Length)
        best = (distance, length);
    }

    return best;
  }

  private static byte[] _SwapCalls(byte[] data) {
    var result = data[..];
    for (var i = 0; i + 2 < result.Length; ++i)
      if (result[i] is 0xE8 or 0xE9) {
        var target = (result[i + 1] | result[i + 2] << 8) + i + 0x101;
        (result[i + 1], result[i + 2]) = ((byte)(target >> 8), (byte)target);
        i += 2;
      }

    return result;
  }

  private static uint _Sum(byte[] data) {
    var (a, b) = (1u, 0u);
    foreach (var value in data)
      b = (b + (a = (a + value) % 65521)) % 65521;

    return b << 16 | a;
  }

  private sealed class _Stream {
    private int _word;
    private int _bits;
    public List<byte> Bytes { get; } = [];
    public int LastDistance { get; set; } = 1;

    public void WriteBit(int bit) {
      if (this._bits == 0) {
        this._word = this.Bytes.Count;
        this.Bytes.AddRange([0, 0]);
        this._bits = 16;
      }

      --this._bits;
      this.Bytes[this._word + this._bits / 8] |= (byte)(bit << this._bits % 8);
    }

    public void WriteNumber(int number) {
      var top = 31 - int.LeadingZeroCount(number);
      while (--top >= 0) {
        this.WriteBit(number >> top & 1);
        this.WriteBit(top == 0 ? 1 : 0);
      }
    }
  }
}
