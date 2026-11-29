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
/// database (GeoTIFF keys, WKT, encoder settings) and the georeferencing. Pixels are decoded for 8-bit generation 2
/// files of one or three bands, whose coding was recovered against decodes others published and is exact except for
/// ±1 at rounding ties on at most 0.0095% of samples, and for 8-bit generation 3
/// files of one or three bands, whose coding was recovered from lossless files against the rasters they were encoded
/// from and reproduces all 24 of them exactly, and whose colour transform reproduces every kept bit of a three-band
/// file with an exact source (see <c>SPEC.md</c>). Generation 4 shares that coding, and pixels are decoded for its three
/// band layouts seen: R, G, B, near infrared and alpha; colour plus alpha; and colour, near infrared and alpha. Every
/// kept bit of the first and the last agrees with their sources. <see cref="ToRawImage"/> refuses every other kind by name.
/// The codestream has never been published. The only decoder is Extensis' Decode SDK, and its licence forbids
/// reverse engineering and allows the SDK to be used only for building products that view MrSID files through it,
/// so it serves neither as source nor as oracle. The MG2 coding has been recovered against decoded output others have
/// published (GDAL's test statistics, and the PNGs discmaster shows beside each file). It reproduces GDAL's statistics
/// exactly; against the PNGs, at most 0.0095% of the samples of a file differ, each by 1 and each at a rounding tie,
/// where the vendor's floating-point evaluation, which is not known, rounds the other way.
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

  /// <summary>
  /// The payload of the generation 3/4 codestream box; for generation 2 the whole file, whose directories hold
  /// absolute offsets.
  /// </summary>
  internal byte[]? Codestream { get; init; }

  /// <summary>
  /// Header bytes 0x32–0x33 of a generation 3/4 file: <c>08 0A</c> in every file seen whose first three bands carry the
  /// colour transform, <c>05 01</c> in the five-band files without it, <c>01 01</c> in the single-band files.
  /// </summary>
  internal ushort BandCoding { get; init; }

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

  /// <summary>Header bytes 0x32–0x33 of the five-band MG4 file whose bands are R, G, B, near infrared and alpha, untransformed.</summary>
  internal const ushort UNTRANSFORMED_BANDS = 0x0501;

  /// <summary>Header bytes 0x32–0x33 of every file seen whose first three bands carry the colour transform.</summary>
  internal const ushort COLOUR_TRANSFORMED_BANDS = 0x080A;

  /// <summary>
  /// Decodes an 8-bit MG2 or MG3 picture of one band (grey) or three (colour), an 8-bit four-band (CMYK) MG2 picture,
  /// or an MG4 picture in one of the three band layouts seen, at 8 bits or, for the layout without colour transform, at
  /// 16; refuses every other kind by name.
  /// </summary>
  /// <remarks>
  /// <para>
  /// An MG2 file decodes as the vendor's decoder does except for ±1 at rounding ties: on every file tried against a
  /// published decode, at most 0.0095% of the samples differ, each by 1, and each lies near a tie. This decoder
  /// computes in double precision with the vendor's seven-digit synthesis taps; the vendor's evaluation order is not
  /// known (see <c>SPEC.md</c>, "The rounding ties"). Three-band MG2 is YIQ and comes out as RGB. Four-band MG2 is CMYK
  /// (<c>IMAGE::COLOR_SCHEME</c> 2) and comes out as <see cref="PixelFormat.Rgb24"/>, the light its inks leave:
  /// <c>(255 − ink)·(255 − K)/255</c> on the 8-bit inks, the conversion ImageMagick applies and the one the JPEG XR
  /// reader here uses. The one such file seen agrees with its published decode on 99.9894% of the samples, the rest
  /// off by 1 at rounding ties.
  /// </para>
  /// <para>
  /// A lossless MG3 file decodes to exactly the raster it was encoded from. A lossy one, which every MG4 file seen is,
  /// fills the bit-planes it cut as the vendor's decoder does: (2^p − 1)/2, rounded down and up alternately along each
  /// block. For MG3 that reproduces the vendor's output exactly — GDAL's 2005–2007 checksum and statistics of
  /// <c>mercator_new.sid</c>, and every quantised coefficient of North Carolina's COGs converted from MG3 tiles; MG4
  /// files share the codestream and are decoded the same way, but no vendor decode of one was available to confirm it.
  /// Three-band files carry a colour transform in the wavelet
  /// domain; it reproduces every kept bit of the one three-band file whose source raster is exact, but no lossless
  /// three-band file was available.
  /// </para>
  /// <para>
  /// MG4 band layouts, told apart by band count and header bytes 0x32–0x33 (see <c>SPEC.md</c>):
  /// </para>
  /// <list type="bullet">
  ///   <item>five bands, <c>05 01</c>: red, green, blue, near infrared and alpha, with no colour transform. Decoded as
  ///   <see cref="PixelFormat.Rgba32"/> from bands 0, 1, 2 and 4; the near-infrared band has no place in a
  ///   <see cref="RawImage"/> and is not decoded, as other multi-band readers here keep only the visible bands. 16-bit
  ///   files of this layout (New Jersey's 2015 and 2020 orthophoto tiles) decode as <see cref="PixelFormat.Rgba64"/>;
  ///   every kept bit of both tiles seen equals the 5/3 transform of the 16-bit source raster.</item>
  ///   <item>four bands, <c>08 0A</c>: the colour transform on bands 0–2, then alpha. Decoded as
  ///   <see cref="PixelFormat.Rgba32"/>.</item>
  ///   <item>five bands, <c>08 0A</c>: the colour transform on bands 0–2, then near infrared and alpha (Indiana's
  ///   orthophoto tiles of 2021 on). Decoded as <see cref="PixelFormat.Rgba32"/> from the colour bands and band 4; every
  ///   kept bit of the tiles checked equals the transform of their source rasters.</item>
  /// </list>
  /// </remarks>
  /// <exception cref="NotSupportedException">An MG2 band count other than 1, 3 or 4, or an MG3 one other than 1 or 3; an MG4 band layout other than the three above; a depth other than 8 bits, or 16 in the MG4 layout without colour transform; or a block layout not seen yet, such as a coarsest LL over 64×64.</exception>
  /// <exception cref="System.IO.InvalidDataException">The codestream is damaged.</exception>
  public static RawImage ToRawImage(MrSidFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Codestream is null)
      throw new NotSupportedException($"MrSID {Name(file.Generation)} file holds no codestream to decode.");
    if (file.Generation == MrSidGeneration.Mg2)
      return _DecodeMg2(file);

    var (format, transform, bands) = (file.Generation, file.BandCount, file.BandCoding) switch {
      (MrSidGeneration.Mg3, 1, _) => (PixelFormat.Gray8, false, (int[])[0]),
      (MrSidGeneration.Mg3, 3, _) => (PixelFormat.Rgb24, true, [0, 1, 2]),
      (MrSidGeneration.Mg4, 5, UNTRANSFORMED_BANDS) => (PixelFormat.Rgba32, false, [0, 1, 2, 4]),
      (MrSidGeneration.Mg4, 4, COLOUR_TRANSFORMED_BANDS) => (PixelFormat.Rgba32, true, [0, 1, 2, 3]),
      (MrSidGeneration.Mg4, 5, COLOUR_TRANSFORMED_BANDS) => (PixelFormat.Rgba32, true, [0, 1, 2, 4]),
      (MrSidGeneration.Mg3, _, _) => throw new NotSupportedException(
        $"MrSID MG3 pixel decoding covers one 8-bit band or three 8-bit colour bands; this file has {file.BandCount} band(s), "
        + "and no such MG3 file has been seen."),
      _ => throw new NotSupportedException(
        $"MrSID {Name(file.Generation)} pixel decoding covers five bands without colour transform (band bytes 05 01: "
        + "R, G, B, near infrared, alpha), and four or five with it (08 0A: colour, alpha; colour, near infrared, alpha); "
        + $"this file has {file.BandCount} band(s) "
        + $"with band bytes {file.BandCoding >> 8:X2} {file.BandCoding & 0xFF:X2}, a layout no file has shown."),
    };
    var sixteen = file.BitsPerSample == 16 && format == PixelFormat.Rgba32 && !transform;
    if (file.BitsPerSample != 8 && !sixteen)
      throw new NotSupportedException(
        $"MrSID {Name(file.Generation)} pixel decoding covers 8-bit bands, and 16-bit ones in the MG4 layout without colour "
        + $"transform; this file has {file.BitsPerSample}-bit bands in this layout, and no such file has been seen.");

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = sixteen ? PixelFormat.Rgba64 : format,
      PixelData = MrSidMg3Decoder.Decode(file.Codestream, file.Width, file.Height, file.LevelCount, file.BandCount, transform, bands, file.BitsPerSample),
    };
  }

  private static RawImage _DecodeMg2(MrSidFile file) {
    var format = file.BandCount switch {
      1 => PixelFormat.Gray8,
      3 or 4 => PixelFormat.Rgb24,
      _ => throw new NotSupportedException(
        $"MrSID MG2 pixel decoding covers one band, three YIQ colour bands or four CMYK bands; this file has {file.BandCount} band(s), "
        + "and no such MG2 file has been seen."),
    };
    if (file.BitsPerSample != 8)
      throw new NotSupportedException(
        $"MrSID MG2 pixel decoding covers 8-bit bands; this file has {file.BitsPerSample}-bit bands, and no such MG2 file "
        + "has been seen.");
    if ((long)file.Width * file.Height * Math.Min(file.BandCount, 3) > Array.MaxLength)
      throw new NotSupportedException($"MrSID MG2 picture of {file.Width}x{file.Height} is too large to decode into one buffer.");

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = format,
      PixelData = MrSidMg2Decoder.Decode(file.Codestream!, file.Width, file.Height, file.LevelCount, file.BandCount),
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
