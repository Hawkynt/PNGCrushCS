using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Embroidery;

namespace FileFormat.Vp4;

/// <summary>Reads a Husqvarna Viking / Pfaff VP4 (Premier+ 2) embroidery file.</summary>
/// <remarks>
/// Written from the layout derived from real files and checked against their VP3 siblings (see
/// SPEC.md). Everything the samples hold is read to its last byte; what they never show is refused
/// rather than guessed.
/// </remarks>
public static class Vp4Reader {

  private const int _ChunkHeader = 12;

  public static Vp4File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VP4 file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static Vp4File FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static Vp4File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private ref struct _Cursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    public int At;

    public readonly int Length => this._data.Length;

    public ReadOnlySpan<byte> Take(int count) {
      if (count < 0 || this.At > this._data.Length - count)
        throw new InvalidDataException($"VP4 runs past the end of its record at byte {this.At}.");
      var slice = this._data.Slice(this.At, count);
      this.At += count;
      return slice;
    }

    public byte Byte() => this.Take(1)[0];
    public int UInt16() => BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));
    public int Int16() => BinaryPrimitives.ReadInt16LittleEndian(this.Take(2));
    public int Int32() => BinaryPrimitives.ReadInt32LittleEndian(this.Take(4));
    public string String() => Encoding.UTF8.GetString(this.Take(this.UInt16()));
    public readonly bool At4(ReadOnlySpan<byte> tag) => this.At <= this._data.Length - 4 && this._data.Slice(this.At, 4).SequenceEqual(tag);

    /// <summary>The payload of the chunk tagged <paramref name="tag"/> that starts here.</summary>
    public ReadOnlySpan<byte> Chunk(ReadOnlySpan<byte> tag) {
      if (!this.At4(tag))
        throw new InvalidDataException($"VP4 lacks its {Encoding.ASCII.GetString(tag)} record at byte {this.At}.");
      this.Take(8);
      var length = this.Int32();
      if (length < 0 || length > this._data.Length - this.At)
        throw new InvalidDataException($"VP4 {Encoding.ASCII.GetString(tag)} record runs past its parent.");
      return this.Take(length);
    }
  }

  public static Vp4File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 5 || !data[..5].SequenceEqual(Vp4File.Signature))
      throw new InvalidDataException("Not a VP4: the file does not begin with %Vp4%.");

    var cursor = new _Cursor(data) { At = 5 };
    cursor.Take(4 + 20);

    var info = new _Cursor(cursor.Chunk("info"u8));
    info.Chunk("nttn"u8);
    var statedStitches = info.Int32();
    info.Take(4 + 2);
    var extents = (info.Int16(), info.Int16(), info.Int16(), info.Int16());

    Vp4Hoop? hoop = null;
    byte[]? background = null;
    while (cursor.At < cursor.Length && data[cursor.At] == 1 && !cursor.At4("sbds"u8)) {
      ++cursor.At;
      if (cursor.At4("hoop"u8)) {
        var record = new _Cursor(cursor.Chunk("hoop"u8));
        var name = record.String();
        var family = record.String();
        record.Byte();
        hoop = new(name, family, record.UInt16(), record.UInt16());
      } else if (cursor.At4("bkgd"u8)) {
        var record = new _Cursor(cursor.Chunk("bkgd"u8));
        record.Take(2);
        background = record.Take(record.Int32()).ToArray();
      } else {
        throw new InvalidDataException($"VP4 holds an unknown record at byte {cursor.At}.");
      }
    }

    var stitches = new List<EmbroideryStitch>();
    var threads = new List<EmbroideryThread>();
    var messages = new List<string>();
    double x = 0, y = 0;

    void Add(double nx, double ny, EmbroideryCommand command) {
      stitches.Add(new(nx, ny, command));
      x = nx;
      y = ny;
    }

    var designs = new _Cursor(cursor.Chunk("sbds"u8));
    var designCount = designs.UInt16();
    for (var design = 0; design < designCount; ++design) {
      var body = new _Cursor(designs.Chunk("sbdn"u8));
      body.Take(17);
      body.Chunk("nttn"u8);
      var groups = body.Byte();
      for (var group = 0; group < groups; ++group)
        body.Chunk("trns"u8);

      var blocks = body.Int32();
      if (blocks < 0)
        throw new InvalidDataException("VP4 states a negative colour block count.");
      for (var block = 0; block < blocks; ++block) {
        if (threads.Count > 0)
          Add(x, y, EmbroideryCommand.ColorChange);
        Add(body.Int16(), body.Int16(), EmbroideryCommand.Jump);
        threads.Add(_Thread(body.Chunk("thrd"u8)));
        var length = body.Int32();
        _Stitches(body.Take(length), block, Add, messages, ref x, ref y);
      }
    }

    Add(x, y, EmbroideryCommand.End);
    if (!EmbroideryCanvas.Sews(stitches))
      throw new InvalidDataException("VP4 carries no stitches.");

    return new Vp4File {
      Stitches = stitches,
      Threads = threads,
      StopMessages = messages,
      Hoop = hoop,
      Background = background,
      StatedStitchCount = statedStitches,
      StatedExtents = extents,
    };
  }

  private static EmbroideryThread _Thread(ReadOnlySpan<byte> payload) {
    var record = new _Cursor(payload);
    var brand = record.String();
    var catalog = record.String();
    var name = record.String();
    record.Take(2);
    var rgb = record.Take(3);
    return new((rgb[0] << 16) | (rgb[1] << 8) | rgb[2], name, catalog, brand);
  }

  private delegate void _Adder(double x, double y, EmbroideryCommand command);

  private static void _Stitches(ReadOnlySpan<byte> bytes, int block, _Adder add, List<string> messages, ref double x, ref double y) {
    var cursor = new _Cursor(bytes);
    while (cursor.At < bytes.Length - 1) {
      var dx = cursor.Byte();
      var dy = cursor.Byte();
      if (dx != 0x80) {
        x += (sbyte)dx;
        y += (sbyte)dy;
        add(x, y, EmbroideryCommand.Stitch);
        continue;
      }

      switch (dy) {
        case 0x00:
          messages.Add(cursor.String());
          add(x, y, EmbroideryCommand.Stop);
          break;
        case 0x01:
          x += cursor.Int16();
          y += cursor.Int16();
          add(x, y, EmbroideryCommand.Stitch);
          break;
        case 0x02:
          break;
        case 0x03:
          add(x, y, EmbroideryCommand.Trim);
          break;
        case 0x04:
          cursor.Take(8);
          cursor.Take(cursor.Int32());
          break;
        default:
          throw new InvalidDataException($"VP4 colour block {block} holds the unknown escape 80 {dy:X2}.");
      }
    }
  }
}
