using System;
using System.IO;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>
/// Parses RealVideo 6 pictures: the slice table, the coding-unit trees of each row of 64x64 units, and
/// their coefficients.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/rv60dec.c</c> (LGPL-2.1-or-later). Each row of 64x64 units
/// is one slice with its own byte-aligned bitstream. FFmpeg may decode rows on several threads; the
/// rows are decoded here one after the other, which is the order RealPlayer's decoder and FFmpeg's
/// single-threaded path use.
/// </remarks>
internal static class Rv60SliceDecoder {

  /// <summary>Reads the slice table and decodes every row of the picture into <paramref name="picture"/>.</summary>
  internal static void DecodePicture(Rv60Picture picture, ReadOnlySpan<byte> data, ref Rv60BitReader reader) {
    var rows = picture.UnitsDown;
    Span<int> sizes = rows <= 256 ? stackalloc int[rows] : new int[rows];
    Span<bool> signs = rows <= 256 ? stackalloc bool[rows] : new bool[rows];

    var bits = reader.ReadBits(5) + 1;
    for (var i = 0; i < rows; ++i)
      signs[i] = reader.ReadBit() != 0;

    long last = reader.ReadBits(bits);
    if (last > int.MaxValue)
      throw new InvalidDataException("A RealVideo 6 slice size is out of range.");

    sizes[0] = (int)last;
    for (var i = 1; i < rows; ++i) {
      long difference = reader.ReadBits(bits);
      last = signs[i] ? last + difference : last - difference;
      if (last <= 0 || last > int.MaxValue)
        throw new InvalidDataException($"RealVideo 6 slice {i} states a size of {last} bytes.");

      sizes[i] = (int)last;
    }

    reader.AlignToByte();
    if (reader.IsOverrun)
      throw new InvalidDataException("A RealVideo 6 picture ends inside its slice table.");

    long offset = reader.Position / 8;
    for (var row = 0; row < rows; ++row) {
      if (offset >= data.Length)
        throw new InvalidDataException($"RealVideo 6 slice {row} begins past the end of its picture's {data.Length} bytes.");

      var length = (int)Math.Min(sizes[row], data.Length - offset);
      _DecodeRow(picture, data.Slice((int)offset, length), row);
      offset += sizes[row];
    }
  }

  private static int _QuantiserOffset(ref Rv60BitReader reader, int type) {
    switch (type) {
      case 0:
        return 0;
      case 1: {
        var value = reader.ReadCode012();
        return value != 2 ? value : -1;
      }
      default: {
        if (reader.ReadBit() == 0)
          return 0;

        var value = reader.ReadBits(2);
        return (value & 2) == 0 ? value + 1 : -((value & 1) + 1);
      }
    }
  }

  /// <summary>The quantiser that selects code tables, raised for low quantisers by the picture's rule.</summary>
  internal static int TableQuantiser(int rule, int quantiser) => rule switch {
    0 => quantiser,
    1 => quantiser <= 25 ? quantiser + 5 : quantiser,
    _ => quantiser <= 18 ? quantiser + 10 : quantiser <= 25 ? quantiser + 5 : quantiser,
  };

  private static void _DecodeRow(Rv60Picture picture, ReadOnlySpan<byte> data, int row) {
    var reader = new Rv60BitReader(data);
    var unit = new Rv60CodingUnit();
    var coefficients = new Rv60Coefficients();
    for (var column = 0; column < picture.UnitsAcross; ++column) {
      var quantiser = picture.Header.Quantiser + _QuantiserOffset(ref reader, picture.Header.QuantiserOffsetType);
      if (quantiser is < 0 or >= 64)
        throw new InvalidDataException($"A RealVideo 6 unit's quantiser comes to {quantiser}, outside 0 to 63.");

      var tableQuantiser = TableQuantiser(picture.Header.TableQuantiserRule, quantiser);
      picture.CodedBlocks.AsSpan().Clear();
      picture.SplitPosition = 0;

      _DecodeUnit(picture, unit, coefficients, ref reader, column << 6, row << 6, 6, quantiser, tableQuantiser);

      if (picture.Header.Deblock) {
        picture.SplitPosition = 0;
        picture.DeblockUnit(column << 6, row << 6, 6, quantiser);
      }
    }
  }

