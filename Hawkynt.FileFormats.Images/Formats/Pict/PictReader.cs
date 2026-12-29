using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Pict;

/// <summary>Reads PICT files of both versions from bytes, streams, or file paths.</summary>
public static class PictReader {

  private const int _PREAMBLE_SIZE = 512;
  private const int _PICTURE_SIZE_FIELD = 2;
  private const int _BOUNDING_RECT_SIZE = 8;
  private const int _MIN_FILE_SIZE = _PREAMBLE_SIZE + _PICTURE_SIZE_FIELD + _BOUNDING_RECT_SIZE + 2 + 2 + 2; // preamble + size + rect + version opcode + version arg + end

  public static PictFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PICT file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PictFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static PictFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PictFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _MIN_FILE_SIZE)
      throw new InvalidDataException("Data too small for a valid PICT file.");

    return ReadPicture(data[_PREAMBLE_SIZE..], out _);
  }

  /// <summary>Reads a picture as programs hold it, without the header of a file.</summary>
  /// <param name="data">The picture, from its size on.</param>
  /// <param name="isComplete">Whether everything the picture draws is a raster and is in the result.</param>
  internal static PictFile ReadPicture(ReadOnlySpan<byte> data, out bool isComplete) {
    var reader = new QuickDrawReader(data);
    reader.Skip(_PICTURE_SIZE_FIELD); // the low half of the size, of no use in long pictures
    var frame = reader.Rect();
    if (frame.IsEmpty)
      throw new InvalidDataException($"Invalid PICT bounding rect: {frame.Width}x{frame.Height}.");

    // Version 1 has commands of one byte, version 2 of two that start at even places.
    var isFirstVersion = reader.Remaining >= 2 && data[reader.Position] == (int)PictOpcode.Version && data[reader.Position + 1] == 1;
    if (isFirstVersion)
      reader.Skip(2);

    var canvas = new PictCanvas(frame);
    QuickDrawRegion? clip = null;
    var (foreground, background) = (0x000000, 0xFFFFFF);
    isComplete = false;
    var isWhole = true;
    while (true) {
      if (!isFirstVersion && (reader.Position & 1) != 0 && reader.Remaining > 0)
        reader.Skip(1);

      if (reader.Remaining < (isFirstVersion ? 1 : 2))
        return canvas.ToFile();

      var opcode = isFirstVersion ? reader.U8() : reader.U16();
      switch ((PictOpcode)opcode) {
        case PictOpcode.EndOfPicture:
          isComplete = isWhole && canvas.IsUsed;
          return canvas.ToFile();

        case PictOpcode.ClipRegion:
          clip = QuickDrawRegion.ReadFrom(ref reader);
          break;

        case PictOpcode.ForegroundColor:
          foreground = _Color(ref reader);
          break;

        case PictOpcode.BackgroundColor:
          background = _Color(ref reader);
          break;

        case PictOpcode.OldForegroundColor:
          foreground = _OldColor(reader.U32(), foreground);
          break;

        case PictOpcode.OldBackgroundColor:
          background = _OldColor(reader.U32(), background);
          break;

        case PictOpcode.BitsRect or PictOpcode.BitsRegion or PictOpcode.PackBitsRect or PictOpcode.PackBitsRegion or PictOpcode.DirectBitsRect or PictOpcode.DirectBitsRegion:
          isWhole &= _DrawRaster(ref reader, (PictOpcode)opcode, canvas, clip, foreground, background);
          break;

        case PictOpcode.CompressedQuickTime:
          // The commands behind it only say that QuickTime is needed.
          if (_ReadCompressedQuickTime(data, reader.Position) is { } decoded) {
            isComplete = isWhole && !canvas.IsUsed;
            return decoded;
          }

          isWhole = false;
          reader.Skip(reader.U32());
          break;

        case PictOpcode.Origin:
          isWhole &= reader.U32() == 0;
          break;

        default:
          isWhole &= !_IsDrawing(opcode);
          if (_TrySkipCommand(ref reader, opcode))
            break;

          return canvas.ToFile();
      }
    }
  }

  private static bool _DrawRaster(ref QuickDrawReader reader, PictOpcode opcode, PictCanvas canvas, QuickDrawRegion? clip, int foreground, int background) {
    var isDirect = opcode is PictOpcode.DirectBitsRect or PictOpcode.DirectBitsRegion;
    if (isDirect)
      reader.Skip(4); // an address

    var map = QuickDrawPixMap.ReadFrom(ref reader);
    var colors = isDirect ? null : map.HasColors ? QuickDrawPixMap.ReadColorTable(ref reader) : _TwoColors(background, foreground);
    var (from, to, mode) = (reader.Rect(), reader.Rect(), reader.U16());
    var mask = opcode is PictOpcode.BitsRegion or PictOpcode.PackBitsRegion or PictOpcode.DirectBitsRegion ? QuickDrawRegion.ReadFrom(ref reader) : null;
    if (opcode is PictOpcode.BitsRect or PictOpcode.BitsRegion)
      map = map with { PackType = 1 };

    var raster = colors == null ? PictRaster.ReadDirect(ref reader, map) : PictRaster.ReadIndexed(ref reader, map, colors);
    return canvas.Draw(raster, from, to, mode, clip, mask, background);
  }

  private static byte[] _TwoColors(int zero, int one) {
    var result = new byte[3 * 256];
    (result[0], result[1], result[2]) = ((byte)(zero >> 16), (byte)(zero >> 8), (byte)zero);
    (result[3], result[4], result[5]) = ((byte)(one >> 16), (byte)(one >> 8), (byte)one);
    return result;
  }

  private static int _Color(ref QuickDrawReader reader) {
    var (red, green, blue) = (reader.U16(), reader.U16(), reader.U16());
    return red >> 8 << 16 | green >> 8 << 8 | blue >> 8;
  }

  /// <summary>The eight colours there were before Color QuickDraw.</summary>
  private static int _OldColor(uint value, int otherwise) => value switch {
    33 => 0x000000,
    30 => 0xFFFFFF,
    205 => 0xDD0806,
    341 => 0x006411,
    409 => 0x0000D4,
    273 => 0x02ABEA,
    137 => 0xF20884,
    69 => 0xFCF305,
    _ => otherwise,
  };

  /// <summary>Whether a command puts lines, text or shapes on the paper, which are not drawn here.</summary>
  private static bool _IsDrawing(int opcode) => opcode is >= 0x20 and <= 0x23 or >= 0x28 and <= 0x2B or >= 0x30 and <= 0x8F;

  /// <summary>Fields between the compressed-picture opcode and the image description it carries.</summary>
  /// <remarks>
  /// The payload length, then a version word, a 36-byte transformation matrix, the size and bounds of
  /// a matte, the transfer mode, the source rectangle, the accuracy and the mask size — sixty-eight
  /// bytes of drawing instructions before the description of what is being drawn.
  /// </remarks>
  private const int _QUICKTIME_DESCRIPTION_OFFSET = 4 + 2 + 36 + 4 + 8 + 2 + 8 + 4 + 4;

  /// <summary>The compressor a QuickTime picture names when its data is a JPEG stream.</summary>
  private static ReadOnlySpan<byte> _CompressorJpeg => "jpeg"u8;

  /// <summary>
  /// Reads a picture QuickDraw does not draw itself but hands to a codec, when that codec is one we
  /// have.
  /// </summary>
  /// <remarks>
  /// Two of the three QuickDraw pictures in the corpus are this, and both are JPEG — which the
  /// QuickTime image file reader already had to learn, the same description structure inside a
  /// different container. Returning null leaves the caller to end the picture as it did before, so a
  /// codec we do not have is no worse than it was.
  /// </remarks>
  private static PictFile? _ReadCompressedQuickTime(ReadOnlySpan<byte> data, int offset) {
    var at = offset + _QUICKTIME_DESCRIPTION_OFFSET;
    if (at + 8 > data.Length)
      return null;

    var describedLength = BinaryPrimitives.ReadInt32BigEndian(data[at..]);
    if (describedLength < 8 || at + describedLength > data.Length)
      return null;

    if (!data.Slice(at + 4, 4).SequenceEqual(_CompressorJpeg))
      return null;

    var stream = data[(at + describedLength)..].ToArray();
    var picture = JpegFile.ToRawImage(JpegReader.FromBytes(stream)).EnsureFormat(PixelFormat.Rgb24);

    return new PictFile {
      Width = picture.Width,
      Height = picture.Height,
      BitsPerPixel = 24,
      PixelData = picture.PixelData,
    };
  }

  /// <summary>Steps over a command that is not carried out; false where that leads nowhere, which ends the picture.</summary>
  private static bool _TrySkipCommand(ref QuickDrawReader reader, int opcode) {
    try {
      return _SkipCommand(ref reader, opcode);
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>Steps over a command that is not carried out; false where its length is not known.</summary>
  /// <remarks>The lengths are those of Inside Macintosh: Imaging With QuickDraw, tables A-2 and A-3.</remarks>
  private static bool _SkipCommand(ref QuickDrawReader reader, int opcode) {
    switch (opcode) {
      // A pattern in colour: a kind, the pattern in black and white, then a colour or a pixmap.
      case 0x0012 or 0x0013 or 0x0014:
        _SkipPattern(ref reader);
        return true;

      // A length that counts itself.
      case >= 0x0070 and <= 0x0077 or >= 0x0080 and <= 0x0087:
        reader.Skip(reader.U16() - 2);
        return true;

      // Text behind the place it stands at.
      case 0x0028:
        reader.Skip(4);
        reader.Skip(reader.U8());
        return true;
      case 0x0029 or 0x002A:
        reader.Skip(1);
        reader.Skip(reader.U8());
        return true;
      case 0x002B:
        reader.Skip(2);
        reader.Skip(reader.U8());
        return true;

      // A comment: what kind, then how long.
      case 0x00A1:
        reader.Skip(2);
        reader.Skip(reader.U16());
        return true;

      case >= 0x0024 and <= 0x0027 or >= 0x002C and <= 0x002F or >= 0x0092 and <= 0x0097 or >= 0x009C and <= 0x009F or >= 0x00A2 and <= 0x00AF:
        reader.Skip(reader.U16());
        return true;
      case >= 0x00D0 and <= 0x00FE or >= 0x8100:
        reader.Skip(reader.U32());
        return true;
    }

    var size = opcode switch {
      0x0000 or 0x0017 or 0x0018 or 0x0019 or 0x001C or 0x001E => 0,
      0x0004 => 1,
      0x0003 or 0x0005 or 0x0008 or 0x000D or 0x0011 or 0x0015 or 0x0016 or 0x0023 or 0x00A0 => 2,
      0x0006 or 0x0007 or 0x000B or 0x0021 => 4,
      0x001D or 0x001F or 0x0022 => 6,
      0x0002 or 0x0009 or 0x000A or 0x0010 or 0x0020 => 8,
      >= 0x0030 and <= 0x0037 or >= 0x0040 and <= 0x0047 or >= 0x0050 and <= 0x0057 => 8,
      >= 0x0060 and <= 0x0067 => 12,
      >= 0x0068 and <= 0x006F => 4,
      >= 0x0038 and <= 0x003F or >= 0x0048 and <= 0x004F or >= 0x0058 and <= 0x005F => 0,
      >= 0x0078 and <= 0x007F or >= 0x0088 and <= 0x008F or >= 0x00B0 and <= 0x00CF => 0,
      >= 0x0100 and <= 0x7FFF => (opcode >> 8) * 2,
      >= 0x8000 and <= 0x80FF => 0,
      _ => -1,
    };
    if (size >= 0)
      reader.Skip(size);

    return size >= 0;
  }

  private static void _SkipPattern(ref QuickDrawReader reader) {
    const int RGB_PATTERN = 2;
    var kind = reader.U16();
    reader.Skip(8);
    if (kind == RGB_PATTERN) {
      reader.Skip(6);
      return;
    }

    var map = QuickDrawPixMap.ReadFrom(ref reader);
    PictRaster.ReadIndexed(ref reader, map, QuickDrawPixMap.ReadColorTable(ref reader));
  }
}
