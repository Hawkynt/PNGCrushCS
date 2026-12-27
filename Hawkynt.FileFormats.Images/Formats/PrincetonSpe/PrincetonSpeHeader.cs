using System;
using System.Buffers.Binary;

namespace FileFormat.PrincetonSpe;

/// <summary>Where the fields the reader and writer need lie in the 4100-byte SPE header, all little-endian.</summary>
/// <remarks>Offsets of Tables 2 and 3 and Appendix A of the SPE 3.0 manual.</remarks>
internal static class PrincetonSpeHeader {

  /// <summary>Size of the header; the data starts after it.</summary>
  public const int Size = 4100;

  // 16u: CCD width and height (set to xdim and ydim for legacy reasons).
  public const int XDimDet = 6;
  public const int YDimDet = 18;
  // 10 chars: the date of the experiment, "ddMmmyyyy".
  public const int Date = 20;
  public const int DateLength = 10;
  // 16s: set to -1.
  public const int NoScan = 34;
  // 16u: width of a frame.
  public const int XDim = 42;
  // 16s: the datatype.
  public const int DataType = 108;
  // 7 chars each: local and UTC time of the experiment, "hhmmss".
  public const int TimeLocal = 172;
  public const int TimeUtc = 179;
  public const int TimeLength = 7;
  // 80 chars each, five of them.
  public const int Comments = 200;
  public const int CommentLength = 80;
  public const int CommentCount = 5;
  // 16u: height of a frame.
  public const int YDim = 656;
  // 16s: set to 1.
  public const int Scramble = 658;
  // 32s: set to -1.
  public const int LNoScan = 664;
  // 64u: where the XML footer starts.
  public const int XmlFooterOffset = 678;
  // 32s: number of frames.
  public const int NumFrames = 1446;
  // 32f: the version.
  public const int FileHeaderVersion = 1992;
  // 32s: 0x01234567.
  public const int WinViewId = 2996;
  public const int WinViewIdValue = 0x01234567;
  // 16s: 0x5555.
  public const int LastValue = 4098;
  public const short LastValueValue = 0x5555;

  public static short Short(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadInt16LittleEndian(h[at..]);
  public static ushort UShort(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadUInt16LittleEndian(h[at..]);
  public static int Int(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadInt32LittleEndian(h[at..]);
  public static ulong ULong(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadUInt64LittleEndian(h[at..]);
  public static float Float(ReadOnlySpan<byte> h, int at) => BinaryPrimitives.ReadSingleLittleEndian(h[at..]);

  /// <summary>The text of a fixed field, up to its first NUL.</summary>
  public static string Text(ReadOnlySpan<byte> h, int at, int length) {
    var field = h.Slice(at, length);
    var end = field.IndexOf((byte)0);
    return System.Text.Encoding.Latin1.GetString(end < 0 ? field : field[..end]).TrimEnd();
  }

  /// <summary>Whether the header has the fields SPE 2.x readers need.</summary>
  public static bool HasLegacyFields(ReadOnlySpan<byte> h) => Int(h, WinViewId) == WinViewIdValue && UShort(h, XDim) > 0 && UShort(h, YDim) > 0;
}
