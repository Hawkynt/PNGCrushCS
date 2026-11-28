using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.MrSid;

/// <summary>
/// The header and metadata of a MrSID (<c>.sid</c>) raster: LizardTech's, now Extensis', wavelet format for orthophotos
/// and scanned maps, in its generation 2, 3 and 4 containers.
/// </summary>
/// <remarks>
/// <para>
/// The container is read for every generation: size, band count, resolution-level count, sample depth, the metadata
/// database (GeoTIFF keys, WKT, encoder settings) and the georeferencing. Pixels are decoded for 8-bit generation 3
/// files of one or three bands, whose coding was recovered from lossless files against the rasters they were encoded
/// from and reproduces all 24 of them exactly, and whose colour transform reproduces every kept bit of a three-band
/// file with an exact source (see <c>SPEC.md</c>); <see cref="ToRawImage"/> refuses every other kind by name.
/// The codestream has never been published. The only decoder is Extensis' Decode SDK, and its licence forbids
/// reverse engineering and allows the SDK to be used only for building products that view MrSID files through it,
/// so it serves neither as source nor as oracle. The MG2 coding has been recovered against decoded output others have
/// published (GDAL's test statistics, and the PNGs discmaster shows beside each file), but it is not yet bit-exact,
/// and a decoder that is not exact is not shipped.
/// </para>
/// <para>
/// A generation 4 LiDAR file (version byte 4) is a point cloud, not a raster, and the reader refuses it by name.
/// </para>
/// </remarks>
[FormatMagicBytes([0x6D, 0x73, 0x69, 0x64])]
[FormatMimeType("image/x-mrsid-image", "image/x-mrsid")]
public sealed record MrSidFile : IImageFormatReader<MrSidFile>, IImageToRawImage<MrSidFile>, IImageInfoReader<MrSidFile> {

  static string IImageFormatMetadata<MrSidFile>.PrimaryExtension => ".sid";
  static string[] IImageFormatMetadata<MrSidFile>.FileExtensions => [".sid"];
  static MrSidFile IImageFormatReader<MrSidFile>.FromSpan(ReadOnlySpan<byte> data) => MrSidReader.FromSpan(data);

  /// <summary>The generation the container was written in.</summary>
  public MrSidGeneration Generation { get; init; }

  /// <summary>Width of the full-resolution picture.</summary>
  public int Width { get; init; }

  /// <summary>Height of the full-resolution picture.</summary>
  public int Height { get; init; }

  /// <summary>Number of bands: 1 for grey, 3 for colour; generation 4 adds more (such as an alpha band).</summary>
  public int BandCount { get; init; }

  /// <summary>Bits per band sample. Generation 2 has no header field for it and is 8 unless its metadata says otherwise.</summary>
  public int BitsPerSample { get; init; }

  /// <summary>Number of wavelet levels: the picture can be decoded at 1/2, 1/4, … 1/2^levels of its size.</summary>
  public int LevelCount { get; init; }

  /// <summary>
  /// The number of separately coded rectangles of the lowest resolution level in a generation 2 file (pictures wider
  /// or taller than about 4000 pixels are split); <see langword="null"/> for the later generations, whose codestream
  /// layout is not known.
  /// </summary>
  public int? TileCount { get; init; }

  /// <summary>The metadata records in file order; empty when the file carries none.</summary>
  public IReadOnlyList<MrSidMetadataRecord> Metadata { get; init; } = [];

  /// <summary>
  /// Whether the metadata walk stopped at a record of a value type no file has shown, so that records after it were
  /// not read.
  /// </summary>
  public bool HasUnreadMetadata { get; init; }

  /// <summary>The georeferencing, from the generation 3/4 georeference box or else from the metadata; <see langword="null"/> when the file has neither.</summary>
  public MrSidGeoreference? Georeference { get; init; }

  /// <summary>The coordinate system as WKT (<c>IMAGE::WKT</c>), when the file stores one.</summary>
  public string? Wkt => this.Find("IMAGE::WKT") is { Strings.Count: > 0 } record ? record.Strings[0] : null;

  /// <summary>The payload of the generation 3/4 codestream box; <see langword="null"/> for generation 2.</summary>
  internal byte[]? Codestream { get; init; }

  /// <summary>The first metadata record of that name, or <see langword="null"/>.</summary>
  public MrSidMetadataRecord? Find(string key) {
    foreach (var record in this.Metadata)
      if (record.Key == key)
        return record;
    return null;
  }

  /// <summary>Reads size, band count, depth and generation from the fixed header alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    MrSidReader.FixedHeader fixedHeader;
    try {
      fixedHeader = MrSidReader.ReadFixedHeader(header);
    } catch (Exception exception) when (exception is System.IO.InvalidDataException or NotSupportedException) {
      return null;
    }

    return new(
      fixedHeader.Width,
      fixedHeader.Height,
      fixedHeader.BandCount * fixedHeader.BitsPerSample,
      ColourMode(fixedHeader.BandCount),
      $"MrSID {Name(fixedHeader.Generation)} wavelet");
  }

  /// <summary>Decodes an 8-bit MG3 picture of one band (grey) or three (colour); refuses every other kind.</summary>
  /// <remarks>
  /// A lossless MG3 file decodes to exactly the raster it was encoded from. A lossy one decodes its coefficients to the
  /// middle of the interval its kept bit-planes leave open, a choice of this decoder's: no decode by the vendor's
  /// software exists to settle it, and GDAL's statistics for <c>mercator_new.sid</c> differ from this decoder's in the
  /// second decimal of the mean. Three-band files carry a colour transform in the wavelet domain; it reproduces every
  /// kept bit of the one three-band file whose source raster is exact, but no lossless three-band file was available.
  /// </remarks>
  /// <exception cref="NotSupportedException">MG2 or MG4, a band count other than 1 or 3, a depth other than 8 bits, or a block layout not seen yet.</exception>
  /// <exception cref="System.IO.InvalidDataException">The codestream is damaged.</exception>
  public static RawImage ToRawImage(MrSidFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Generation != MrSidGeneration.Mg3 || file.Codestream is null)
      throw new NotSupportedException(
        $"MrSID {Name(file.Generation)} pixel decoding is not implemented: the wavelet codestream is unpublished, and "
        + (file.Generation == MrSidGeneration.Mg2
          ? "the coding recovered from the files is not yet bit-exact against published decodes."
          : "its coding is MG3's, but every file seen is lossy and the vendor's reconstruction of cut bit-planes has not been recovered.")
        + " The header, metadata and georeferencing are read.");
    if (file.BandCount is not (1 or 3) || file.BitsPerSample != 8)
      throw new NotSupportedException(
        $"MrSID MG3 pixel decoding covers one 8-bit band or three 8-bit colour bands; this file has {file.BandCount} band(s) of "
        + $"{file.BitsPerSample} bits, and no such MG3 file has been seen.");

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = file.BandCount == 3 ? PixelFormat.Rgb24 : PixelFormat.Gray8,
      PixelData = MrSidMg3Decoder.Decode(file.Codestream, file.Width, file.Height, file.LevelCount, file.BandCount),
    };
  }

  internal static string Name(MrSidGeneration generation) => generation switch {
    MrSidGeneration.Mg2 => "MG2",
    MrSidGeneration.Mg3 => "MG3",
    MrSidGeneration.Mg4 => "MG4",
    _ => generation.ToString(),
  };

  internal static string ColourMode(int bands) => bands switch {
    1 => "Grey",
    3 => "RGB",
    _ => $"{bands} bands",
  };
}
