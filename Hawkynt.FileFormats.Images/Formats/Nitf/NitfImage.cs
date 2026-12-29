using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Nitf;

/// <summary>One image segment of a NITF file: what its subheader says, and its samples.</summary>
public sealed class NitfImage {

  private readonly ReadOnlyMemory<byte> _file;
  private readonly WeakReference<NitfRaster?> _raster = new(null);

  private NitfImage(ReadOnlyMemory<byte> file) => this._file = file;

  /// <summary>The bytes of the segment behind its subheader.</summary>
  public ReadOnlyMemory<byte> Data { get; private init; }

  /// <summary>The file that the image is in, into which the tables of CADRG and CIB images point.</summary>
  internal ReadOnlyMemory<byte> File => this._file;

  /// <summary>The version of the file.</summary>
  public NitfVersion Version { get; private init; }

  /// <summary>How many columns there are.</summary>
  public int Width { get; private init; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; private init; }

  /// <summary>What the subheader says about each band.</summary>
  public IReadOnlyList<NitfBand> Bands { get; private init; } = [];

  /// <summary>How many bits a sample is stored in (NBPP).</summary>
  public int BitsPerSample { get; private init; }

  /// <summary>How many of these bits are used (ABPP).</summary>
  public int SignificantBits { get; private init; }

  /// <summary>Whether the bits that are used are the upper ones (PJUST).</summary>
  public bool IsLeftJustified { get; private init; }

  /// <summary>What the samples are.</summary>
  public NitfSampleType SampleType { get; private init; }

  /// <summary>What the samples are packed with.</summary>
  public NitfCompression Compression { get; private init; }

  /// <summary>The name of what the samples are packed with (IC), such as <c>NC</c> or <c>M3</c>.</summary>
  public string CompressionCode { get; private init; } = "NC";

  /// <summary>How strongly they are packed (COMRAT), or nothing.</summary>
  public string CompressionRate { get; private init; } = "";

  /// <summary>In which order the samples of several bands follow each other.</summary>
  public NitfInterleave Interleave { get; private init; }

  /// <summary>How wide a block is.</summary>
  public int BlockWidth { get; private init; }

  /// <summary>How high a block is.</summary>
  public int BlockHeight { get; private init; }

  /// <summary>How many blocks lie side by side.</summary>
  public int BlocksPerRow { get; private init; }

  /// <summary>How many blocks lie one below the other.</summary>
  public int BlocksPerColumn { get; private init; }

  /// <summary>What the image shows (IREP), such as <c>MONO</c>, <c>RGB</c>, <c>RGB/LUT</c>, <c>YCbCr601</c> or <c>MULTI</c>.</summary>
  public string Representation { get; private init; } = "";

  /// <summary>What kind of image it is (ICAT), such as <c>VIS</c>, <c>SAR</c> or <c>MAP</c>.</summary>
  public string Category { get; private init; } = "";

  /// <summary>The short name of the image (IID1).</summary>
  public string Id { get; private init; } = "";

  /// <summary>The long name of the image (IID2, or ITITLE).</summary>
  public string Title { get; private init; } = "";

  /// <summary>When the image was taken (IDATIM), in the digits of the file.</summary>
  public string Date { get; private init; } = "";

  /// <summary>Where the image comes from (ISORCE).</summary>
  public string Source { get; private init; } = "";

  /// <summary>How the image is classified, such as <c>U</c> for unclassified.</summary>
  public char Classification { get; private init; }

  /// <summary>Comments in lines of up to 80 characters.</summary>
  public IReadOnlyList<string> Comments { get; private init; } = [];

  /// <summary>The extensions of the image.</summary>
  public IReadOnlyList<NitfExtension> Extensions { get; private init; } = [];

  /// <summary>In which system the corners are given (ICORDS), as NITF 2.1 has it, or a space where they are not.</summary>
  public char CornerSystem { get; private init; } = ' ';

  /// <summary>The 60 characters the subheader gives the corners in (IGEOLO), or nothing.</summary>
  public string CornerText { get; private init; } = "";

  private NitfPlace? _Place => field ??= NitfPlace.Of(this);

  /// <summary>
  /// Longitude or easting and latitude or northing of the upper left, the upper right, the lower right and the lower
  /// left corner, or <c>null</c> where the image does not say where it lies.
  /// </summary>
  public IReadOnlyList<(double X, double Y)>? Corners => this._Place?.Corners;

  /// <summary>
  /// The six terms that lead from pixels to coordinates, as GDAL orders them, or <c>null</c> where the corners do not
  /// form a parallelogram.
  /// </summary>
  public IReadOnlyList<double>? GeoTransform => this._Place?.GeoTransform;

  /// <summary>The coordinate system of the corners, such as <c>EPSG:4326</c>, or <c>null</c>.</summary>
  public string? CoordinateSystem => this._Place?.CoordinateSystem;

