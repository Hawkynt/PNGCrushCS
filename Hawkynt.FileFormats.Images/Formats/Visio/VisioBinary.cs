using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Fpx;

namespace FileFormat.Visio;

/// <summary>Reads the binary files of Visio 2 to 2010.</summary>
/// <remarks>
/// Converted from libvisio's <c>VSDParser.cpp</c>, <c>VSD6Parser.cpp</c>, <c>VSD5Parser.cpp</c> and
/// <c>VSDInternalStream.cpp</c>; see the notice beside this file.
/// <para/>
/// The file is a tree of streams with lists of pointers to more streams. A stream at the end of the tree is
/// one record or a sequence of chunks, and what belongs together is told by the level each of them has.
/// </remarks>
internal sealed partial class VisioBinary {

  private const string _StreamName = "/VisioDocument";
  private const int _TrailerPointer = 0x24, _VersionOffset = 0x1A, _MaximumDepth = 64;
  private const uint _Trailer = 0x14, _Page = 0x15, _Colours = 0x16, _FontList = 0x18, _Styles = 0x1A, _Masters = 0x1D, _Master = 0x1E, _ObjectList = 0x0D;
  private const uint _FontFaces = 0xD8, _NameList = 0x32, _NameIndex = 0xC9, _OldNameIndex = 0x34;

  /// <summary>How a file of Visio begins.</summary>
  private static ReadOnlySpan<byte> _Magic => "Visio (TM) Drawing\r\n\0"u8;

  private readonly record struct Pointer(uint Type, long Offset, long Length, int Format) {
    public bool IsCompressed => (this.Format & 2) != 0;

    /// <summary>Whether the stream is one record.</summary>
    public bool IsRecord => this.Format >> 4 is 0 or 4 or 5;

    /// <summary>Whether it is a sequence of chunks.</summary>
    public bool IsChunks => this.Format >> 4 is 8 or 12 or 13;

    /// <summary>Whether there are pointers to more streams in it. Some programs mark their lists as mere records.</summary>
    public bool HasPointers => this.Format >> 4 == 5 && this.Type != _Colours || this.Format >> 4 == 0 && this.Type is >= 0x64 and <= 0x76 or _ObjectList;
  }

  private readonly record struct Chunk(uint Type, int Id, bool HasList, int Length, int Level, int Trailer = 0);

  private readonly byte[] _data;
  private readonly int _version;
  private readonly VisioDocument _document = new();
  private readonly HashSet<long> _visited = [];
  private long _budget;

  private VisioBinary(byte[] data) {
    this._data = data;
    this._version = data[_VersionOffset] switch { >= 1 and <= 5 => 5, 6 => 6, 11 => 11, var other => throw new NotSupportedException($"Visio files of version {other} are not known.") };

    // The compression makes seventeen bytes into 144 at best.
    this._budget = 16L * data.Length + (1 << 20);
  }

  /// <summary>Whether a compound file is a drawing of Visio.</summary>
  public static bool IsDrawing(ReadOnlySpan<byte> data) {
    try {
      return new CompoundFile(data).Streams().Any(stream => stream.Key.EndsWith(_StreamName, StringComparison.Ordinal));
    } catch (InvalidDataException) {
      return false;
    }
  }

  public static VisioDocument Read(byte[] data) {
    var file = new CompoundFile(data);
    byte[]? drawing = null;
    foreach (var (path, entry) in file.Streams())
      if (drawing == null && path.EndsWith(_StreamName, StringComparison.Ordinal))
        drawing = file.Read(entry);
    if (drawing == null || drawing.Length < _TrailerPointer + 18 || !drawing.AsSpan().StartsWith(_Magic))
      throw new InvalidDataException("The compound file has no drawing of Visio in it.");

    var parser = new VisioBinary(drawing);
    parser._Document();
    foreach (var (path, entry) in file.Streams())
      if (path.EndsWith("/\u0005SummaryInformation", StringComparison.Ordinal))
        parser._document.Texts.AddRange(VisioProperties.Read(file.Read(entry)));
    return parser._document;
  }

  #region streams

  private void _Document() {
    var pointer = this._ReadPointer(new VisioCursor(this._data).At(_TrailerPointer));
    this._Pointers(this._Stream(pointer), _Trailer, pointer.IsCompressed ? 4 : 0, 0, 0);
    this._EndShape();
    this._Finish();
  }

  /// <summary>The bytes of a stream.</summary>
  private byte[] _Stream(Pointer pointer) {
    var from = Math.Min(pointer.Offset, this._data.Length);
    var stored = this._data.AsSpan((int)from, (int)Math.Min(pointer.Length, this._data.Length - from));
    if (stored.Length < 2)
      return [];

    var result = pointer.IsCompressed ? _Expand(stored) : stored.ToArray();
    this._budget -= result.Length;
    return this._budget >= 0 ? result : throw new InvalidDataException("The streams of the drawing are laid over one another.");
  }

