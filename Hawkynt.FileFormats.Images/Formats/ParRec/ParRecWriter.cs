using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.ParRec;

/// <summary>Writes PAR/REC images: the PAR text as <see cref="ToBytes"/>, the REC file beside it as <see cref="WriteCompanions"/>.</summary>
/// <remarks>
/// The header and trailer lines are written as read, the image lines with their values in order, separated by
/// blanks; lines end in CR LF as the Philips export tool writes them.
/// </remarks>
public static class ParRecWriter {

  public static byte[] ToBytes(ParRecFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _Check(file);
    var text = new StringBuilder();
    foreach (var line in file.HeaderLines)
      text.Append(line).Append("\r\n");
    foreach (var slice in file.Slices)
      if (slice.Line != null && slice.Line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries).SequenceEqual(slice.Values))
        text.Append(slice.Line).Append("\r\n");
      else
        text.Append("  ").AppendJoin("  ", slice.Values).Append("\r\n");
    foreach (var line in file.TrailerLines.Count > 0 ? file.TrailerLines : ["", "# === END OF DATA DESCRIPTION FILE ==============================================="])
      text.Append(line).Append("\r\n");

    // A file read keeps whatever it ended with; one made here ends after its last line.
    var result = text.ToString();
    if (file.TrailerLines.Count > 0 && file.TrailerLines[^1].Length == 0)
      result = result[..^2];

