using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>What the header says about the picture: which device pixels it covers.</summary>
/// <param name="Left">The first column of the picture in pixels of the device it was recorded for.</param>
/// <param name="Top">The first row.</param>
/// <param name="Width">The width in the same pixels.</param>
/// <param name="Height">The height.</param>
/// <param name="DpiX">How many of them make an inch across.</param>
/// <param name="DpiY">How many make an inch down.</param>
internal readonly record struct EmfFrame(double Left, double Top, int Width, int Height, double DpiX, double DpiY) {

  /// <summary>Checks that the data is a metafile at all and gives its header.</summary>
  public static EmfHeaderRecord Validate(ReadOnlySpan<byte> file) {
    if (file.Length < EmfHeaderRecord.StructSize)
      throw new InvalidDataException("Data too small for a valid EMF file.");

    var header = EmfHeaderRecord.ReadFrom(file[..EmfHeaderRecord.StructSize]);
    if (header.RecordType != EmfRecord.Header)
      throw new InvalidDataException($"Invalid EMF: first record type is {header.RecordType}, expected {EmfRecord.Header}.");

    if (header.Signature != 0x464D4520)
      throw new InvalidDataException("Invalid EMF signature.");

    return header;
  }

  public static EmfFrame Read(ReadOnlySpan<byte> file) {
    var header = Validate(file);
    var device = new EmfCursor(file.Slice(72, 16));
    var (pixelsX, pixelsY, sizeX, sizeY) = (device.I32(), device.I32(), device.I32(), device.I32());
    var dpiX = pixelsX > 0 && sizeX > 0 ? pixelsX * 25.4 / sizeX : 96;
    var dpiY = pixelsY > 0 && sizeY > 0 ? pixelsY * 25.4 / sizeY : 96;
    var width = Math.Round(((double)header.FrameRight - header.FrameLeft) / 2540 * dpiX);
    var height = Math.Round(((double)header.FrameBottom - header.FrameTop) / 2540 * dpiY);
    if (width >= 1 && height >= 1)
      return new(header.FrameLeft / 2540.0 * dpiX, header.FrameTop / 2540.0 * dpiY, _Size(width), _Size(height), dpiX, dpiY);

    // Without a frame the box around everything drawn is the picture.
    width = (double)header.BoundsRight - header.BoundsLeft + 1;
    height = (double)header.BoundsBottom - header.BoundsTop + 1;
    return width >= 1 && height >= 1
      ? new(header.BoundsLeft, header.BoundsTop, _Size(width), _Size(height), dpiX, dpiY)
      : throw new InvalidDataException("The metafile covers no area.");
  }

  private static int _Size(double value) => value <= int.MaxValue ? (int)value : throw new InvalidDataException($"The metafile states a side of {value} pixels.");
}

/// <summary>Plays the records of a metafile, handing each to the half that understands it.</summary>
internal sealed class EmfPlayer {

  /// <summary>The most pixels a picture is drawn with; one recorded for a finer device is halved until it has no more.</summary>
  public const int MaximumPixels = 16 * 1024 * 1024;

  /// <summary>The longest side a picture is drawn with, for the same reason.</summary>
  public const int MaximumSide = 1 << 15;

  private readonly EmfGdiPlayer _gdi;
  private readonly EmfPlusPlayer _plus;

  /// <summary>Whether a header said that the drawing is done by EMF+ records.</summary>
  private bool _isPlus;

  /// <summary>Whether EMF+ has handed the drawing to the plain records until its next one.</summary>
  private bool _isHandedOver;

  /// <param name="surface">What to draw on.</param>
  /// <param name="frame">The part of the device the metafile covers.</param>
  /// <param name="toSurface">From pixels of the device to those of the surface.</param>
  /// <param name="clip">The area drawing is confined to.</param>
  /// <param name="depth">How many metafiles this one lies in.</param>
  private EmfPlayer(EmfSurface surface, EmfFrame frame, Matrix2D toSurface, VectorMask? clip, int depth) {
    this._gdi = new(surface, frame, toSurface, clip);
    this._plus = new(surface, frame, toSurface, clip, depth);
  }

  /// <summary>Whether anything was drawn at all.</summary>
  private bool HasDrawn => this._gdi.HasDrawn || this._plus.HasDrawn;