  private static Rv60IntraSignal _ReadIntraMode(ref Rv60BitReader reader, out int parameter) {
    if (reader.ReadBit() != 0) {
      parameter = reader.ReadCode012();
      return Rv60IntraSignal.Index;
    }

    parameter = reader.ReadBits(5);
    return Rv60IntraSignal.Mode;
  }

  private static Rv60Motion _ReadMotion(ref Rv60BitReader reader, Rv60Picture picture, int size, Rv60PartitionType partition) {
    if (picture.Header.Type != Rv60PictureType.Bidirectional) {
      var reference = picture.Header.TwoForwardReferences && reader.ReadBit() != 0
        ? Rv60Reference.SecondPrevious
        : Rv60Reference.Previous;
      var x = reader.ReadInterleavedSignedGolomb();
      var y = reader.ReadInterleavedSignedGolomb();
      return new(reference, unchecked((short)x), unchecked((short)y), 0, 0);
    }

    if ((size <= 8 && (size != 8 || partition != Rv60PartitionType.Full)) || reader.ReadBit() != 0) {
      var x = 0;
      var y = 0;
      if (reader.ReadBit() == 0) {
        x = reader.ReadInterleavedSignedGolomb();
        y = reader.ReadInterleavedSignedGolomb();
        return new(Rv60Reference.Previous, unchecked((short)x), unchecked((short)y), 0, 0);
      }

      x = reader.ReadInterleavedSignedGolomb();
      y = reader.ReadInterleavedSignedGolomb();
      return new(Rv60Reference.Next, 0, 0, unchecked((short)x), unchecked((short)y));
    }

    var fx = reader.ReadInterleavedSignedGolomb();
    var fy = reader.ReadInterleavedSignedGolomb();
    var bx = reader.ReadInterleavedSignedGolomb();
    var by = reader.ReadInterleavedSignedGolomb();
    return new(Rv60Reference.PreviousAndNext, unchecked((short)fx), unchecked((short)fy), unchecked((short)bx), unchecked((short)by));
  }

  private static readonly Rv60Reference[] _SkipReferences =
    [Rv60Reference.Skip0, Rv60Reference.Skip1, Rv60Reference.Skip2, Rv60Reference.Skip3];