    return Encoding.Latin1.GetBytes(result);
  }

  /// <summary>Writes the REC file beside the PAR file, named as <see cref="ParRecReader.RecNameFor"/> names it.</summary>
  public static void WriteCompanions(ParRecFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    File.WriteAllBytes(Path.Combine(target.DirectoryName!, ParRecReader.RecNameFor(target.Name)), file.Data);
  }

  private static void _Check(ParRecFile file) {
    int columns;
    try {
      columns = ParRecSlice.ColumnsOf(file.Version);
    } catch (ArgumentException failure) {
      throw new ArgumentException(failure.Message, nameof(file));
    }

    if (file.Slices.Count == 0)
      throw new ArgumentException("A PAR file has at least one image line.", nameof(file));
    if (!file.HeaderLines.Any(static l => l.Contains("image export tool", StringComparison.Ordinal)) || !file.HeaderLines.FirstOrDefault("").StartsWith("# === DATA DESCRIPTION FILE", StringComparison.Ordinal))
      throw new ArgumentException("The header lines start with \"# === DATA DESCRIPTION FILE\" and name the version after \"image export tool\".", nameof(file));
    if (file.HeaderLines.Concat(file.TrailerLines).Any(static l => l.Contains('\n') || l.Contains('\r')))
      throw new ArgumentException("A header line holds a line break.", nameof(file));
    if (file.TrailerLines.Any(static l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')))
      throw new ArgumentException("Trailer lines are comments.", nameof(file));

    foreach (var slice in file.Slices) {
      if (slice.Values.Length < columns || slice.Values.Any(static v => v.Length == 0 || v.Any(char.IsWhiteSpace)))
        throw new ArgumentException($"An image line of version {file.Version} has {columns} values without blanks.", nameof(file));
      if (slice.Width < 1 || slice.Height < 1 || slice.PixelBits is not (8 or 16 or 32))
        throw new ArgumentException($"A slice of {slice.Width} × {slice.Height} pixels of {slice.PixelBits} bits cannot be written.", nameof(file));
    }

    for (var i = 0; i < file.Slices.Count; ++i)
      if (file.OffsetOf(i) + file.Slices[i].ByteCount > file.Data.Length)
        throw new ArgumentException($"The REC data has {file.Data.Length} bytes, too few for slice {i + 1}.", nameof(file));
  }

  /// <summary>The general information of a file made here, every key one nibabel knows.</summary>
  private static readonly (string Key, string Value)[] _general = [
    ("Patient name", "anonymous"),
    ("Examination name", "image"),
    ("Protocol name", "image"),
    ("Examination date/time", "2000.01.01 / 00:00:00"),
    ("Series Type", "Image   MRSERIES"),
    ("Acquisition nr", "1"),
    ("Reconstruction nr", "1"),
    ("Scan Duration [sec]", "0"),
    ("Max. number of cardiac phases", "1"),
    ("Max. number of echoes", "1"),
    ("Max. number of slices/locations", "1"),
    ("Max. number of dynamics", "1"),
    ("Max. number of mixes", "1"),
    ("Patient position", "Head First Supine"),
    ("Preparation direction", "Anterior-Posterior"),
    ("Technique", "SE"),
    ("Scan resolution  (x, y)", "{0}  {1}"),
    ("Scan mode", "MS"),
    ("Repetition time [ms]", "0.000"),
    ("FOV (ap,fh,rl) [mm]", "{1}.000  1.000  {0}.000"),
    ("Water Fat shift [pixels]", "0.000"),
    ("Angulation midslice(ap,fh,rl)[degr]", "0.000  0.000  0.000"),
    ("Off Centre midslice(ap,fh,rl) [mm]", "0.000  0.000  0.000"),
    ("Flow compensation <0=no 1=yes> ?", "0"),
    ("Presaturation     <0=no 1=yes> ?", "0"),
    ("Phase encoding velocity [cm/sec]", "0.000000  0.000000  0.000000"),
    ("MTC               <0=no 1=yes> ?", "0"),
    ("SPIR              <0=no 1=yes> ?", "0"),
    ("EPI factor        <0,1=no EPI>", "1"),
    ("Dynamic scan      <0=no 1=yes> ?", "0"),
    ("Diffusion         <0=no 1=yes> ?", "0"),
    ("Diffusion echo time [ms]", "0.0000"),
    ("Max. number of diffusion values", "1"),
    ("Max. number of gradient orients", "1"),
    ("Number of label types   <0=no ASL>", "0"),
  ];

  /// <summary>A V4.2 header of one transverse slice of 1 mm pixels, its REC data given.</summary>
  internal static ParRecFile Template(int width, int height, int bits, double slope, double intercept, byte[] data, string recName) {
    var header = new List<string> {
      "# === DATA DESCRIPTION FILE ======================================================",
      "#",
      "# Dataset name: image",
      "#",
      "# CLINICAL TRYOUT             Research image export tool     V4.2",
      "#",
      "# === GENERAL INFORMATION ========================================================",
      "#",
    };
    foreach (var (key, value) in _general)
      header.Add($".    {key.PadRight(35)}:   {string.Format(CultureInfo.InvariantCulture, value, width, height)}");
    header.AddRange([
      "#",
      "# === PIXEL VALUES =============================================================",
      "#  PV = pixel value in REC file, FP = floating point value, DV = displayed value on console",
      "#  RS = rescale slope,           RI = rescale intercept,    SS = scale slope",
      "#  DV = PV * RS + RI             FP = DV / (RS * SS)",
      "#",
      "# === IMAGE INFORMATION ==========================================================",
      "",
    ]);

    string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    string[] values = [
      "1", "1", "1", "1", "0", "0", "0", bits.ToString(CultureInfo.InvariantCulture), "100", width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture),
      N(intercept), N(slope), N(1 / slope), "0", "0",
      "0.00", "0.00", "0.00", "0.00", "0.00", "0.00", "1.000", "0.000", "0", "1", "0", "2", "1.000", "1.000",
      "0.00", "0.00", "0.00", "0.00", "1", "90.00", "0", "0", "0", "0", "0.0",
      "1", "1", "0", "0", "0.000", "0.000", "0.000", "1",
    ];

    return new() {
      Version = "V4.2",
      HeaderLines = header,
      Slices = [new(values)],
      TrailerLines = ["", "# === END OF DATA DESCRIPTION FILE ==============================================="],
      Data = data,
      RecFileName = recName,
    };
  }
}
