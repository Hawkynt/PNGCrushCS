using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Embroidery;

namespace FileFormat.Vp3;

/// <summary>Reads a Husqvarna Viking / Pfaff VP3 embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>Vp3Reader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so that the stitch list and threads agree with pyembroidery's entry for entry, including its
/// rule that a block's start is jumped to only where neither coordinate is zero. Where pyembroidery
/// would fail on a cut file this reader refuses it with a message.
/// </remarks>
public static class Vp3Reader {

  public static Vp3File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("VP3 file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static Vp3File FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static Vp3File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private ref struct _Cursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    public int At;

    public ReadOnlySpan<byte> Take(int count) {
      if (count < 0 || this.At > this._data.Length - count)
        throw new InvalidDataException($"VP3 runs past the end of the file at byte {this.At}.");
      var slice = this._data.Slice(this.At, count);
      this.At += count;
      return slice;
    }

    public void Skip(int count) => this.Take(count);
    public byte Byte() => this.Take(1)[0];
    public int Int16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
    public int Int24() { var b = this.Take(3); return (b[0] << 16) | (b[1] << 8) | b[2]; }
    public int Int32() => BinaryPrimitives.ReadInt32BigEndian(this.Take(4));
    public string String16() => Encoding.BigEndianUnicode.GetString(this.Take(this.Int16()));
    public string String8() => Encoding.UTF8.GetString(this.Take(this.Int16()));
  }

  public static Vp3File FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 6 || !data[..6].SequenceEqual(Vp3File.Signature))
      throw new InvalidDataException("Not a VP3: the file does not begin with %vsm%.");

    var cursor = new _Cursor(data) { At = 6 };
    var producer = cursor.String16();
    cursor.Skip(7);
    var fileNotes = cursor.String16();
    cursor.Skip(32);
    var centerX = cursor.Int32() / 100.0;
    var centerY = -(cursor.Int32() / 100.0);
    cursor.Skip(27);
    var designNotes = cursor.String16();
    cursor.Skip(24);
    var designProducer = cursor.String16();
    var colorCount = cursor.Int16();

    var stitches = new List<EmbroideryStitch>();
    var threads = new List<EmbroideryThread>(colorCount);
    var details = new List<Vp3ThreadDetail>(colorCount);
    double x = 0, y = 0;

    void Add(double nx, double ny, EmbroideryCommand command) {
      stitches.Add(new(nx, ny, command));
      x = nx;
      y = ny;
    }

    for (var block = 0; block < colorCount; ++block) {
      cursor.Skip(3);
      var length = cursor.Int32();
      if (length < 0 || length > data.Length - cursor.At)
        throw new InvalidDataException($"VP3 colour block {block} runs past the end of the file.");
      var blockEnd = cursor.At + length;

      var absX = cursor.Int32() / 100.0 + centerX;
      var absY = -(cursor.Int32() / 100.0) + centerY;
      if (absX != 0 && absY != 0)
        Add(absX, absY, EmbroideryCommand.Jump);

      var (thread, detail) = _Thread(ref cursor);
      threads.Add(thread);
      details.Add(detail);
      cursor.Skip(15);
      cursor.Skip(3);
      if (cursor.At > blockEnd)
        throw new InvalidDataException($"VP3 colour block {block} is shorter than its thread record.");

      var bytes = data[cursor.At..blockEnd];
      for (var i = 0; i < bytes.Length - 1;) {
        var bx = (sbyte)bytes[i];
        var by = (sbyte)bytes[i + 1];
        i += 2;
        if (bytes[i - 2] != 0x80) {
          Add(x + bx, y + by, EmbroideryCommand.Stitch);
          continue;
        }

        switch (by) {
          case 0x01:
            if (i + 6 > bytes.Length)
              throw new InvalidDataException($"VP3 long stitch in colour block {block} is cut short.");
            Add(x + BinaryPrimitives.ReadInt16BigEndian(bytes[i..]), y + BinaryPrimitives.ReadInt16BigEndian(bytes[(i + 2)..]), EmbroideryCommand.Stitch);
            i += 6; // the final 80 02 is skipped whatever it holds
            break;
          case 0x03:
            Add(x, y, EmbroideryCommand.Trim);
            break;
        }
      }

      cursor.At = blockEnd;
      if (block + 1 < colorCount)
        Add(x, y, EmbroideryCommand.ColorChange);
    }

    Add(x, y, EmbroideryCommand.End);
    if (!EmbroideryCanvas.Sews(stitches))
      throw new InvalidDataException("VP3 carries no stitches.");

    return new Vp3File {
      Stitches = stitches,
      Threads = threads,
      ThreadDetails = details,
      Producer = producer,
      FileNotes = fileNotes,
      DesignNotes = designNotes,
      DesignProducer = designProducer,
    };
  }

  private static (EmbroideryThread, Vp3ThreadDetail) _Thread(ref _Cursor cursor) {
    var count = cursor.Byte();
    var transition = cursor.Byte();
    var colors = new Vp3ThreadColor[count];
    var color = 0;
    for (var i = 0; i < count; ++i) {
      color = cursor.Int24();
      var parts = cursor.Byte();
      var length = (ushort)cursor.Int16();
      colors[i] = new(color, parts, length);
    }

    var type = cursor.Byte();
    var weight = cursor.Byte();
    var catalog = cursor.String8();
    var description = cursor.String8();
    var brand = cursor.String8();
    return (new EmbroideryThread(color, description, catalog, brand), new Vp3ThreadDetail(transition, colors, type, weight));
  }
}