  /// <summary>Undoes the compression: flags for eight items at a time, each a byte or a place in the last 4 KB and a length.</summary>
  internal static byte[] _Expand(ReadOnlySpan<byte> stored) {
    var result = new List<byte>(stored.Length * 2);
    Span<byte> window = stackalloc byte[4096];
    window.Clear();
    var at = 0;
    while (at < stored.Length - 1) {
      var flags = stored[at++];
      for (var mask = 1; mask < 0x100 && at < stored.Length; mask <<= 1) {
        if ((flags & mask) != 0) {
          Add(window, stored[at++]);
          continue;
        }

        if (at > stored.Length - 2)
          break;
        var (low, high) = (stored[at], stored[at + 1]);
        at += 2;

        // Places are counted from 18 bytes before the end of the window.
        var from = ((high & 0xF0) << 4 | low) + 18;
        for (var i = 0; i < (high & 15) + 3; ++i)
          Add(window, window[from + i & 4095]);
      }
    }

    return [.. result];

    void Add(Span<byte> window, byte value) {
      window[result.Count & 4095] = value;
      result.Add(value);
    }
  }

  private Pointer _ReadPointer(VisioCursor input) {
    if (this._version == 5) {
      var (type, format) = (input.Word() & 0xFF, input.Word() & 0xFF);
      return new((uint)type, (uint)input.Skip(4).Integer(), (uint)input.Integer(), format);
    }

    var kind = (uint)input.Integer();
    return new(kind, (uint)input.Skip(4).Integer(), (uint)input.Integer(), input.Word());
  }

  /// <summary>Follows the pointers in a stream.</summary>
  /// <param name="data">The stream.</param>
  /// <param name="type">What kind of stream it is.</param>
  /// <param name="shift">How many bytes the compression put in front.</param>
  /// <param name="level">The level of the stream.</param>
  /// <param name="depth">How many streams it is in.</param>
  private void _Pointers(byte[] data, uint type, int shift, int level, int depth) {
    if (depth >= _MaximumDepth)
      return;

    var input = new VisioCursor(data);
    int count, listed;
    if (this._version == 5) {
      count = (short)input.At(shift + type switch { _Trailer => 0x82, _Page => 0x42, _FontList => 0x2E, _Styles => 0x12, _Masters or 0x4E => 0x1E, _Master => 0x36, > 0x45 => 0x1E, _ => 0xA }).Word();
      listed = 0;
    } else {
      input.At((uint)input.At(shift).Integer() + (long)shift - 4);
      (listed, count) = (input.Integer(), input.Integer());
      input.Skip(4);
    }

    var pointers = new List<(int Index, Pointer Pointer)>();
    for (var i = 0; i < count && !input.IsOver; ++i)
      if (this._ReadPointer(input) is { Type: not 0 } pointer && !input.IsOver)
        pointers.Add((i, pointer));

    var order = new Dictionary<int, int>();
    if (listed > 1)
      for (var i = 0; i < listed && input.Remaining >= 4; ++i)
        order.TryAdd(input.Integer(), i);

    // Names, typefaces and colours first, which the others refer to; then those with a place in the list.
    foreach (var (index, pointer) in pointers.OrderBy(one => one.Pointer.Type switch { _NameList => 0, _NameIndex or _OldNameIndex => 1, _FontFaces or _FontList => 2, _Colours => 3, _ => 4 }).ThenBy(one => order.GetValueOrDefault(one.Index, int.MaxValue)).ThenBy(one => one.Index))
      this._Follow(pointer, index, level + 1, depth + 1);
  }

  private void _Follow(Pointer pointer, int index, int level, int depth) {
    if (this._visited.Contains(pointer.Offset))
      return;

    this._EndLevel(level);
    var data = this._Stream(pointer);

    // An empty stream begins where the one after it does.
    if (data.Length > 0)
      this._visited.Add(pointer.Offset);

    switch (pointer.Type) {
      case _Styles:
        this._isInStyles = true;
        break;
      case _Page:
        this._page = new() { Id = index, Name = this._NameOf(index, level + 1), IsBackground = (pointer.Format & 1) == 0 };
        this._document.Pages.Add(this._page);
        break;
      case _Master:
        this._page = new() { Id = index, Name = this._NameOf(index, level + 1) };
        this._document.Masters[index] = this._page;
        break;
      case _ShapeGroup or _ShapeShape or _ShapeForeign:
        this._shapeId = index;
        break;
    }

    var shift = pointer.IsCompressed ? 4 : 0;
    if (pointer.IsRecord) {
      this._EndLevel(level + 1);
      this._Read(new VisioCursor(data).At(shift), new(pointer.Type, index, false, Math.Max(data.Length - shift, 0), level + 1), 0);
      if (pointer.HasPointers)
        this._Pointers(data, pointer.Type, shift, level + 1, depth);
    } else if (pointer.IsChunks)
      this._Chunks(new(data), level + 1);

    switch (pointer.Type) {
      case _Styles:
        this._EndShape();
        this._isInStyles = false;
        break;
      case _Page or _Master:
        this._EndShape();
        this._EndPage();
        break;
    }
  }

