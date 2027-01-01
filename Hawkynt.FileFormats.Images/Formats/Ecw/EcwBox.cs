using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Ecw;

/// <summary>The boxes of version 3, built as those of JPEG 2000 and MP4.</summary>
internal static class EcwBox {

  public const string Header = "ecwh";
  public const string ImageHeader = "ihdr";
  public const string Depths = "bpcc";
  public const string Channels = "cdef";
  public const string GeoTags = "gtif";
  public const string Codestream = "ecwc";

  /// <summary>How well the picture was packed, when, and by which company.</summary>
  public const string Origin = "autf";

  /// <summary>A description in XML.</summary>
  public const string Metadata = "meta";

  /// <summary>The kind of a channel that holds opacity.</summary>
  public const int OpacityChannel = 1;

  // Within the image header.
  public const int ColourModel = 2;
  public const int Height = 3;
  public const int Width = 7;
  public const int BandCount = 11;
  public const int StageCount = 13;
  public const int SubbandCount = 14;
  public const int TileWidth = 15;
  public const int TileHeight = 17;
  public const int Depth = 19;
  public const int TargetRatio = 20;
  public const int ImageHeaderLength = 22;

  /// <summary>Length of the head of a box whose length takes 64 bits, as that of the picture always does.</summary>
  public const int LongHeadLength = 16;

  /// <summary>The box every file of version 3 starts with.</summary>
  public static ReadOnlySpan<byte> Signature => [0, 0, 0, 16, (byte)'e', (byte)'c', (byte)'w', (byte)' ', 0x0A, 0x0D, 0x87, 0x0A, 0, 0, 0, 3];

  /// <summary>Finds the box at a position and moves the position behind it.</summary>
  public static bool TryRead(ReadOnlySpan<byte> data, ref int position, out string type, out Range content) {
    type = "";
    content = default;
    var rest = data[position..];
    if (rest.Length < 8)
      return false;

    long length = BinaryPrimitives.ReadUInt32BigEndian(rest);
    type = Encoding.Latin1.GetString(rest.Slice(4, 4));
    var start = 8;
    if (length == 0)
      length = rest.Length;
    else if (length == 1 && rest.Length >= LongHeadLength) {
      length = BinaryPrimitives.ReadInt64BigEndian(rest[8..]);
      start = LongHeadLength;
    }

    if (length < start || length > rest.Length)
      throw new InvalidDataException("A box of an ECW file ends outside the file.");

    content = (position + start)..(position + (int)length);
    position += (int)length;
    return true;
  }
}
