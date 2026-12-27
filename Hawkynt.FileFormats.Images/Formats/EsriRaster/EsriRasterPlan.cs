using System;
using System.IO;

namespace FileFormat.EsriRaster;

/// <summary>Where every sample of a raster lies in its data file, in bits.</summary>
/// <param name="Bits">How many bits a sample has.</param>
/// <param name="StoredBits">How many bits it takes, which is more in the files GDAL writes with fewer than eight.</param>
/// <param name="Type">What the samples are.</param>
/// <param name="Start">Where the first sample is.</param>
/// <param name="ColumnStep">How far it is from one column to the next.</param>
/// <param name="RowStep">How far it is from one row to the next.</param>
/// <param name="BandStep">How far it is from one band to the next.</param>
internal readonly record struct EsriRasterPlan(int Bits, int StoredBits, EsriRasterSampleType Type, long Start, long ColumnStep, long RowStep, long BandStep) {

  /// <summary>Works out how the data of a file is laid out.</summary>
  /// <param name="header">What the header says.</param>
  /// <param name="size">How many bytes the data file has.</param>
  /// <param name="isFloatGrid">Whether its name ends in <c>.flt</c>, which stands for floating-point numbers where the header is silent.</param>
  public static EsriRasterPlan For(EsriRasterHeader header, long size, bool isFloatGrid) {
    var (bits, type) = _SampleOf(header, size, isFloatGrid);
    if ((long)header.Columns * header.Rows > Array.MaxLength)
      throw new InvalidDataException($"The Esri raster header states {header.Columns}x{header.Rows} cells, more than a picture can have.");

    // GDAL up to at least 3.12 states fewer than eight bits, and row sizes to match, for samples it then stores
    // one to a byte. Only the size of the file gives that away.
    var tight = _Strides(header, bits, false);
    var stated = _Strides(header, bits, true);
    if (bits < 8 && size - header.SkipBytes == (Int128)header.Columns * header.Rows * header.Bands && _Whole(header, stated) != size && _Whole(header, tight) != size)
      return _Make(header, bits, 8, type, _Strides(header, 8, false));

    // GDAL never looks at the row sizes of samples with whole bytes, so wrong ones go unnoticed. Those that
    // reach beyond the file are wrong.
    if (_Needed(header, bits, stated) <= size)
      return _Make(header, bits, bits, type, stated);
    if (_Needed(header, bits, tight) is var needed && needed <= size)
      return _Make(header, bits, bits, type, tight);

    throw new InvalidDataException($"The Esri raster is cut off: {header.Columns}x{header.Rows} cells in {header.Bands} band(s) of {bits} bits take {needed} bytes, and the data file has {size}.");
  }

  private static (int Bits, EsriRasterSampleType Type) _SampleOf(EsriRasterHeader header, long size, bool isFloatGrid) {
    var bits = header.BitsPerSample;
    var type = header.SampleType;
    if (bits == null && type == null)
      switch (size / header.Columns / header.Rows / header.Bands) {
        case 2:
          bits = 16;
          break;
        case 4:
          return (32, EsriRasterSampleType.Float);
        case > 4:
          throw new InvalidDataException($"The Esri raster header does not state NBITS, and the {size} bytes of the data are too many for any it could have.");
      }

    if (type == null && isFloatGrid && bits is null or 32)
      type = EsriRasterSampleType.Float;

    // Data with a negative marker has negative numbers: WorldClim's headers leave it at that.
    if (type == null && header.NoData < 0)
      type = EsriRasterSampleType.Signed;

    return (bits ?? (type == EsriRasterSampleType.Float ? 32 : 8), type ?? EsriRasterSampleType.Unsigned);
  }

  /// <summary>Bytes from row to row and from band to band, the latter in bits because the bands of a pixel need not be whole bytes.</summary>
  private static (Int128 Row, Int128 BandBits) _Strides(EsriRasterHeader header, int bits, bool asStated) {
    static Int128 Bytes(Int128 count) => (count + 7) / 8;
    static Int128 AtLeast(long? stated, Int128 needed) => stated is { } value && value > needed ? value : needed;

    switch (header.Layout) {
      case EsriRasterLayout.Bip: {
        var row = Bytes((Int128)header.Columns * header.Bands * bits);
        return (asStated ? AtLeast(header.TotalRowBytes, row) : row, bits);
      }
      case EsriRasterLayout.Bsq: {
        var row = Bytes((Int128)header.Columns * bits);
        if (asStated)
          row = AtLeast(header.TotalRowBytes, row);

        return (row, (row * header.Rows + (asStated ? header.BandGapBytes : 0)) * 8);
      }
      default: {
        var band = Bytes((Int128)header.Columns * bits);
        if (asStated)
          band = AtLeast(header.BandRowBytes, band);

        return (asStated ? AtLeast(header.TotalRowBytes, band * header.Bands) : band * header.Bands, band * 8);
      }
    }
  }

  /// <summary>How large a file is that has nothing after its last row.</summary>
  private static Int128 _Whole(EsriRasterHeader header, (Int128 Row, Int128 BandBits) strides)
    => header.SkipBytes + strides.Row * header.Rows + (header.Layout == EsriRasterLayout.Bsq ? strides.BandBits / 8 * (header.Bands - 1) : 0);

  /// <summary>Where the last sample ends; what a row has to spare may be missing after the last.</summary>
  private static Int128 _Needed(EsriRasterHeader header, int bits, (Int128 Row, Int128 BandBits) strides) {
    var column = header.Layout == EsriRasterLayout.Bip ? (Int128)bits * header.Bands : bits;
    return header.SkipBytes + strides.Row * (header.Rows - 1) + (strides.BandBits * (header.Bands - 1) + column * (header.Columns - 1) + bits + 7) / 8;
  }

  private static EsriRasterPlan _Make(EsriRasterHeader header, int bits, int storedBits, EsriRasterSampleType type, (Int128 Row, Int128 BandBits) strides)
    => new(bits, storedBits, type, header.SkipBytes * 8, header.Layout == EsriRasterLayout.Bip ? (long)storedBits * header.Bands : storedBits, (long)strides.Row * 8, (long)strides.BandBits);
}