  /// <summary>Whether a table says which blocks are not there and which value stands for no pixel (NM, M1 to M8).</summary>
  public bool HasMask => this.CompressionCode.Contains('M');

  /// <summary>Why the samples cannot be read, or <c>null</c> where they can.</summary>
  public string? Refusal { get; private init; }

  /// <summary>The samples of a band, row by row, as they are stored: tables are not applied, pixels that are not there are <see cref="double.NaN"/>.</summary>
  /// <param name="band">Which band, from 0.</param>
  /// <param name="isImaginary">Whether to read the second part of complex samples.</param>
  /// <remarks>JPEG and JPEG 2000 images of luminance and two colour differences give red, green and blue.</remarks>
  public double[] ReadBand(int band, bool isImaginary = false) {
    ArgumentOutOfRangeException.ThrowIfNegative(band);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(band, this.Bands.Count);
    if (isImaginary && this.SampleType != NitfSampleType.Complex)
      throw new ArgumentException("Only complex samples have an imaginary part.", nameof(isImaginary));

    var raster = this.Unpack();
    var result = new double[raster.Count];
    for (var i = 0; i < result.Length; ++i) {
      var bits = raster.Bits(band, i);
      result[i] = raster.Missing?[i] == true ? double.NaN : NitfRaster.Number(isImaginary ? bits << 32 : bits, this.BitsPerSample, this.SampleType);
    }

    return result;
  }

  /// <summary>Unpacks the samples, which are kept for as long as somebody uses them.</summary>
  internal NitfRaster Unpack() {
    if (this.Refusal != null)
      throw new NotSupportedException(this.Refusal);

    if (this._raster.TryGetTarget(out var known) && known != null)
      return known;

    var result = NitfDecoder.Decode(this);
    this._raster.SetTarget(result);
    return result;
  }

  /// <summary>Reads the subheader of an image.</summary>
  internal static NitfImage Read(ReadOnlyMemory<byte> file, NitfVersion version, int offset, int length, long dataLength) {
    var fields = new NitfFields(file, offset, Math.Min(offset + length, file.Length));
    if (fields.Text(2) is var mark && mark != "IM")
      throw new InvalidDataException($"An image segment of the NITF file starts with '{mark}' instead of 'IM'.");

    var id = fields.Text(10);
    var date = fields.Text(14);
    fields.Skip(17);
    var title = fields.Text(80);
    var classification = NitfReader.SkipSecurity(fields, version);
    fields.Skip(1);

    // NITF 1.1 says nothing about the samples but how many bits they have, and has more room for the source instead.
    var isOldest = version == NitfVersion.Nitf11;
    var source = fields.Text(isOldest ? 80 : 42);
    var (rows, columns) = isOldest ? (0, 0) : (fields.Int(8), fields.Int(8));
    var (pixelType, representation, category) = isOldest ? ("", "", "") : (fields.Text(3), fields.Text(8), fields.Text(8));
    var significant = isOldest ? 0 : fields.Int(2);
    var isLeft = !isOldest && fields.Text(1) == "L";

    // Where NITF 2.1 has a space and nothing else, the versions before it have an N, which later means the northern half.
    var system = fields.Text(1) is [var c, ..] ? c : ' ';
    if (!NitfReader.IsNew(version) && system == 'N')
      system = ' ';
    var corners = system == ' ' ? "" : Encoding.Latin1.GetString(fields.Bytes(60).Span);

    var comments = new string[fields.Int(1)];
    for (var i = 0; i < comments.Length; ++i)
      comments[i] = fields.Text(80);

    var code = fields.Text(2);
    var rate = code.StartsWith('N') ? "" : fields.Text(4);
    var bandCount = fields.Int(1);
    if (bandCount == 0)
      bandCount = fields.Int(5);
    if (bandCount == 0 || bandCount > fields.Left / 13)
      throw new InvalidDataException($"An image of the NITF file cannot have {bandCount} bands.");

    var bands = new NitfBand[bandCount];
    for (var i = 0; i < bandCount; ++i) {
      var (shows, holds) = (fields.Text(2), fields.Text(6));
      fields.Skip(1 + 3);
      var tables = new byte[fields.Int(1)][];
      var entries = tables.Length > 0 ? fields.Int(5) : 0;
      for (var t = 0; t < tables.Length; ++t)
        tables[t] = fields.Bytes(entries).ToArray();

      bands[i] = new(shows, holds, tables);
    }

    // Some files with JPEG images end their subheader here, and mean one block.
    var (mode, across, down, blockWidth, blockHeight, bits) = ("B", 1, 1, columns, rows, significant);
    var extensions = new List<NitfExtension>();
    if (fields.Left >= 40) {
      fields.Skip(1);
      mode = fields.Text(1);
      (across, down, blockWidth, blockHeight, bits) = (fields.Int(4), fields.Int(4), fields.Int(4), fields.Int(4), fields.Int(2));

      // MIL-STD-2500C, 5.4.2.2 d: a single block that is too large for its field has a 0 there.
      if (across == 1 && blockWidth == 0)
        blockWidth = columns;
      if (down == 1 && blockHeight == 0)
        blockHeight = rows;

      fields.Skip(3 + 3 + 10 + 4);
      if (!isOldest)
        for (var i = 0; i < 2 && fields.Left >= 5; ++i)
          fields.Extensions(extensions);
    }

    if (isOldest) {
      columns = (int)Math.Min((long)across * blockWidth, int.MaxValue);
      rows = (int)Math.Min((long)down * blockHeight, int.MaxValue);
    }

    if (columns < 1 || rows < 1 || across < 1 || down < 1 || blockWidth < 1 || blockHeight < 1
        || columns > (long)across * blockWidth || rows > (long)down * blockHeight)
      throw new InvalidDataException($"An image of the NITF file has {columns}x{rows} pixels in {across}x{down} blocks of {blockWidth}x{blockHeight}.");

    if (bits is < 1 or > 64)
      throw new InvalidDataException($"The samples of a NITF file cannot have {bits} bits.");

    var type = pixelType switch { "SI" => NitfSampleType.Signed, "R" => NitfSampleType.Real, "C" => NitfSampleType.Complex, _ => NitfSampleType.Unsigned };
    var compression = code switch {
      "NC" or "NM" => NitfCompression.None,
      "C1" or "M1" => NitfCompression.Bilevel,
      "C2" or "M2" => NitfCompression.Aridpcm,
      "C3" or "M3" => NitfCompression.Jpeg,
      "C4" or "M4" => NitfCompression.VectorQuantization,
      "C5" or "M5" => NitfCompression.LosslessJpeg,
      "C8" or "M8" => NitfCompression.Jpeg2000,
      _ => NitfCompression.Other,
    };

    var start = (int)Math.Min(offset + length, file.Length);
    return new(file) {
      Version = version,
      Data = file.Slice(start, (int)Math.Min(dataLength, file.Length - start)),
      Width = columns,
      Height = rows,
      Bands = bands,
      BitsPerSample = bits,
      SignificantBits = significant is >= 1 && significant <= bits ? significant : bits,
      IsLeftJustified = isLeft,
      SampleType = type,
      Compression = compression,
      CompressionCode = code,
      CompressionRate = rate,
      Interleave = mode switch { "P" => NitfInterleave.Pixel, "R" => NitfInterleave.Row, "S" => NitfInterleave.Sequential, _ => NitfInterleave.Block },
      BlockWidth = blockWidth,
      BlockHeight = blockHeight,
      BlocksPerRow = across,
      BlocksPerColumn = down,
      Representation = representation,
      Category = category,
      Id = id,
      Title = title,
      Date = date,
      Source = source,
      Classification = classification,
      Comments = comments,
      Extensions = extensions,
      CornerSystem = system,
      CornerText = corners,
      Refusal = _RefusalOf(code, compression, rate, type, bits, blockWidth, blockHeight, (long)across * down),
    };
  }

