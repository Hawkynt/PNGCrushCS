using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>The picture coding type a RealVideo 3/4 slice states.</summary>
internal enum Rv34PictureType {
  Intra = 1,
  Predicted = 2,
  Bidirectional = 3,
}

/// <summary>What one RealVideo 3 or 4 slice header says.</summary>
/// <param name="Type">The picture type; the bitstream's 0 and 1 both mean intra.</param>
/// <param name="Quant">The quantiser, 0 to 31.</param>
/// <param name="VlcSet">RealVideo 4's code-set modifier (always zero for RealVideo 3).</param>
/// <param name="Pts">The 13-bit timestamp, used to weight B pictures.</param>
/// <param name="Width">The coded width.</param>
/// <param name="Height">The coded height.</param>
/// <param name="Start">The macroblock the slice begins at.</param>
internal readonly record struct Rv34SliceHeader(
  Rv34PictureType Type, int Quant, int VlcSet, int Pts, int Width, int Height, int Start) {

  /// <summary><c>ff_rv34_get_start_offset</c>: the start macroblock is coded in as few bits as the picture size needs.</summary>
  internal static int ReadStart(ref Rv34BitReader reader, int macroblocks) {
    int i;
    for (i = 0; i < 5; ++i)
      if (Rv34Tables.MbMaxSizes[i] >= macroblocks - 1)
        break;

    return reader.Read(Rv34Tables.MbBitsSizes[i]);
  }

  /// <summary>The number of bits <see cref="ReadStart"/> reads for a picture of <paramref name="macroblocks"/>.</summary>
  internal static int StartBits(int macroblocks) {
    int i;
    for (i = 0; i < 5; ++i)
      if (Rv34Tables.MbMaxSizes[i] >= macroblocks - 1)
        break;

    return Rv34Tables.MbBitsSizes[i];
  }

  /// <summary><c>rv40_parse_slice_header</c>.</summary>
  /// <param name="reader">The slice, at its first bit.</param>
  /// <param name="currentWidth">The size in force, which a P or B slice may keep by saying so.</param>
  /// <param name="currentHeight">See <paramref name="currentWidth"/>.</param>
  /// <returns>Null when the header is malformed.</returns>
  internal static Rv34SliceHeader? ReadRv40(ref Rv34BitReader reader, int currentWidth, int currentHeight) {
    if (reader.ReadBit() != 0)
      return null;

    var type = reader.Read(2);
    if (type == 1)
      type = 0;
    var quant = reader.Read(5);
    if (reader.Read(2) != 0)
      return null;
    var vlcSet = reader.Read(2);
    reader.Skip(1);
    var pts = reader.Read(13);

    int width = currentWidth, height = currentHeight;
    if (type == 0 || reader.ReadBit() == 0) {
      var w = _Dimension(ref reader, Rv40Tables.StandardWidths);
      var h = _Dimension(ref reader, Rv40Tables.StandardHeights);
      if (w < 0 || h < 0)
        return null;
      (width, height) = (w, h);
    }

    if (!_IsAcceptableSize(width, height))
      return null;

    var macroblocks = ((width + 15) >> 4) * ((height + 15) >> 4);
    var start = ReadStart(ref reader, macroblocks);
    return new(type == 0 ? Rv34PictureType.Intra : (Rv34PictureType)type, quant, vlcSet, pts, width, height, start);
  }

  /// <summary><c>get_dimension</c>: a 3-bit index into the standard sizes, or an escaped multiple of four.</summary>
  private static int _Dimension(ref Rv34BitReader reader, int[] standard) {
    var t = reader.Read(3);
    var value = standard[t];
    if (value < 0)
      value = standard[reader.ReadBit() - value];
    if (value == 0) {
      do {
        if (reader.BitsLeft < 8)
          return -1;
        t = reader.Read(8);
        value += t << 2;
      } while (t == 0xFF);
    }

    return value;
  }

  /// <summary><c>rv30_parse_slice_header</c>.</summary>
  /// <param name="reader">The slice, at its first bit.</param>
  /// <param name="maxRpr">The highest size index the stream's private data lists.</param>
  /// <param name="privateData">The stream's private data, whose bytes 8 onward hold the size table.</param>
  /// <param name="originalWidth">The container's size, which size index zero stands for.</param>
  /// <param name="originalHeight">See <paramref name="originalWidth"/>.</param>
  internal static Rv34SliceHeader? ReadRv30(
    ref Rv34BitReader reader, int maxRpr, ReadOnlySpan<byte> privateData, int originalWidth, int originalHeight) {
    if (reader.Read(3) != 0)
      return null;

    var type = reader.Read(2);
    if (type == 1)
      type = 0;
    if (reader.ReadBit() != 0)
      return null;
    var quant = reader.Read(5);
    reader.Skip(1);
    var pts = reader.Read(13);
    var rpr = reader.Read(RprBits(maxRpr));

    int width, height;
    if (rpr != 0) {
      if (rpr > maxRpr || privateData.Length < rpr * 2 + 8)
        return null;
      width = privateData[6 + rpr * 2] << 2;
      height = privateData[7 + rpr * 2] << 2;
    } else {
      width = originalWidth;
      height = originalHeight;
    }

    if (!_IsAcceptableSize(width, height))
      return null;

    var macroblocks = ((width + 15) >> 4) * ((height + 15) >> 4);
    var start = ReadStart(ref reader, macroblocks);
    reader.Skip(1);
    return new(type == 0 ? Rv34PictureType.Intra : (Rv34PictureType)type, quant, 0, pts, width, height, start);
  }

  /// <summary><c>av_log2(max_rpr) + 1</c>.</summary>
  internal static int RprBits(int maxRpr) {
    var log = 0;
    while ((maxRpr >> (log + 1)) != 0)
      ++log;
    return log + 1;
  }

  /// <summary>The largest picture accepted: 4096x4096, far past any RealVideo stream, and small enough to allocate.</summary>
  internal const int MaxDimension = 4096;

  private static bool _IsAcceptableSize(int width, int height)
    => width > 0 && height > 0 && width <= MaxDimension && height <= MaxDimension;
}
