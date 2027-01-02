using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Lerc;

/// <summary>One band of a LERC 1 blob.</summary>
/// <param name="Width">Columns.</param>
/// <param name="Height">Rows.</param>
/// <param name="Values">The values, row after row; what an invalid pixel holds means nothing.</param>
/// <param name="IsValid">Which pixels have a value.</param>
/// <param name="Size">How many bytes of the data the blob takes.</param>
internal sealed record Lerc1Image(int Width, int Height, float[] Values, bool[] IsValid, int Size);

/// <summary>Decodes the first version of Esri's LERC, whose blobs start with <c>CntZImage</c>.</summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc1Image.cpp as shipped with GDAL's MRF driver), Apache License 2.0. Esri
/// grants the use of United States Patent 9,002,126 under clause 3 of that licence.
/// </remarks>
internal static class Lerc1Decoder {

  private const int _HEADER_SIZE = 34;
  private const int _PART_SIZE = 16;
  private const int _VERSION = 11;
  private const int _TYPE = 8;
  private const int _LARGEST_SIDE = 20000;
  private const short _END_OF_RUNS = short.MinValue;

  /// <summary>What a blob starts with.</summary>
  public static ReadOnlySpan<byte> Key => "CntZImage "u8;

  /// <summary>Decodes one blob.</summary>
  /// <param name="data">Bytes from the start of the blob; there may be more after it.</param>
  /// <param name="width">Columns expected.</param>
  /// <param name="height">Rows expected.</param>
  /// <exception cref="InvalidDataException">The data is no such blob, is damaged, or has another size.</exception>
  public static Lerc1Image Decode(ReadOnlySpan<byte> data, int width, int height) {
    if (data.Length < _HEADER_SIZE + 2 * _PART_SIZE || !data.StartsWith(Key))
      throw new InvalidDataException("This is no LERC 1 data.");

    var version = BinaryPrimitives.ReadInt32LittleEndian(data[10..]);
    var type = BinaryPrimitives.ReadInt32LittleEndian(data[14..]);
    if (version != _VERSION || type != _TYPE)
      throw new InvalidDataException($"LERC 1 data of version {version} and type {type} is unknown.");

    var rows = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
    var columns = BinaryPrimitives.ReadInt32LittleEndian(data[22..]);
    if (rows != height || columns != width || rows is < 1 or > _LARGEST_SIDE || columns is < 1 or > _LARGEST_SIDE)
      throw new InvalidDataException($"The LERC 1 data is {columns}x{rows} where {width}x{height} was expected.");

    var largestError = BinaryPrimitives.ReadDoubleLittleEndian(data[26..]);
    var isValid = new bool[checked(width * height)];
    var mask = _Part(data[_HEADER_SIZE..], out var maskRows, out var maskColumns, out var maskLargest);
    if (maskRows != 0 && maskColumns != 0)
      throw new InvalidDataException("The mask of the LERC 1 data is cut into blocks.");

    if (!mask.IsEmpty)
      _UnpackMask(mask, isValid);
    else if (maskLargest is 0 or 1)
      isValid.AsSpan().Fill(maskLargest != 0);
    else
      throw new InvalidDataException("The mask of the LERC 1 data is neither full nor empty.");

    var at = _HEADER_SIZE + _PART_SIZE + mask.Length;
    var blocks = _Part(data[at..], out var tileRows, out var tileColumns, out var largest);
    if (tileRows < 1 || tileColumns < 1 || tileRows > height || tileColumns > width)
      throw new InvalidDataException($"The LERC 1 data states {tileColumns}x{tileRows} blocks.");

    var values = new float[isValid.Length];
    var (blockHeight, blockWidth) = (height / tileRows, width / tileColumns);
    var rest = blocks;
    for (var top = 0; top < height; top += blockHeight)
      for (var left = 0; left < width; left += blockWidth)
        _ReadBlock(ref rest, values, isValid, width, left, top, Math.Min(width, left + blockWidth), Math.Min(height, top + blockHeight), largestError, largest);

    return new(width, height, values, isValid, at + _PART_SIZE + blocks.Length);
  }

  private static ReadOnlySpan<byte> _Part(ReadOnlySpan<byte> data, out int rows, out int columns, out float largest) {
    if (data.Length < _PART_SIZE)
      throw _CutOff();

    rows = BinaryPrimitives.ReadInt32LittleEndian(data);
    columns = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    largest = BinaryPrimitives.ReadSingleLittleEndian(data[12..]);
    var size = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    return size >= 0 && size <= data.Length - _PART_SIZE ? data.Slice(_PART_SIZE, size) : throw _CutOff();
  }