  private static void _DecodeUnit(
    Rv60Picture picture, Rv60CodingUnit unit, Rv60Coefficients coefficients, ref Rv60BitReader reader,
    int x, int y, int logSize, int quantiser, int tableQuantiser) {
    var size = 1 << logSize;
    if (x >= picture.AlignedWidth || y >= picture.AlignedHeight)
      return;

    var split = x + size > picture.AlignedWidth || y + size > picture.AlignedHeight || (size > 8 && reader.ReadBit() != 0);
    picture.Splits[picture.SplitPosition++] = split;
    if (split) {
      size >>= 1;
      --logSize;
      _DecodeUnit(picture, unit, coefficients, ref reader, x, y, logSize, quantiser, tableQuantiser);
      _DecodeUnit(picture, unit, coefficients, ref reader, x + size, y, logSize, quantiser, tableQuantiser);
      _DecodeUnit(picture, unit, coefficients, ref reader, x, y + size, logSize, quantiser, tableQuantiser);
      _DecodeUnit(picture, unit, coefficients, ref reader, x + size, y + size, logSize, quantiser, tableQuantiser);
      return;
    }

    unit.Place(picture, x, y);
    unit.Type = picture.Header.Type != Rv60PictureType.Intra ? (Rv60CodingUnitType)reader.ReadBits(2) : Rv60CodingUnitType.Intra;

    switch (unit.Type) {
      case Rv60CodingUnitType.Intra:
        unit.Partition = size == 8 && reader.ReadBit() != 0 ? Rv60PartitionType.Quarters : Rv60PartitionType.Full;
        if (unit.Partition == Rv60PartitionType.Quarters)
          for (var i = 0; i < 4; ++i)
            unit.IntraSignal[i] = _ReadIntraMode(ref reader, out unit.IntraParameter[i]);
        else if (size <= 32)
          unit.IntraSignal[0] = _ReadIntraMode(ref reader, out unit.IntraParameter[0]);
        else
          unit.IntraSignal[0] = reader.ReadBit() != 0 ? Rv60IntraSignal.Plane64 : Rv60IntraSignal.Dc64;

        break;

      case Rv60CodingUnitType.InterWithVector: {
        unit.Partition = (Rv60PartitionType)reader.ReadBits(size == 8 ? 2 : 3);
        var parts = Rv60Picture.PartCount(unit.Partition);
        for (var i = 0; i < parts; ++i)
          unit.Motion[i] = _ReadMotion(ref reader, picture, size, unit.Partition);

        break;
      }

      default:
        unit.Partition = Rv60PartitionType.Full;
        unit.Motion[0] = new(_SkipReferences[reader.ReadUnary(3)], 0, 0, 0, 0);
        break;
    }

    picture.Reconstruct(unit, size);

    var splitIntra4x4 = unit.Type == Rv60CodingUnitType.Intra && size == 8 && unit.Partition == Rv60PartitionType.Quarters;
    if (unit.Type == Rv60CodingUnitType.Intra)
      picture.PredictIntra(unit, size);
    else
      picture.PredictInter(unit, size);

    var transform = Rv60Picture.TransformOf(unit, size);
    var isIntra = unit.Type == Rv60CodingUnitType.Intra;
    if (quantiser >= 32)
      throw new InvalidDataException($"A RealVideo 6 unit's quantiser comes to {quantiser}; blocks are coded with 0 to 31 only.");

    var unitPosition = ((x & 63) >> 3) + ((y & 63) >> 3) * 8;
    var target = picture.Target;

    switch (transform) {
      case Rv60Picture.TRANSFORM_4X4: {
        var subset = isIntra ? 0 : 2;
        if (size == 16) {
          var pattern = reader.ReadBit() != 0 ? _ReadPattern16(ref reader, subset, tableQuantiser) : 0;
          if (pattern == 0)
            break;

          coefficients.Read4x4In16x16(ref reader, isIntra, quantiser, tableQuantiser, pattern);
          for (var by = 0; by < 4; ++by)
            for (var bx = 0; bx < 4; ++bx) {
              var i = by * 4 + bx;
              if (((pattern >> i) & 1) == 0)
                continue;

              Rv60Transform.Add4x4(coefficients.Luma.AsSpan(i * 16, 16), target.Luma,
                (y + by * 4) * target.LumaStride + x + bx * 4, target.LumaStride);
              picture.CodedBlocks[unitPosition + (by / 2) * 8 + (bx / 2)] = true;
            }

          for (var by = 0; by < 2; ++by)
            for (var bx = 0; bx < 2; ++bx) {
              var i = by * 2 + bx;
              var at = ((y >> 1) + by * 4) * target.ChromaStride + (x >> 1) + bx * 4;
              if (((pattern >> (16 + i)) & 1) != 0) {
                Rv60Transform.Add4x4(coefficients.Cb.AsSpan(i * 16, 16), target.Cb, at, target.ChromaStride);
                picture.CodedBlocks[unitPosition + by * 8 + bx] = true;
              }

              if (((pattern >> (20 + i)) & 1) != 0) {
                Rv60Transform.Add4x4(coefficients.Cr.AsSpan(i * 16, 16), target.Cr, at, target.ChromaStride);
                picture.CodedBlocks[unitPosition + by * 8 + bx] = true;
              }
            }
        } else {
          var pattern = _ReadPattern8(ref reader, subset, tableQuantiser);
          if (pattern != 0) {
            picture.CodedBlocks[unitPosition] = true;
            coefficients.Read8x8(ref reader, isIntra, quantiser, tableQuantiser, pattern, true);
          }

          for (var i = 0; i < 4; ++i) {
            var xOffset = (i & 1) << 2;
            var yOffset = (i & 2) << 1;
            if (splitIntra4x4)
              picture.PredictIntraQuarter(unit, i);

            if (((pattern >> i) & 1) != 0)
              Rv60Transform.Add4x4(coefficients.Luma.AsSpan(i * 16, 16), target.Luma,
                (y + yOffset) * target.LumaStride + x + xOffset, target.LumaStride);
          }

          var chroma = (y >> 1) * target.ChromaStride + (x >> 1);
          if (((pattern >> 4) & 1) != 0)
            Rv60Transform.Add4x4(coefficients.Cb.AsSpan(0, 16), target.Cb, chroma, target.ChromaStride);
          if (((pattern >> 5) & 1) != 0)
            Rv60Transform.Add4x4(coefficients.Cr.AsSpan(0, 16), target.Cr, chroma, target.ChromaStride);
        }

        break;
      }

      case Rv60Picture.TRANSFORM_8X8: {
        var pattern = _ReadPattern8(ref reader, isIntra ? 1 : 3, tableQuantiser);
        if (pattern == 0)
          break;

        picture.CodedBlocks[unitPosition] = true;
        coefficients.Read8x8(ref reader, isIntra, quantiser, tableQuantiser, pattern, false);
        if ((pattern & 0xF) != 0)
          Rv60Transform.Add8x8(coefficients.Luma.AsSpan(0, 64), target.Luma, y * target.LumaStride + x, target.LumaStride);

        var chroma = (y >> 1) * target.ChromaStride + (x >> 1);
        if (((pattern >> 4) & 1) != 0)
          Rv60Transform.Add4x4(coefficients.Cb.AsSpan(0, 16), target.Cb, chroma, target.ChromaStride);
        if (((pattern >> 5) & 1) != 0)
          Rv60Transform.Add4x4(coefficients.Cr.AsSpan(0, 16), target.Cr, chroma, target.ChromaStride);

        break;
      }

      case Rv60Picture.TRANSFORM_16X16: {
        var subset = isIntra ? 1 : 3;
        var clusters = size >> 4;
        var clusterPattern = reader.ReadBits(clusters * clusters);
        for (var cy = 0; cy < clusters; ++cy)
          for (var cx = 0; cx < clusters; ++cx) {
            if (((clusterPattern >> (cy * clusters + cx)) & 1) == 0)
              continue;

            picture.MarkCluster(unitPosition, cx, cy);
            var pattern = _ReadPattern16(ref reader, subset, tableQuantiser);
            if (pattern == 0)
              continue;

            coefficients.Read16x16(ref reader, isIntra, quantiser, tableQuantiser, pattern);
            picture.AddCluster16(x + cx * 16, y + cy * 16, pattern, coefficients.Luma, coefficients.Cb, coefficients.Cr);
          }

        break;
      }
    }
  }

  private static int _ReadPattern8(ref Rv60BitReader reader, int subset, int tableQuantiser)
    => Rv60CodeBooks.CodedBlockPattern[Rv60Tables.QuantiserToSet[tableQuantiser], 0, subset].Read(ref reader);

  private static int _ReadPattern16(ref Rv60BitReader reader, int subset, int tableQuantiser) {
    var set = Rv60Tables.QuantiserToSet[tableQuantiser];
    var books = Rv60CodeBooks.CodedBlockPattern;
    var s0 = books[set, subset, 0].Read(ref reader);
    var s1 = books[set, subset, 1].Read(ref reader);
    var s2 = books[set, subset, 2].Read(ref reader);
    var s3 = books[set, subset, 3].Read(ref reader);
    return Rv60Coefficients.CombinePattern16(s0, s1, s2, s3);
  }
}
