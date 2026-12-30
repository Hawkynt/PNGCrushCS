using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace FileFormat.ClipStudio;

/// <summary>A rectangle of stored pixels, cut into squares that are packed one by one.</summary>
internal sealed class ClipStudioOffscreen {

  internal const int BlockSize = 256;
  private const int _PlaneSize = BlockSize * BlockSize;
  private const int _MaximumEdge = 1 << 20;
  private const int _EmptyRecordSize = 104;
  private const int _RecordOverhead = 112;
  private const string _BeginName = "BlockDataBeginChunk";
  private const string _EndName = "BlockDataEndChunk";

  /// <summary>What a square holds, by the number of bytes it unpacks to.</summary>
  private enum Layout {
    Monochrome = 2 * _PlaneSize / 8,
    Mask = _PlaneSize,
    Gray = 2 * _PlaneSize,
    Color = 5 * _PlaneSize
  }

  private readonly Layout _layout;
  private readonly Dictionary<int, ReadOnlyMemory<byte>> _blocks = [];
  private readonly (byte R, byte G, byte B, byte A) _initial;

  public int Width { get; }
  public int Height { get; }

  /// <summary>Whether the document has any data for these pixels, even if it says that all are clear.</summary>
  public bool IsStored { get; }

  /// <summary>How many bytes that data has.</summary>
  public int StoredBytes { get; }

  /// <summary>How much of a masked layer shows beyond the edges of its mask.</summary>
  public byte Outside { get; }

  private int _BlocksPerRow => (this.Width + BlockSize - 1) / BlockSize;

  public ClipStudioOffscreen(ReadOnlySpan<byte> attribute, ReadOnlyMemory<byte>? payload) {
    if (attribute.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(attribute) != 16)
      throw new InvalidDataException("The description of stored pixels is not known.");

    var parameters = _Section(attribute, 0, "Parameter");
    if (parameters.Length < 18)
      throw new InvalidDataException("The description of stored pixels is too short.");

    var (width, height) = (parameters[0], parameters[1]);
    if (width > _MaximumEdge || height > _MaximumEdge
        || parameters[2] != (width + BlockSize - 1) / BlockSize || parameters[3] != (height + BlockSize - 1) / BlockSize
        || parameters[14] != BlockSize || parameters[15] != BlockSize)
      throw new InvalidDataException($"Stored pixels of {width} by {height} do not fit their squares.");

    this.Width = (int)width;
    this.Height = (int)height;
    this._layout = (parameters[4], parameters[6], parameters[12]) switch {
      (0x21, 4, _) => Layout.Color,
      (0x11, 1, 32) => Layout.Monochrome,
      (0x11, 1, _) => Layout.Gray,
      (0x01, 0, _) => Layout.Mask,
      _ => throw new InvalidDataException($"Stored pixels have the unknown layout {parameters[4]}.")
    };

    var initial = _Section(attribute, 1, "InitColor");
    if (initial.Length > 2) {
      this.Outside = (byte)initial[2];
      if (initial[1] != 0)
        this._initial = initial.Length >= 8 ? (_High(initial[7]), _High(initial[6]), _High(initial[5]), this.Outside) : ((byte)255, (byte)255, (byte)255, this.Outside);
    }

    if (payload is not { } data)
      return;

    this.IsStored = true;
    this.StoredBytes = data.Length;
    this._ReadBlocks(data);

    static byte _High(uint value) => (byte)(value >> 24);
  }

  /// <summary>Reads the numbers of one of the three sections of the description.</summary>
  private static uint[] _Section(ReadOnlySpan<byte> attribute, int index, string name) {
    long offset = 16;
    for (var i = 0; i < index; ++i)
      offset += BinaryPrimitives.ReadUInt32BigEndian(attribute[(4 + 4 * i)..]);

    long length = BinaryPrimitives.ReadUInt32BigEndian(attribute[(4 + 4 * index)..]);
    if (offset + length > attribute.Length)
      throw new InvalidDataException("The description of stored pixels is cut off.");

    var section = attribute.Slice((int)offset, (int)length);
    var position = 0;
    if (_ReadName(section, ref position) != name)
      throw new InvalidDataException($"The description of stored pixels lacks its section {name}.");

    var result = new uint[(section.Length - position) / 4];
    for (var i = 0; i < result.Length; ++i)
      result[i] = BinaryPrimitives.ReadUInt32BigEndian(section[(position + 4 * i)..]);
    return result;
  }