  private static void _UnpackMask(ReadOnlySpan<byte> data, bool[] isValid) {
    var packed = new byte[(isValid.Length + 7) / 8];
    var target = packed.AsSpan();
    while (true) {
      var count = BinaryPrimitives.ReadInt16LittleEndian(_Take(ref data, 2));
      if (target.IsEmpty) {
        if (count != _END_OF_RUNS)
          throw new InvalidDataException("The mask of the LERC 1 data does not end where the picture does.");
        break;
      }

      if (Math.Abs((int)count) > target.Length)
        throw new InvalidDataException("The mask of the LERC 1 data has more pixels than the picture.");

      if (count < 0)
        target[..-count].Fill(_Take(ref data, 1)[0]);
      else
        _Take(ref data, count).CopyTo(target);

      target = target[Math.Abs((int)count)..];
    }

    for (var i = 0; i < isValid.Length; ++i)
      isValid[i] = (packed[i >> 3] & 0x80 >> (i & 7)) != 0;
  }

  private static void _ReadBlock(ref ReadOnlySpan<byte> data, float[] values, bool[] isValid, int width, int left, int top, int right, int bottom, double largestError, float largest) {
    var flag = _Take(ref data, 1)[0];
    var size = _SizeOf(flag);
    switch (flag & 63) {
      case 0:
        for (var y = top; y < bottom; ++y)
          for (var i = y * width + left; i < y * width + right; ++i)
            if (isValid[i])
              values[i] = BinaryPrimitives.ReadSingleLittleEndian(_Take(ref data, 4));
        return;
      case 2:
        // The values are zero already.
        return;
      case 1 or 3:
        break;
      default:
        throw new InvalidDataException($"The LERC 1 data has a block of unknown kind {flag & 63}.");
    }

    var bytes = _Take(ref data, size);
    var offset = size switch {
      1 => (sbyte)bytes[0],
      2 => BinaryPrimitives.ReadInt16LittleEndian(bytes),
      _ => BinaryPrimitives.ReadSingleLittleEndian(bytes),
    };
    if ((flag & 63) == 3) {
      for (var y = top; y < bottom; ++y)
        values.AsSpan(y * width + left, right - left).Fill(offset);
      return;
    }

    var numbers = _UnpackNumbers(ref data, (right - left) * (bottom - top));
    var step = largestError * 2;
    var at = 0;
    for (var y = top; y < bottom; ++y)
      for (var i = y * width + left; i < y * width + right; ++i)
        if (isValid[i])
          values[i] = at < numbers.Length && (float)(offset + step * numbers[at++]) is var value
            ? largest < value ? largest : value
            : throw new InvalidDataException("A block of the LERC 1 data has fewer numbers than valid pixels.");

    if (at != numbers.Length)
      throw new InvalidDataException("A block of the LERC 1 data has more numbers than valid pixels.");
  }

  /// <summary>Reads numbers of a fixed count of bits, which fill little-endian words from the highest bit down.</summary>
  private static uint[] _UnpackNumbers(ref ReadOnlySpan<byte> data, int most) {
    var flag = _Take(ref data, 1)[0];
    var bits = flag & 63;
    var size = _SizeOf(flag);
    var stated = _Take(ref data, size);
    var count = size switch {
      1 => stated[0],
      2 => BinaryPrimitives.ReadUInt16LittleEndian(stated),
      _ => BinaryPrimitives.ReadUInt32LittleEndian(stated),
    };
    if (bits >= 32 || count > most)
      throw new InvalidDataException($"A block of the LERC 1 data states {count} numbers of {bits} bits.");

    var result = new uint[count];
    if (bits == 0)
      return result;

    var packed = _Take(ref data, (int)((count * (long)bits + 7) / 8));
    var available = 0;
    var ahead = 0UL;
    for (var i = 0; i < result.Length; ++i) {
      if (available < bits) {
        // The last word is stored without the low bytes it does not need.
        var length = Math.Min(packed.Length, 4);
        var word = 0u;
        for (var b = 0; b < length; ++b)
          word |= (uint)packed[b] << ((4 - length + b) * 8);

        packed = packed[length..];
        ahead = ahead << 32 | word;
        available += 32;
      }

      available -= bits;
      result[i] = (uint)(ahead >> available) & (1u << bits) - 1;
    }

    return result;
  }

  /// <summary>How many bytes a number takes, from the top two bits of the byte before it.</summary>
  private static int _SizeOf(byte flag) => (flag >> 6) switch {
    0 => 4,
    1 => 2,
    2 => 1,
    _ => throw new InvalidDataException("The LERC 1 data states a number of unknown size."),
  };

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> data, int count) {
    if (data.Length < count)
      throw _CutOff();

    var result = data[..count];
    data = data[count..];
    return result;
  }

  private static InvalidDataException _CutOff() => new("The LERC 1 data is cut off.");
}