  /// <summary>Plays a whole file onto a picture of its own size, with nothing behind it.</summary>
  /// <param name="outer">Where the file lies in another, the surface that one draws on.</param>
  public static RawImage Render(ReadOnlySpan<byte> file, EmfSurface? outer = null) {
    var frame = EmfFrame.Read(file);
    var (width, height) = (frame.Width, frame.Height);
    while ((long)width * height > MaximumPixels || Math.Max(width, height) > MaximumSide)
      (width, height) = ((width + 1) / 2, (height + 1) / 2);

    outer?.CountWork(4L * width * height);
    var surface = new EmfSurface(width, height, default, outer);
    var toSurface = Matrix2D.Translation(-frame.Left, -frame.Top).Then(Matrix2D.Scaling((double)width / frame.Width, (double)height / frame.Height));
    if (!Play(file, surface, toSurface, null, outer == null ? 0 : EmfSurface.MaximumDepth))
      throw new InvalidDataException("The metafile draws nothing.");

    return surface.ToRawImage();
  }

  /// <summary>Plays a file onto a surface and says whether it drew anything.</summary>
  public static bool Play(ReadOnlySpan<byte> file, EmfSurface surface, Matrix2D toSurface, VectorMask? clip, int depth) {
    if (depth > EmfSurface.MaximumDepth)
      throw new InvalidDataException($"Metafiles lie in metafiles more than {EmfSurface.MaximumDepth} deep.");

    var player = new EmfPlayer(surface, EmfFrame.Read(file), toSurface, clip, depth);
    player._Play(file);
    return player.HasDrawn;
  }

  private void _Play(ReadOnlySpan<byte> file) {
    foreach (var record in new EmfRecords(file)) {
      if (record.Type == EmfRecord.EndOfFile)
        return;

      if (record.Type == EmfRecord.Comment && PlusPart(record.Data) is { IsEmpty: false } part)
        this._PlayPlus(part);
      else if (!this._isPlus || this._isHandedOver)
        this._gdi.Play(record.Type, record.Data);
      else
        this._gdi.Prepare(record.Type, record.Data);
    }
  }

  /// <summary>The EMF+ records in a comment, if that is what it holds.</summary>
  public static ReadOnlySpan<byte> PlusPart(ReadOnlySpan<byte> comment) {
    if (comment.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(comment[4..]) != 0x2B464D45)
      return default;

    var size = BinaryPrimitives.ReadUInt32LittleEndian(comment);
    return size < 4 ? default : size <= (uint)comment.Length - 4 ? comment[8..(4 + (int)size)] : throw new InvalidDataException("A comment of the metafile is longer than its record.");
  }

  private void _PlayPlus(ReadOnlySpan<byte> records) {
    while (NextPlus(ref records, out var type, out var flags, out var data)) {
      this._isHandedOver = type == EmfPlusRecord.GetDC;
      if (this._isHandedOver)
        this._gdi.Confine(this._plus.Clip);
      this._isPlus |= type == EmfPlusRecord.Header;

      this._plus.Play(type, flags, data);
    }
  }

  /// <summary>Takes the next EMF+ record off the front, if there is one.</summary>
  public static bool NextPlus(scoped ref ReadOnlySpan<byte> records, out ushort type, out ushort flags, out ReadOnlySpan<byte> data) {
    (type, flags) = (0, 0);
    data = default;
    if (records.Length < 12)
      return false;

    type = BinaryPrimitives.ReadUInt16LittleEndian(records);
    flags = BinaryPrimitives.ReadUInt16LittleEndian(records[2..]);
    var size = BinaryPrimitives.ReadUInt32LittleEndian(records[4..]);
    var length = BinaryPrimitives.ReadUInt32LittleEndian(records[8..]);
    if (size < 12 || size > (uint)records.Length || length > size - 12)
      throw new InvalidDataException($"An EMF+ record of kind 0x{type:X4} is longer than the comment it lies in.");

    data = records.Slice(12, (int)length);
    records = records[(int)size..];
    return true;
  }
}

/// <summary>Walks the records of a file up to the one that ends it.</summary>
internal ref struct EmfRecords(ReadOnlySpan<byte> file) {

  private readonly ReadOnlySpan<byte> _file = file;
  private int _next;
  private bool _hasEnded;

  /// <summary>The number of the record's kind and what follows its size.</summary>
  public readonly ref struct Record(uint type, ReadOnlySpan<byte> data) {
    public uint Type { get; } = type;
    public ReadOnlySpan<byte> Data { get; } = data;
  }

  public Record Current { get; private set; }

  public readonly EmfRecords GetEnumerator() => this;

  public bool MoveNext() {
    if (this._hasEnded)
      return false;

    var rest = this._file[this._next..];
    if (rest.Length < 8)
      throw new InvalidDataException("The metafile stops without the record that ends it.");

    var type = BinaryPrimitives.ReadUInt32LittleEndian(rest);
    var size = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
    if (size < 8 || size > (uint)rest.Length)
      throw new InvalidDataException($"The metafile has a record of {size} bytes where {rest.Length} are left.");

    this.Current = new(type, rest[8..(int)size]);
    this._next += (int)size;
    this._hasEnded = type == EmfRecord.EndOfFile;
    return true;
  }
}