  private static string? _RefusalOf(string code, NitfCompression compression, string rate, NitfSampleType type, int bits, int blockWidth, int blockHeight, long blocks) => compression switch {
    NitfCompression.Other => code switch {
      "I1" => "This NITF image is a reduced JPEG (I1), which is not read.",
      "C6" or "M6" => "This NITF image is packed with correlated multicomponent compression (C6), which is not read.",
      "C7" or "M7" => "This NITF image is packed with SAR compression (C7), which is not read.",
      _ => $"This NITF image is packed with {code}, which is not read.",
    },
    NitfCompression.Bilevel when bits != 1 => $"A bi-level NITF image has one bit a pixel, not {bits}.",
    NitfCompression.Aridpcm when bits != 8 || rate != "0.75" => $"Of ARIDPCM (C2) only 8 bits at the rate 0.75 are read, not {bits} at {rate}.",
    NitfCompression.Aridpcm when blocks > 1 && code[0] == 'C' => "ARIDPCM (C2) is only read in one block.",
    NitfCompression.Bilevel when blocks > 1 && code[0] == 'C' => "Bi-level NITF images (C1) are only read in one block.",
    NitfCompression.VectorQuantization when bits != 8 || blockWidth != 256 || blockHeight != 256 => "Of vector quantization (C4) only blocks of 256x256 pixels of 8 bits are read.",
    NitfCompression.Jpeg or NitfCompression.LosslessJpeg or NitfCompression.Jpeg2000 when type is NitfSampleType.Real or NitfSampleType.Complex => $"A NITF image packed with {code} cannot have fractions.",
    _ => type switch {
      NitfSampleType.Real when bits is not (32 or 64) => $"Fractions of {bits} bits are not read.",
      NitfSampleType.Complex when bits != 64 => $"Complex samples of {bits} bits are not read.",
      _ => null,
    },
  };
}
