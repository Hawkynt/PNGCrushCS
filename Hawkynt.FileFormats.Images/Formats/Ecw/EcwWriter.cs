using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace FileFormat.Ecw;

/// <summary>Writes ECW files in the version the picture has.</summary>
public static class EcwWriter {

  // What version 3 states before the sizes and behind the ratio; no meaning is known for it.
  private static ReadOnlySpan<byte> _ImageHeaderStart => [1, 1];
  private const int _IMAGE_HEADER_LENGTH = 43;
  private const int _IMAGE_HEADER_EIGHT = 24;

  private const int _TABLE_ENTRY = 12;

  public static byte[] ToBytes(EcwFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Version == EcwFile.BoxVersion ? _WithBoxes(file) : _WithHeader(file);
  }

  private static byte[] _WithHeader(EcwFile file) {
    if (file is not { ActualRatio: null, CompressionDate: null, Company: null, MetadataXml: null })
      throw new InvalidDataException("Only version 3 of ECW holds a description and where a file comes from.");

    using MemoryStream result = new();
    var header = new byte[file.Version == 1 ? EcwHeader.ShortLength : EcwHeader.Length];
    header[0] = EcwHeader.Magic;
    header[EcwHeader.Version] = (byte)file.Version;
    header[EcwHeader.Version + 1] = 1;
    header[EcwHeader.ColourModel] = (byte)file.ColourModel;
    header[EcwHeader.StageCount] = (byte)file.Stages.Length;
    header[EcwHeader.SubbandCount] = EcwStage.SubbandCount;
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(EcwHeader.Width), file.Width);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(EcwHeader.Height), file.Height);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(EcwHeader.BandCount), (ushort)file.BandCount);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(EcwHeader.Divisor), (ushort)file.Divisor);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(EcwHeader.TileWidth), (ushort)file.TileWidth);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(EcwHeader.TileHeight), (ushort)file.TileHeight);
    if (file.Version > 1) {
      BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(EcwHeader.TargetRatio), (ushort)file.TargetRatio);
      EcwHeader.WritePlace(header, file.Place);
    }

    result.Write(header);
    _WriteStages(result, file);

    var tiles = _PackTiles(file);
    var directory = new byte[4 + 1 + 8 * (tiles.Length + 1)];
    BinaryPrimitives.WriteInt32BigEndian(directory, directory.Length - 4);
    directory[4] = (byte)EcwEncoding.Raw;
    var offset = 0L;
    for (var i = 0; i < tiles.Length; ++i)
      BinaryPrimitives.WriteInt64LittleEndian(directory.AsSpan(5 + 8 * (i + 1)), offset += tiles[i].Length);

    result.Write(directory);
    foreach (var tile in tiles)
      result.Write(tile);

    return result.ToArray();
  }

  private static byte[] _WithBoxes(EcwFile file) {
    using MemoryStream result = new();
    result.Write(EcwBox.Signature);
    _WriteBox(result, "ftyp", [.. "ecw "u8, 0, 0, 0, 3, .. "ecw ECW3"u8]);

    using (MemoryStream header = new()) {
      _WriteBox(header, EcwBox.ImageHeader, _ImageHeader(file));
      var depths = new byte[file.BandCount];
      for (var band = 0; band < depths.Length; ++band)
        depths[band] = (byte)(file.DepthOf(band) - 1);

      _WriteBox(header, EcwBox.Depths, depths);
      if (file.AlphaBand is { } alpha)
        _WriteBox(header, EcwBox.Channels, _Channels(file.BandCount, alpha));

      _WriteBox(result, EcwBox.Header, header.ToArray());
    }

    var hasTags = file.GeoTags.Length > 0 && EcwGeoTags.Read(file.GeoTags) == file.Place;
    if (hasTags || file.Place != EcwPlace.None)
      _WriteBox(result, EcwBox.GeoTags, hasTags ? file.GeoTags : EcwGeoTags.Write(file.Place));

    using (MemoryStream picture = new()) {
      _WriteStages(picture, file);
      var tiles = _PackTiles(file);
      var table = new byte[5 + _TABLE_ENTRY * tiles.Length];

      // ERDAS's library states one entry more than there is.
      BinaryPrimitives.WriteInt32BigEndian(table, _TABLE_ENTRY * (tiles.Length + 1));
      table[4] = (byte)EcwEncoding.Raw;
      var start = result.Length + EcwBox.LongHeadLength + picture.Length + table.Length;
      for (var i = 0; i < tiles.Length; start += tiles[i++].Length) {
        var entry = table.AsSpan(5 + _TABLE_ENTRY * i);
        BinaryPrimitives.WriteInt64LittleEndian(entry, start);
        BinaryPrimitives.WriteInt32LittleEndian(entry[8..], tiles[i].Length);
      }

      picture.Write(table);
      foreach (var tile in tiles)
        picture.Write(tile);

      var head = new byte[EcwBox.LongHeadLength];
      BinaryPrimitives.WriteInt32BigEndian(head, 1);
      Encoding.Latin1.GetBytes(EcwBox.Codestream, head.AsSpan(4));
      BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(8), head.Length + picture.Length);
      result.Write(head);
      picture.WriteTo(result);
    }

    if (file.ActualRatio != null || file.CompressionDate != null || file.Company != null)
      _WriteBox(result, EcwBox.Origin, _Origin(file));

    if (file.MetadataXml is { } xml) {
      var content = new byte[4 + Encoding.UTF8.GetByteCount(xml)];
      BinaryPrimitives.WriteInt32BigEndian(content, content.Length - 4);
      Encoding.UTF8.GetBytes(xml, content.AsSpan(4));
      _WriteBox(result, EcwBox.Metadata, content);
    }

    return result.ToArray();
  }

  private static byte[] _ImageHeader(EcwFile file) {
    var result = new byte[_IMAGE_HEADER_LENGTH];
    _ImageHeaderStart.CopyTo(result);
    result[EcwBox.ColourModel] = (byte)file.ColourModel;
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(EcwBox.Height), file.Height);
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(EcwBox.Width), file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(EcwBox.BandCount), (ushort)file.BandCount);
    result[EcwBox.StageCount] = (byte)file.Stages.Length;
    result[EcwBox.SubbandCount] = EcwStage.SubbandCount;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(EcwBox.TileWidth), (ushort)file.TileWidth);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(EcwBox.TileHeight), (ushort)file.TileHeight);
    result[EcwBox.Depth] = (byte)(file.DepthOf(0) - 1);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(EcwBox.TargetRatio), (ushort)file.TargetRatio);
    result[_IMAGE_HEADER_EIGHT] = 8;
    return result;
  }

  private static byte[] _Channels(int bandCount, int alpha) {
    var result = new byte[2 + 6 * bandCount];
    BinaryPrimitives.WriteUInt16BigEndian(result, (ushort)bandCount);
    for (var band = 0; band < bandCount; ++band) {
      var entry = result.AsSpan(2 + 6 * band);
      BinaryPrimitives.WriteUInt16BigEndian(entry, (ushort)band);
      BinaryPrimitives.WriteUInt16BigEndian(entry[2..], (ushort)(band == alpha ? EcwBox.OpacityChannel : 0));

      // Colours count from one; opacity belongs to the whole picture.
      BinaryPrimitives.WriteUInt16BigEndian(entry[4..], (ushort)(band == alpha ? 0 : band + 1));
    }

    return result;
  }

  private static byte[] _Origin(EcwFile file) {
    var date = Encoding.Latin1.GetBytes(file.CompressionDate ?? "");
    if (date.Length > byte.MaxValue)
      throw new InvalidDataException("The date of an ECW file has at most 255 characters.");

    var company = Encoding.UTF8.GetBytes(file.Company ?? "");
    var result = new byte[4 + 1 + date.Length + 4 + company.Length];
    BinaryPrimitives.WriteSingleBigEndian(result, file.ActualRatio ?? 0);
    result[4] = (byte)date.Length;
    date.CopyTo(result, 5);
    BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(5 + date.Length), company.Length);
    company.CopyTo(result, 9 + date.Length);
    return result;
  }

  private static void _WriteBox(Stream target, string type, ReadOnlySpan<byte> content) {
    Span<byte> header = stackalloc byte[8];
    BinaryPrimitives.WriteInt32BigEndian(header, 8 + content.Length);
    Encoding.Latin1.GetBytes(type, header[4..]);
    target.Write(header);
    target.Write(content);
  }

  private static void _WriteStages(Stream target, EcwFile file) {
    var record = new byte[9 + 4 * file.BandCount];
    for (var i = 0; i < file.Stages.Length; ++i) {
      var stage = file.Stages[i];
      record[0] = (byte)i;
      BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(1), stage.Width);
      BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(5), stage.Height);
      for (var band = 0; band < stage.Steps.Length; ++band)
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(9 + 4 * band), stage.Steps[band]);

      target.Write(record);
    }
  }

  private static byte[][] _PackTiles(EcwFile file) {
    List<(int Stage, int Left, int Top)> places = [];
    for (var i = 0; i < file.Stages.Length; ++i)
      for (var y = 0; y < file.Stages[i].Height; y += file.TileHeight)
      for (var x = 0; x < file.Stages[i].Width; x += file.TileWidth)
        places.Add((i, x, y));

    var result = new byte[places.Count][];
    Parallel.For(0, result.Length, i => result[i] = _PackTile(file, places[i].Stage, places[i].Left, places[i].Top));
    return result;
  }

  private static byte[] _PackTile(EcwFile file, int stageIndex, int left, int top) {
    var stage = file.Stages[stageIndex];
    var firstSubband = stageIndex == 0 ? 0 : 1;
    var width = Math.Min(file.TileWidth, stage.Width - left);
    var height = Math.Min(file.TileHeight, stage.Height - top);
    var coefficients = new short[width * height];
    var streams = new byte[file.BandCount * (EcwStage.SubbandCount - firstSubband)][];
    for (var i = 0; i < streams.Length; ++i) {
      var (band, subband) = Math.DivRem(i, EcwStage.SubbandCount - firstSubband);
      for (var y = 0; y < height; ++y) {
        var row = stage.Row(band * EcwStage.SubbandCount + subband + firstSubband, top + y);
        if (row.IsEmpty)
          coefficients.AsSpan().Clear();
        else
          row.Slice(left, width).CopyTo(coefficients.AsSpan(y * width));
      }

      streams[i] = EcwStreamEncoder.Encode(coefficients);
    }

    using MemoryStream result = new();
    Span<byte> offset = stackalloc byte[4];
    var start = 0;
    for (var i = 0; i < streams.Length - 1; ++i) {
      BinaryPrimitives.WriteInt32BigEndian(offset, start += streams[i].Length);
      result.Write(offset);
    }

    foreach (var stream in streams)
      result.Write(stream);

    return result.ToArray();
  }
}
