using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// Decodes Esri LERC2 blobs, the payload of TIFF compression 34887 (and of MRF and other rasters).
/// </summary>
/// <remarks>
/// <para>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0, together with the multi-band and no-data handling of its Lerc.cpp and the
/// lossless floating-point mode of its fpl_*.cpp files.
/// </para>
/// <para>
/// A blob holds one band: a header, an RLE-coded validity bit mask, and then the values in one of
/// several layouts: a constant, raw values in one sweep, 8-bit Huffman (plain or delta), the
/// lossless floating-point byte-plane coder, or micro blocks of quantized, bit-stuffed offsets.
/// Several bands are simply concatenated blobs of the same size and type.
/// </para>
/// <para>
/// Values that the reference decoder computes in double precision and then casts to the element
/// type are computed the same way here, so lossy blobs reproduce its output bit for bit.
/// </para>
/// </remarks>
internal static class Lerc2Decoder {
  /// <summary>
  /// Decodes a LERC2 blob and every band blob concatenated after it.
  /// </summary>
  /// <param name="data">The blob bytes (for TIFF: one strip or tile, already inflated if the
  /// LercParameters tag names an additional compression).</param>
  /// <param name="maxBytes">Largest decoded value buffer the caller accepts; checked before
  /// anything is allocated.</param>
  /// <param name="expectedBands">Stop after this many bands; 0 decodes all that are present.</param>
  /// <returns>The decoded raster.</returns>
  /// <exception cref="InvalidDataException">The data is not a supported LERC2 blob or is corrupt.</exception>
  public static Lerc2Image Decode(ReadOnlySpan<byte> data, long maxBytes, int expectedBands = 0) {
    if (!BitConverter.IsLittleEndian)
      throw new PlatformNotSupportedException("LERC2 decoding requires a little-endian platform.");

    if (!_TryReadBlobInfo(data, out var first)) {
      if (data.StartsWith("CntZImage "u8))
        throw new InvalidDataException("LERC1 (CntZImage) blobs are not supported.");

      throw new InvalidDataException("Not a supported LERC2 blob.");
    }

    if (first.Version < 1)
      throw new InvalidDataException("Unsupported LERC2 version.");

    if (first.BlobSize > data.Length)
      throw new InvalidDataException("Truncated LERC2 blob.");

    // Walk the band headers first, as the reference does, so that every size is known and checked
    // before the output is allocated.
    var bandsPresent = 1;
    var anyNoData = first.PassNoDataValues;
    var offset = (long)first.BlobSize;
    var tryNext = first.Version <= 5 || first.BlobsMore > 0;
    while (tryNext && offset < data.Length && _TryReadBlobInfo(data[(int)offset..], out var next)) {
      if (next.Depth != first.Depth || next.Cols != first.Cols || next.Rows != first.Rows || next.DataType != first.DataType)
        throw new InvalidDataException("LERC2 bands differ in size or type.");

      if (offset + next.BlobSize > data.Length)
        throw new InvalidDataException("Truncated LERC2 band.");

      tryNext = next.Version <= 5 || next.BlobsMore > 0;
      anyNoData |= next.PassNoDataValues;
      offset += next.BlobSize;
      ++bandsPresent;
    }

    var bands = expectedBands > 0 ? Math.Min(expectedBands, bandsPresent) : bandsPresent;
    var pixels = (long)first.Cols * first.Rows;
    var bandBytes = pixels * first.Depth * first.ElementSize;
    var totalBytes = bandBytes * bands;
    if (totalBytes > maxBytes || totalBytes > Array.MaxLength)
      throw new InvalidDataException($"LERC2 raster of {totalBytes} bytes exceeds the allowed size.");

    var values = new byte[totalBytes];
    var mask = new byte[pixels * bands];
    var decoder = new Lerc2BandDecoder(first.Cols, first.Rows, first.Depth);

    var pos = 0;
    for (var band = 0; band < bands; ++band) {
      if (pos >= data.Length || !_TryReadBlobInfo(data[pos..], out var header))
        continue;

      if (header.Depth != first.Depth || header.Cols != first.Cols || header.Rows != first.Rows || header.DataType != first.DataType)
        throw new InvalidDataException("LERC2 bands differ in size or type.");

      var bandValues = values.AsSpan((int)(bandBytes * band), (int)bandBytes);
      var bandMask = mask.AsSpan((int)(pixels * band), (int)pixels);
      pos += decoder.DecodeBand(data[pos..], header, bandValues);
      decoder.ExpandMask(bandMask);

      // Only a band with several values per pixel can hold no-data values the mask cannot express;
      // the encoder substituted a value of its own for them, which is mapped back here.
      if (anyNoData && first.Depth > 1 && header.PassNoDataValues)
        _RemapNoData(bandValues, bandMask, header);
    }

    return new(first.Cols, first.Rows, first.Depth, bands, (int)first.DataType, values,
      mask.AsSpan().ContainsAnyExcept((byte)1) ? mask : null);
  }

  /// <summary>Header plus the mask size field, which the reference also requires to call a blob valid.</summary>
  private static bool _TryReadBlobInfo(ReadOnlySpan<byte> data, out Lerc2Header header) {
    if (!Lerc2Header.TryRead(data, out header))
      return false;

    return data.Length - header.Length >= 4 && BinaryPrimitives.ReadInt32LittleEndian(data[header.Length..]) >= 0;
  }

  private static void _RemapNoData(Span<byte> values, ReadOnlySpan<byte> mask, Lerc2Header header) {
    switch (header.DataType) {
      case Lerc2DataType.Char: _RemapNoData(MemoryMarshal.Cast<byte, sbyte>(values), mask, header); break;
      case Lerc2DataType.Byte: _RemapNoData<byte>(values, mask, header); break;
      case Lerc2DataType.Short: _RemapNoData(MemoryMarshal.Cast<byte, short>(values), mask, header); break;
      case Lerc2DataType.UShort: _RemapNoData(MemoryMarshal.Cast<byte, ushort>(values), mask, header); break;
      case Lerc2DataType.Int: _RemapNoData(MemoryMarshal.Cast<byte, int>(values), mask, header); break;
      case Lerc2DataType.UInt: _RemapNoData(MemoryMarshal.Cast<byte, uint>(values), mask, header); break;
      case Lerc2DataType.Float: _RemapNoData(MemoryMarshal.Cast<byte, float>(values), mask, header); break;
      case Lerc2DataType.Double: _RemapNoData(MemoryMarshal.Cast<byte, double>(values), mask, header); break;
    }
  }

  /// <summary>
  /// Replaces the encoder's internal no-data value by the original one in valid pixels.
  /// </summary>
  private static void _RemapNoData<T>(Span<T> values, ReadOnlySpan<byte> mask, Lerc2Header header) where T : unmanaged, INumber<T> {
    var noDataOld = T.CreateTruncating(header.NoDataValue);
    var noDataNew = T.CreateTruncating(header.NoDataValueOriginal);
    if (noDataNew == noDataOld)
      return;

    var depth = header.Depth;
    for (int k = 0, n = 0; k < mask.Length; ++k, n += depth)
      if (mask[k] != 0)
        for (var m = 0; m < depth; ++m)
          if (values[n + m] == noDataOld)
            values[n + m] = noDataNew;
  }
}