  #endregion

  #region chunks

  private void _Chunks(VisioCursor input, int level) {
    while (true) {
      while (input.Remaining > 0 && input.Byte() == 0) { }
      if (input.Remaining == 0)
        return;

      input.At(input.Position - 1);
      var chunk = this._Header(input);
      if (input.IsOver)
        return;

      chunk = chunk with { Level = chunk.Level + level };
      var next = input.Position + (long)(uint)chunk.Length + chunk.Trailer;
      this._EndLevel(chunk.Level);
      this._Read(input, chunk, 0);
      if (next >= input.Length)
        return;
      input.At(next);
    }
  }

  private Chunk _Header(VisioCursor input) {
    if (this._version == 5) {
      var (old, id, height) = (input.Word(), (short)input.Word(), input.Byte());
      var list = input.Skip(1).Word();
      return new(old, id, list != 0, input.Integer(), height);
    }

    var (type, number, hasList) = ((uint)input.Integer(), input.Integer(), input.Integer() != 0);
    var length = input.Integer();
    int level = input.Word();
    var unknown = input.Byte();
    return new(type, number, hasList, length, level, this._version == 6 ? _Trailer6(type, hasList) : _Trailer11(type, hasList, level, unknown));
  }

  /// <summary>How many bytes follow the data of a chunk. There is a system to it, but nobody has found it.</summary>
  private static int _Trailer6(uint type, bool hasList)
    => type is 0x1F or 0xC9 ? 0 : hasList || type is >= 0x64 and <= 0x73 or 0x76 or 0x2C or 0x0D ? 8 : 0;

  private static int _Trailer11(uint type, bool hasList, int level, byte unknown) {
    if (type is 0x1F or 0xC9 or 0x2D or 0xD1)
      return 0;

    var result = hasList || type is 0x71 or 0x70 or 0x6B or 0x6A or 0x69 or 0x66 or 0x65 or 0x2C ? 8 : 0;
    if (hasList || level == 2 && unknown == 0x55 || level == 2 && unknown == 0x54 && type == 0xAA || level == 3 && unknown is not (0x50 or 0x54))
      result += 4;
    if (result is not (4 or 12) && type is 0x64 or 0x65 or 0x66 or 0x69 or 0x6A or 0x6B or 0x6F or 0x71 or 0x92 or 0xA9 or 0xB4 or 0xB6 or 0xB9 or 0xC7)
      result += 4;
    return result;
  }

  /// <summary>Reads the records of a list as version 5 has it: a table at the end says where each one begins.</summary>
  private void _OldList(VisioCursor input, Chunk chunk, int depth) {
    var start = input.Position;
    var end = Math.Min(start + (long)(uint)chunk.Length, input.Length);
    if (end - start < 8 || depth > 8)
      return;

    var count = input.At(end - 4).Word();
    var table = end - 4 * (count + 1L);
    if (table <= start)
      return;

    long until = Math.Min(input.Word(), table - start);
    var records = new SortedDictionary<int, (uint Type, int Length)>();
    input.At(table);
    for (var i = 0; i < count; ++i) {
      var (type, offset) = (input.Word(), (int)input.Word());
      var from = offset + 3 & ~3;
      if (from >= until)
        continue;

      records[from] = (type, (int)(until - from));
      until = offset;
    }

    var id = 0;
    foreach (var (from, (type, length)) in records)
      this._Read(input.At(start + from), new(type, id++, false, length, chunk.Level + 1), depth + 1);
  }

  /// <summary>The numbers of the chunks in a list, in their order.</summary>
  private List<int> _Order(VisioCursor input, Chunk chunk) {
    var result = new List<int>();
    if (this._version == 5 || chunk.Trailer == 0 && !chunk.HasList)
      return result;

    var (header, children) = (input.Integer(), input.Integer());
    if (header < 0 || children < 0)
      return result;

    input.Skip(header);
    for (var i = 0; i < children / 4 && input.Remaining >= 4; ++i)
      result.Add(input.Integer());
    return result;
  }

  #endregion
}