  private static string _ReadName(ReadOnlySpan<byte> data, ref int position) {
    var length = _ReadNumber(data, ref position);
    if (length > (data.Length - position) / 2)
      throw new InvalidDataException("A name is cut off.");

    var result = Encoding.BigEndianUnicode.GetString(data.Slice(position, 2 * (int)length));
    position += 2 * (int)length;
    return result;
  }

  private static uint _ReadNumber(ReadOnlySpan<byte> data, ref int position) {
    if (position + 4 > data.Length)
      throw new InvalidDataException("Stored pixels are cut off.");

    var result = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
    position += 4;
    return result;
  }

  private void _ReadBlocks(ReadOnlyMemory<byte> payload) {
    var data = payload.Span;
    var count = this._BlocksPerRow * (long)((this.Height + BlockSize - 1) / BlockSize);
    var position = 8;
    while (position < data.Length) {
      var start = position;
      var length = _ReadNumber(data, ref position);

      // Behind the squares come tables, which begin with the length of their name.
      if (length < _EmptyRecordSize)
        break;
      if (_ReadName(data, ref position) != _BeginName)
        throw new InvalidDataException("Stored pixels have an unknown part.");

      var index = _ReadNumber(data, ref position);
      var size = _ReadNumber(data, ref position);
      position += 8; // the edges of the square, which are always the same
      if (index >= count || size != (uint)this._layout)
        throw new InvalidDataException($"The square {index} of {size} bytes does not fit the pixels it belongs to.");

      if (_ReadNumber(data, ref position) != 0) {
        var packed = _ReadNumber(data, ref position);
        if (packed < 4 || packed > data.Length - position)
          throw new InvalidDataException($"The square {index} is cut off.");

        this._blocks[(int)index] = payload.Slice(position + 4, (int)packed - 4);
        position += (int)packed;
      }

      if (_ReadName(data, ref position) != _EndName || position - start != length)
        throw new InvalidDataException($"The square {index} has no proper end.");
    }
  }

  /// <summary>Whether no pixel within these edges is anything but clear.</summary>
  public bool IsClear(long left, long top, int width, int height) {
    if (this._initial.A != 0)
      return false;

    foreach (var (index, _, _, _, _) in this._Overlaps(left, top, width, height))
      if (this._blocks.ContainsKey(index))
        return false;
    return true;
  }

  /// <summary>The squares that share pixels with a region, each with the shared part in the pixels of the region.</summary>
  private IEnumerable<(int Index, int Left, int Top, int Right, int Bottom)> _Overlaps(long left, long top, int width, int height) {
    var (x0, y0) = (Math.Max(left, 0), Math.Max(top, 0));
    var (x1, y1) = (Math.Min(left + width, this.Width), Math.Min(top + height, this.Height));
    if (x0 >= x1)
      yield break;

    for (var y = y0; y < y1; y = (y / BlockSize + 1) * BlockSize)
      for (var x = x0; x < x1; x = (x / BlockSize + 1) * BlockSize)
        yield return (
          (int)(y / BlockSize) * this._BlocksPerRow + (int)(x / BlockSize),
          (int)(x - left), (int)(y - top),
          (int)(Math.Min((x / BlockSize + 1) * BlockSize, x1) - left), (int)(Math.Min((y / BlockSize + 1) * BlockSize, y1) - top)
        );
  }

  private delegate void BlockReader(ReadOnlySpan<byte> block, int offset, int target);

