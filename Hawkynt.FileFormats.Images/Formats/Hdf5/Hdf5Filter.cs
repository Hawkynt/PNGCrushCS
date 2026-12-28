using System;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Hdf5;

/// <summary>A step the values of a dataset went through before they were stored.</summary>
/// <param name="Id">Which one it is, by the numbers The HDF Group gives out.</param>
/// <param name="Name">What the file calls it, or nothing.</param>
/// <param name="Parameters">What it was told.</param>
public sealed record Hdf5Filter(int Id, string Name, uint[] Parameters) {

  internal const int Deflate = 1;
  internal const int Shuffle = 2;
  internal const int Fletcher32 = 3;
  internal const int Szip = 4;
  internal const int NBit = 5;
  internal const int ScaleOffset = 6;
  internal const int Lzf = 32000;

  /// <summary>What it is commonly called.</summary>
  public string Title => this.Id switch {
    Deflate => "Deflate",
    Shuffle => "Shuffle",
    Fletcher32 => "Fletcher32",
    Szip => "Szip",
    NBit => "N-Bit",
    ScaleOffset => "Scale-Offset",
    Lzf => "LZF",
    _ => this.Name.Length > 0 ? this.Name : $"filter {this.Id}",
  };

  /// <summary>Whether it is there to make the values smaller.</summary>
  internal bool IsCompression => this.Id is not (Shuffle or Fletcher32);

  internal static Hdf5Filter[] ReadAll(Hdf5Cursor message) {
    var version = message.Byte();
    if (version is not (1 or 2))
      throw new NotSupportedException($"The HDF5 filter message has version {version}.");

    var result = new Hdf5Filter[message.Byte()];
    message.Skip(version == 1 ? 6 : 0);
    for (var i = 0; i < result.Length; ++i) {
      var id = message.Short();
      var length = version == 1 || id >= 256 ? message.Short() : 0;
      message.Skip(2);
      var parameters = new uint[message.Short()];
      var name = "";
      if (length > 0) {
        var text = message.Take(version == 1 ? length + 7 & ~7 : length);
        var end = text.IndexOf((byte)0);
        name = System.Text.Encoding.UTF8.GetString(end < 0 ? text : text[..end]);
      }

      for (var p = 0; p < parameters.Length; ++p)
        parameters[p] = message.Int();

      if (version == 1 && (parameters.Length & 1) != 0)
        message.Skip(4);

      result[i] = new(id, name, parameters);
    }

    return result;
  }

  /// <summary>Takes back what was done to a chunk, last step first.</summary>
  /// <param name="filters">The steps in the order they were done.</param>
  /// <param name="mask">A bit for each step that was left out for this chunk.</param>
  /// <param name="data">The chunk as stored.</param>
  /// <param name="size">How many bytes it has to have in the end.</param>
  internal static byte[] Undo(Hdf5Filter[] filters, uint mask, byte[] data, long size) {
    if (size > Array.MaxLength)
      throw new NotSupportedException($"An HDF5 chunk has {size} bytes.");

    for (var i = filters.Length - 1; i >= 0; --i) {
      if (i < 32 && (mask >> i & 1) != 0)
        continue;

      var filter = filters[i];

      // Checksums that were added before this step are still in what it gives.
      var expected = (int)size;
      for (var before = 0; before < i; ++before)
        expected += filters[before].Id == Fletcher32 ? 4 : 0;

      data = filter.Id switch {
        Deflate => _Inflate(data, expected),
        Shuffle => _Unshuffle(data, filter.Parameters),
        Fletcher32 => _Check(data),
        Szip => Hdf5Szip.Decode(data, filter.Parameters, expected),
        NBit => Hdf5NBit.Decode(data, filter.Parameters, expected),
        ScaleOffset => Hdf5ScaleOffset.Decode(data, filter.Parameters, expected),
        Lzf => _ExpandLzf(data, expected),
        _ => throw new NotSupportedException($"HDF5 values stored with the filter {filter.Title} ({filter.Id}) are not read."),
      };
    }

    return data.Length >= size ? data : throw new InvalidDataException($"An HDF5 chunk has {data.Length} bytes instead of {size}.");
  }

  private static byte[] _Inflate(byte[] data, int size) {
    var result = new byte[size];
    using var stream = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
    var length = stream.ReadAtLeast(result, size, false);
    return length == size ? result : result[..length];
  }

  internal static byte[] Compress(byte[] data) {
    using var target = new MemoryStream();
    using (var stream = new ZLibStream(target, CompressionLevel.Optimal, true))
      stream.Write(data);

    return target.ToArray();
  }

  private static byte[] _Unshuffle(byte[] data, uint[] parameters) {
    if (parameters is not [> 0 and var stated, ..])
      throw new InvalidDataException("The HDF5 shuffle filter does not say how large a value is.");
    if (stated == 1 || stated > data.Length)
      return data;

    var size = (int)stated;
    var count = data.Length / size;
    var result = new byte[data.Length];
    for (var b = 0; b < size; ++b)
      for (int i = 0, from = b * count, to = b; i < count; ++i, to += size)
        result[to] = data[from + i];

    // What is no whole value stays at the end.
    data.AsSpan(count * size).CopyTo(result.AsSpan(count * size));
    return result;
  }

  internal static byte[] DoShuffle(byte[] data, int size) {
    var count = data.Length / size;
    var result = new byte[data.Length];
    for (var b = 0; b < size; ++b)
      for (int i = 0, to = b * count, from = b; i < count; ++i, from += size)
        result[to + i] = data[from];

    data.AsSpan(count * size).CopyTo(result.AsSpan(count * size));
    return result;
  }

  private static byte[] _Check(byte[] data) {
    if (data.Length < 4)
      throw new InvalidDataException("An HDF5 chunk is shorter than its checksum.");

    var stated = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(data.Length - 4));
    var actual = Hdf5Checksum.Fletcher32(data.AsSpan(0, data.Length - 4));

    // Libraries before 1.6.3 wrote the bytes of both halves the other way round.
    var swapped = (actual & 0x00FF00FF) << 8 | (actual & 0xFF00FF00) >> 8;
    return stated == actual || stated == swapped ? data[..^4] : throw new InvalidDataException("The checksum of an HDF5 chunk is wrong.");
  }

  /// <summary>Expands what Marc Lehmann's LibLZF made: runs of bytes, and copies of up to 264 bytes from up to 8192 bytes back.</summary>
  private static byte[] _ExpandLzf(byte[] data, int size) {
    var result = new byte[size];
    var (from, to) = (0, 0);
    while (from < data.Length) {
      int control = data[from++];
      if (control < 32) {
        ++control;
        if (control > data.Length - from || control > size - to)
          throw new InvalidDataException("An LZF chunk of an HDF5 file runs over.");

        data.AsSpan(from, control).CopyTo(result.AsSpan(to));
        from += control;
        to += control;
        continue;
      }

      var length = control >> 5;
      if (length == 7)
        length += from < data.Length ? data[from++] : throw new InvalidDataException("An LZF chunk of an HDF5 file breaks off.");

      length += 2;
      var back = from < data.Length ? ((control & 31) << 8 | data[from++]) + 1 : throw new InvalidDataException("An LZF chunk of an HDF5 file breaks off.");
      if (back > to || length > size - to)
        throw new InvalidDataException("An LZF chunk of an HDF5 file runs over.");

      for (; length > 0; --length, ++to)
        result[to] = result[to - back];
    }

    return to == size ? result : result[..to];
  }
}
