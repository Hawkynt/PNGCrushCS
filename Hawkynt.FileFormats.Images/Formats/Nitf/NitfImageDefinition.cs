using System.Collections.Generic;

namespace FileFormat.Nitf;

/// <summary>What an image segment is made of.</summary>
public sealed record NitfImageDefinition {

  /// <summary>How many columns there are.</summary>
  public required int Width { get; init; }

  /// <summary>How many rows there are.</summary>
  public required int Height { get; init; }

  /// <summary>
  /// The samples of every band, row by row from the upper left. A pixel that is <see cref="double.NaN"/> in all bands
  /// is one that is not there, which only images without compression can have.
  /// </summary>
  /// <remarks>Of complex samples, the real parts of a band are followed by its imaginary ones.</remarks>
  public required IReadOnlyList<double[]> Bands { get; init; }

  /// <summary>How many bits a sample is stored in: 1 to 16, or 32 or 64.</summary>
  public int BitsPerSample { get; init; } = 8;

  /// <summary>How many of these bits are used, or 0 for all.</summary>
  public int SignificantBits { get; init; }

  /// <summary>What the samples are.</summary>
  public NitfSampleType SampleType { get; init; }

  /// <summary>What to pack the samples with: nothing, bi-level coding, JPEG, lossless JPEG or JPEG 2000 without loss.</summary>
  public NitfCompression Compression { get; init; }

  /// <summary>How good a JPEG picture is, from 1 to 100.</summary>
  public int Quality { get; init; } = 90;

  /// <summary>In which order the samples of several bands follow each other.</summary>
  public NitfInterleave Interleave { get; init; }

  /// <summary>How wide a block is, or 0 for one block, or blocks of 1024 pixels where one would be larger than 8192.</summary>
  public int BlockWidth { get; init; }

  /// <summary>How high a block is, or 0.</summary>
  public int BlockHeight { get; init; }

  /// <summary>The colours of one band of up to 8 bits: red, green and blue of each, up to 256.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>What the image shows (IREP), or <c>null</c> for <c>MONO</c>, <c>RGB</c>, <c>RGB/LUT</c> or <c>MULTI</c>, whichever fits.</summary>
  public string? Representation { get; init; }

  /// <summary>What kind of image it is (ICAT).</summary>
  public string Category { get; init; } = "VIS";

  /// <summary>The short name of the image (IID1), up to 10 characters.</summary>
  public string Id { get; init; } = "";

  /// <summary>The long name of the image (IID2), up to 80 characters.</summary>
  public string Title { get; init; } = "";

  /// <summary>When the image was taken (IDATIM), or nothing for the time of the file.</summary>
  public string Date { get; init; } = "";

  /// <summary>Where the image comes from (ISORCE), up to 42 characters.</summary>
  public string Source { get; init; } = "";

  /// <summary>Up to nine comments of up to 80 characters.</summary>
  public IReadOnlyList<string> Comments { get; init; } = [];

  /// <summary>
  /// In which system the corners are given (ICORDS): <c>G</c> for degrees, minutes and seconds, <c>D</c> for degrees,
  /// <c>N</c> or <c>S</c> for UTM on either half of the Earth, <c>U</c> for the military grid, or a space for none.
  /// </summary>
  public char CornerSystem { get; init; } = ' ';

  /// <summary>The corners in 60 characters (IGEOLO).</summary>
  public string CornerText { get; init; } = "";

  /// <summary>The extensions of the image.</summary>
  public IReadOnlyList<NitfExtension> Extensions { get; init; } = [];
}
