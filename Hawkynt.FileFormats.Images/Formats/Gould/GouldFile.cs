using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Gould;

/// <summary>A Gould scanner / imaging system file: a 512-byte header and 8-bit grey lines.</summary>
/// <remarks>
/// Converted from Netpbm's <c>gouldtoppm.c</c> (Stephen P. Lesniewski, 1990, permissive notice), the only description
/// of the format; see SPEC.md beside this file. Only 8 bits a pixel is something that reader draws, so that is what is
/// read and written.
/// </remarks>
public sealed class GouldFile
  : IImageFormatReader<GouldFile>, IImageToRawImage<GouldFile>, IImageFromRawImage<GouldFile>, IImageFormatWriter<GouldFile>, IImageInfoReader<GouldFile> {

  /// <summary>The size of a header record.</summary>
  public const int RecordSize = 512;

  /// <summary>The only bits a pixel a Gould file is known to be drawn from.</summary>
  public const int BitsPerPixel = 8;

  static string IImageFormatMetadata<GouldFile>.PrimaryExtension => ".gould";
  static string[] IImageFormatMetadata<GouldFile>.FileExtensions => [".gould"];
  static GouldFile IImageFormatReader<GouldFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<GouldFile>.ToBytes(GouldFile file) => ToBytes(file);

  /// <summary>Columns.</summary>
  public int Width { get; init; }

  /// <summary>Lines.</summary>
  public int Height { get; init; }

  /// <summary>One byte a pixel, line after line, top first.</summary>
  public byte[] PixelData { get; init; } = [];

  /// <summary>The header records as the file has them, or <c>null</c> for a header made anew.</summary>
  public byte[]? Header { get; init; }

  /// <summary>What the header says.</summary>
  private readonly record struct _Fields(int Width, int Height, int Records);

  /// <summary>Parses the first header record as <c>gouldtoppm</c> does.</summary>
  private static _Fields _Parse(ReadOnlySpan<byte> data) {
    if (data.Length < RecordSize)
      throw new InvalidDataException("Gould file is shorter than its 512-byte header.");

    int linesOld = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    int bytesOld = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    int bits = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    int records = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    var linesNew = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
    var bytesNew = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
    switch (bits) {
      case BitsPerPixel:
        break;
      case 1 or 2 or 4:
        throw new InvalidDataException($"Gould file of {bits} bits a pixel: gouldtoppm takes bits / 8 as its colour type and cannot draw colour type 0, so nothing says how such a file looks.");
      default:
        throw new InvalidDataException($"Gould file of {bits} bits a pixel; only 1, 2, 4 and 8 are valid.");
    }

    var lines = linesOld != 0 ? (uint)linesOld : linesNew;
    var bytes = bytesOld != 0 ? (uint)bytesOld : bytesNew;
    if (lines == 0 || bytes == 0)
      throw new InvalidDataException("Gould file of no lines or no columns.");

    if (lines > int.MaxValue || bytes > int.MaxValue || (long)lines * bytes > int.MaxValue)
      throw new InvalidDataException($"Gould file states {lines} lines of {bytes} bytes, more than can be held.");

    return new((int)bytes, (int)lines, Math.Max(records, 1));
  }

  /// <summary>Whether a file is named as a Gould file and holds what its header states.</summary>
  /// <remarks>The header has no signature, and a small picture's reads like that of other formats: 1 line of 1 byte is an icon's.</remarks>
  public static bool IsNamed(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists || file.Length < RecordSize || !file.Extension.Equals(".gould", StringComparison.OrdinalIgnoreCase))
      return false;

    Span<byte> header = stackalloc byte[RecordSize];
    using var stream = file.OpenRead();
    stream.ReadExactly(header);
    try {
      var fields = _Parse(header);
      return (long)fields.Records * RecordSize + (long)fields.Width * fields.Height <= file.Length;
    } catch (InvalidDataException) {
      return false;
    }
  }

  public static GouldFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Gould file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static GouldFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GouldFile FromSpan(ReadOnlySpan<byte> data) {
    var fields = _Parse(data);
    var headerSize = (long)fields.Records * RecordSize;
    var pixels = (long)fields.Width * fields.Height;
    if (headerSize > data.Length)
      throw new InvalidDataException($"Gould file states {fields.Records} header records and ends inside them.");

    if (pixels > data.Length - headerSize)
      throw new InvalidDataException($"Gould file holds {data.Length - headerSize} bytes of samples where {fields.Height} lines of {fields.Width} need {pixels}.");

    return new() {
      Width = fields.Width,
      Height = fields.Height,
      Header = data[..(int)headerSize].ToArray(),
      PixelData = data.Slice((int)headerSize, (int)pixels).ToArray(),
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var fields = _Parse(header);
      return new(fields.Width, fields.Height, BitsPerPixel, "Grayscale", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static byte[] ToBytes(GouldFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width < 1 || file.Height < 1)
      throw new ArgumentException("A Gould file needs at least one line of one column.", nameof(file));

    if (file.PixelData.Length != (long)file.Width * file.Height)
      throw new ArgumentException($"{file.Height} lines of {file.Width} are {(long)file.Width * file.Height} bytes, not {file.PixelData.Length}.", nameof(file));

    var header = file.Header is { Length: >= RecordSize } own && own.Length % RecordSize == 0 ? (byte[])own.Clone() : new byte[RecordSize];
    if (!_States(header, file.Width, file.Height))
      _Stamp(header, file.Width, file.Height);

    var result = new byte[header.Length + file.PixelData.Length];
    header.CopyTo(result, 0);
    file.PixelData.CopyTo(result, header.Length);
    return result;
  }

  /// <summary>Whether a header already says this size, so that a file read is written back as it was.</summary>
  private static bool _States(byte[] header, int width, int height) {
    try {
      var fields = _Parse(header);
      return fields.Width == width && fields.Height == height && fields.Records * RecordSize == header.Length;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static void _Stamp(byte[] header, int width, int height) {
    var span = header.AsSpan();
    var fits = width <= ushort.MaxValue && height <= ushort.MaxValue;
    BinaryPrimitives.WriteUInt16LittleEndian(span[2..], fits ? (ushort)height : (ushort)0);
    BinaryPrimitives.WriteUInt16LittleEndian(span[4..], fits ? (ushort)width : (ushort)0);
    BinaryPrimitives.WriteUInt16LittleEndian(span[6..], BitsPerPixel);
    BinaryPrimitives.WriteUInt16LittleEndian(span[8..], (ushort)(header.Length / RecordSize));
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)width);
  }

  public static RawImage ToRawImage(GouldFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Gray8, PixelData = file.PixelData[..] };
  }

  /// <summary>A file of the picture's greys.</summary>
  public static GouldFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A Gould file needs a picture of at least one pixel.", nameof(image));

    var count = image.Width * image.Height;
    return new() { Width = image.Width, Height = image.Height, PixelData = image.EnsureFormat(PixelFormat.Gray8).PixelData[..count] };
  }
}