  /// <summary>Hands each pixel of a region that has data to <paramref name="read"/>, and those without to <paramref name="fill"/>.</summary>
  private void _Visit(long left, long top, int width, int height, BlockReader read, Action<int> fill) {
    var buffer = ArrayPool<byte>.Shared.Rent((int)this._layout);
    try {
      foreach (var (index, x0, y0, x1, y1) in this._Overlaps(left, top, width, height)) {
        if (!this._blocks.TryGetValue(index, out var packed)) {
          for (var y = y0; y < y1; ++y)
            for (var x = x0; x < x1; ++x)
              fill(y * width + x);
          continue;
        }

        var block = buffer.AsSpan(0, (int)this._layout);
        _Unpack(packed, block);
        for (var y = y0; y < y1; ++y) {
          var row = (int)((top + y) % BlockSize) * BlockSize;
          for (var x = x0; x < x1; ++x)
            read(block, row + (int)((left + x) % BlockSize), y * width + x);
        }
      }
    } finally {
      ArrayPool<byte>.Shared.Return(buffer);
    }
  }

  private static void _Unpack(ReadOnlyMemory<byte> packed, Span<byte> target) {
    MemoryMarshal.TryGetArray(packed, out var bytes);
    using var stream = new ZLibStream(new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count), CompressionMode.Decompress);
    if (stream.ReadAtLeast(target, target.Length, throwOnEndOfStream: false) < target.Length)
      throw new InvalidDataException("A square of stored pixels unpacks to less than it should.");
  }

  /// <summary>Reads a region as straight red, green, blue and opacity. What is beyond the edges stays as it is in the target.</summary>
  public void Read(long left, long top, int width, int height, byte[] target) {
    var (r, g, b, a) = this._initial;
    this._Visit(left, top, width, height, this._layout switch {
      Layout.Color => (block, offset, at) => {
        var image = _PlaneSize + 4 * offset;
        _Set(at, block[image + 2], block[image + 1], block[image], block[offset]);
      },
      Layout.Gray => (block, offset, at) => {
        var value = block[_PlaneSize + offset];
        _Set(at, value, value, value, block[offset]);
      },
      Layout.Monochrome => (block, offset, at) => {
        var value = _Bit(block[(_PlaneSize / 8)..], offset);
        _Set(at, value, value, value, _Bit(block, offset));
      },
      _ => (block, offset, at) => _Set(at, 0, 0, 0, block[offset])
    }, at => _Set(at, r, g, b, a));

    void _Set(int at, byte red, byte green, byte blue, byte alpha) {
      at *= 4;
      target[at] = red;
      target[at + 1] = green;
      target[at + 2] = blue;
      target[at + 3] = alpha;
    }
  }

  /// <summary>Reads how much a mask lets through in a region.</summary>
  public byte[] ReadMask(long left, long top, int width, int height) {
    var result = new byte[width * height];
    Array.Fill(result, this.Outside);
    var initial = this._initial.A;
    this._Visit(left, top, width, height,
      this._layout == Layout.Monochrome ? (block, offset, at) => result[at] = _Bit(block, offset) : (block, offset, at) => result[at] = block[offset],
      at => result[at] = initial);
    return result;
  }

  private static byte _Bit(ReadOnlySpan<byte> plane, int offset) => (plane[offset >> 3] & 0x80 >> (offset & 7)) != 0 ? (byte)255 : (byte)0;

  /// <summary>Describes coloured pixels and packs them. Without pixels there are only clear squares.</summary>
  public static (byte[] Attribute, byte[] Payload) Write(int width, int height, byte[]? pixels) {
    var (columns, rows) = ((width + BlockSize - 1) / BlockSize, (height + BlockSize - 1) / BlockSize);
    var blocks = new byte[]?[columns * rows];
    if (pixels != null)
      Parallel.For(0, blocks.Length, i => blocks[i] = _Pack(pixels, width, height, i % columns * BlockSize, i / columns * BlockSize));

    using var payload = new MemoryStream();
    _WriteNumbers(payload, 0, 0); // the length, which is known last
    var sizes = new uint[blocks.Length];
    var checks = new uint[blocks.Length];
    var states = new uint[blocks.Length];
    Array.Fill(states, 1u);
    for (var i = 0; i < blocks.Length; ++i) {
      var block = blocks[i];
      sizes[i] = (uint)(block == null ? _EmptyRecordSize : _RecordOverhead + block.Length);
      _WriteNumbers(payload, sizes[i]);
      _WriteName(payload, _BeginName);
      _WriteNumbers(payload, (uint)i, (uint)Layout.Color, BlockSize, BlockSize, block == null ? 0u : 1u);
      if (block != null) {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, block.Length);
        _WriteNumbers(payload, (uint)block.Length + 4);
        payload.Write(length);
        payload.Write(block);
        checks[i] = _Adler32(block, _Adler32(length, 1));
      }

      _WriteName(payload, _EndName);
    }

    _WriteTable(payload, "BlockStatus", states);
    _WriteTable(payload, "BlockCheckSum", checks);
    var data = payload.ToArray();
    BinaryPrimitives.WriteInt64BigEndian(data, data.Length - 8);
    return (_Describe(width, height, columns, rows, sizes), data);
  }

  private static byte[] _Describe(int width, int height, int columns, int rows, uint[] sizes) {
    using MemoryStream parameters = new(), initial = new(), table = new(), result = new();
    _WriteName(parameters, "Parameter");
    _WriteNumbers(parameters,
      (uint)width, (uint)height, (uint)columns, (uint)rows,
      0x21, 1, 4, 5, // order, bytes of a channel, channels besides the opacity, bytes of a pixel
      _PlaneSize, 4, 4 * BlockSize, // where the colours begin, their bytes of a pixel and of a row
      1, BlockSize, // the same of the opacity
      _PlaneSize, BlockSize, BlockSize, 8, 8, 0, 0);
    _WriteName(initial, "InitColor");
    _WriteNumbers(initial, 20, 0, 0, 0, 4);
    _WriteTable(table, "BlockSize", sizes);

    _WriteNumbers(result, 16, (uint)parameters.Length, (uint)initial.Length, (uint)table.Length);
    parameters.WriteTo(result);
    initial.WriteTo(result);
    table.WriteTo(result);
    return result.ToArray();
  }

  /// <summary>Packs a square, or gives null where nothing in it can be seen.</summary>
  private static byte[]? _Pack(byte[] pixels, int width, int height, int left, int top) {
    var block = new byte[(int)Layout.Color];
    var isClear = true;
    for (var y = 0; y < BlockSize && top + y < height; ++y)
      for (var x = 0; x < BlockSize && left + x < width; ++x) {
        var source = 4 * ((top + y) * width + left + x);
        var target = y * BlockSize + x;
        block[target] = pixels[source + 3];
        block[_PlaneSize + 4 * target] = pixels[source + 2];
        block[_PlaneSize + 4 * target + 1] = pixels[source + 1];
        block[_PlaneSize + 4 * target + 2] = pixels[source];
        isClear &= pixels[source + 3] == 0;
      }

    if (isClear)
      return null;

    using var result = new MemoryStream();
    using (var stream = new ZLibStream(result, CompressionLevel.Fastest, leaveOpen: true)) // as the application does
      stream.Write(block);
    return result.ToArray();
  }

  private static void _WriteTable(Stream target, string name, uint[] values) {
    _WriteName(target, name);
    _WriteNumbers(target, 12, (uint)values.Length, 4);
    _WriteNumbers(target, values);
  }

  private static void _WriteName(Stream target, string name) {
    _WriteNumbers(target, (uint)name.Length);
    target.Write(Encoding.BigEndianUnicode.GetBytes(name));
  }

  private static void _WriteNumbers(Stream target, params ReadOnlySpan<uint> values) {
    Span<byte> bytes = stackalloc byte[4];
    foreach (var value in values) {
      BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
      target.Write(bytes);
    }
  }

  private static uint _Adler32(ReadOnlySpan<byte> data, uint state) {
    const uint MODULUS = 65521;
    var (a, b) = (state & 0xFFFF, state >> 16);
    while (!data.IsEmpty) {
      var part = data[..Math.Min(data.Length, 5552)]; // as many as cannot overflow
      foreach (var value in part) {
        a += value;
        b += a;
      }

      a %= MODULUS;
      b %= MODULUS;
      data = data[part.Length..];
    }

    return b << 16 | a;
  }
}
