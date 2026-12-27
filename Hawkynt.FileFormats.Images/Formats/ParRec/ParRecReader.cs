using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace FileFormat.ParRec;

/// <summary>Reads PAR/REC images.</summary>
/// <remarks>
/// The PAR file is read as nibabel's <c>_split_header</c> reads it: comment lines (<c>#</c>) at the top, one of
/// them naming the version after <c>image export tool</c>; general information lines (<c>.</c>); more comments;
/// then the image lines up to the next comment. Blank lines are skipped.
/// </remarks>
public static partial class ParRecReader {

  /// <summary>PAR files larger than this are refused.</summary>
  private const int _LARGEST_PAR = 16 << 20;

  [GeneratedRegex(@"^.\s+(.*?)\s*:\s*(.*)$")]
  private static partial Regex _GeneralLine();

  /// <summary>Reads a PAR file and the REC file beside it, named alike with <c>.REC</c> or <c>.rec</c>.</summary>
  public static ParRecFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PAR file not found.", file.FullName);
    if (file.Length > _LARGEST_PAR)
      throw new InvalidDataException("The PAR file is larger than a header can be.");

    var par = File.ReadAllBytes(file.FullName);
    var header = ParseHeader(par);
    var rec = _FindRec(file) ?? throw new InvalidDataException($"The REC file of {file.Name} ({RecNameFor(file.Name)}) is not beside it.");
    if (rec.Length > int.MaxValue - 64)
      throw new InvalidDataException("The REC file is larger than this reader holds.");

    return _WithData(header, File.ReadAllBytes(rec.FullName), rec.Name);
  }

  /// <summary>Reads a PAR file and its REC file from memory.</summary>
  public static ParRecFile FromBytes(byte[] par, byte[] rec) {
    ArgumentNullException.ThrowIfNull(par);
    ArgumentNullException.ThrowIfNull(rec);
    return _WithData(ParseHeader(par), rec, null);
  }

  /// <summary>A PAR file alone names no pixels; this refuses it, saying which REC file is wanted.</summary>
  public static ParRecFile FromSpan(ReadOnlySpan<byte> data) {
    ParseHeader(data);
    throw new InvalidDataException("A PAR file holds no pixels: they are in the REC file beside it, which only reading from a file finds.");
  }

  /// <summary>The name of the REC file for a PAR file's name: the extension's case follows the PAR file's.</summary>
  public static string RecNameFor(string parName) {
    var extension = Path.GetExtension(parName);
    var stem = parName[..^extension.Length];
    return stem + (extension.Length > 0 && char.IsLower(extension[^1]) ? ".rec" : ".REC");
  }

  private static FileInfo? _FindRec(FileInfo par) {
    var stem = Path.GetFileNameWithoutExtension(par.Name);
    var directory = par.Directory!;
    foreach (var candidate in new[] { RecNameFor(par.Name), stem + ".REC", stem + ".rec", stem + ".Rec" }) {
      var file = new FileInfo(Path.Combine(directory.FullName, candidate));
      if (file.Exists)
        return file;
    }

    return directory.EnumerateFiles(stem + ".*").FirstOrDefault(f => f.Extension.Equals(".rec", StringComparison.OrdinalIgnoreCase));
  }

  private static ParRecFile _WithData(ParRecFile header, byte[] rec, string? recName) {
    for (var i = 0; i < header.Slices.Count; ++i) {
      var end = header.OffsetOf(i) + header.Slices[i].ByteCount;
      if (end > rec.Length)
        throw new InvalidDataException($"Slice {i + 1} ends at byte {end} of the REC file, which has {rec.Length}.");
    }

    return new() { Version = header.Version, HeaderLines = header.HeaderLines, Slices = header.Slices, TrailerLines = header.TrailerLines, Data = rec, RecFileName = recName };
  }

  /// <summary>A general information line taken apart, or <c>null</c> for any other line.</summary>
  internal static KeyValuePair<string, string>? General(string line) {
    var trimmed = line.Trim();
    if (!trimmed.StartsWith('.'))
      return null;

    var match = _GeneralLine().Match(trimmed);
    return match.Success ? new(match.Groups[1].Value, match.Groups[2].Value) : null;
  }

  /// <summary>Reads a PAR file alone: everything but the pixels.</summary>
  internal static ParRecFile ParseHeader(ReadOnlySpan<byte> data) {
    if (data.Length > _LARGEST_PAR)
      throw new InvalidDataException("The PAR file is larger than a header can be.");
    if (!data.StartsWith(ParRecFile.Magic))
      throw new InvalidDataException("A PAR file starts with \"# === DATA DESCRIPTION FILE\".");

    var lines = Encoding.Latin1.GetString(data).Split('\n').Select(static l => l.TrimEnd('\r')).ToList();
    string? version = null;
    var state = 0; // 0 top comments, 1 general information, 2 comments, 3 image lines, 4 after them
    var header = new List<string>();
    var images = new List<string>();
    var trailer = new List<string>();
    foreach (var line in lines) {
      var trimmed = line.Trim();
      if (state == 4) {
        trailer.Add(line);
        continue;
      }

      if (trimmed.Length == 0) {
        (state == 3 ? trailer : header).Add(line);
        continue;
      }

      if (state == 0) {
        if (!trimmed.StartsWith('#'))
          state = 1;
        else if (trimmed.Contains("image export tool", StringComparison.Ordinal))
          version = trimmed.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[^1];
      }

      if (state == 1) {
        if (!trimmed.StartsWith('.'))
          state = 2;
        else if (General(line) == null)
          throw new InvalidDataException($"\"{trimmed}\" is no general information line.");
      }

      if (state == 2 && !trimmed.StartsWith('#'))
        state = 3;

      if (state == 3) {
        if (trimmed.StartsWith('#')) {
          state = 4;
          trailer.Add(line);
          continue;
        }

        if (trailer.Count > 0) {
          // Blank lines between image lines belong to neither.
          trailer.Clear();
        }

        images.Add(line);
        continue;
      }

      header.Add(line);
    }

    if (version == null)
      throw new InvalidDataException("The PAR file names no version after \"image export tool\".");

    int columns;
    try {
      columns = ParRecSlice.ColumnsOf(version);
    } catch (ArgumentException) {
      throw new InvalidDataException($"PAR version {version} is not read; versions V4, V4.1 and V4.2 are.");
    }

    if (images.Count == 0)
      throw new InvalidDataException("The PAR file has no image lines.");

    var slices = new List<ParRecSlice>(images.Count);
    for (var i = 0; i < images.Count; ++i) {
      var values = images[i].Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
      if (values.Length < columns)
        throw new InvalidDataException($"Image line {i + 1} has {values.Length} values, and version {version} has {columns}.");

      var slice = new ParRecSlice(values) { Line = images[i] };
      try {
        if (slice.Width < 1 || slice.Height < 1 || slice.PixelBits is not (8 or 16 or 32) || slice.IndexInRec < 0)
          throw new InvalidDataException($"Image line {i + 1} has {slice.Width} × {slice.Height} pixels of {slice.PixelBits} bits.");
        _ = (slice.SliceNumber, slice.EchoNumber, slice.DynamicScanNumber, slice.CardiacPhaseNumber, slice.ImageType, slice.RescaleIntercept, slice.RescaleSlope, slice.ScaleSlope);
      } catch (FormatException) {
        throw new InvalidDataException($"Image line {i + 1} holds something that is no number.");
      } catch (OverflowException) {
        throw new InvalidDataException($"Image line {i + 1} holds a number too large.");
      }

      slices.Add(slice);
    }

    var file = new ParRecFile { Version = version, HeaderLines = header, Slices = slices, TrailerLines = trailer };
    if (_MaxSlices(file) is not { } most)
      throw new InvalidDataException("The general information has no \"Max. number of slices/locations\".");
    if (slices.Any(s => s.SliceNumber < 1 || s.SliceNumber > most))
      throw new InvalidDataException($"A slice number lies outside 1 to {most}.");

    return file;
  }

  private static int? _MaxSlices(ParRecFile file)
    => int.TryParse(file.General("Max. number of slices/locations"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var most) ? most : null;

  /// <summary>nibabel's lax sort: full volumes first, then by volume number, then by slice number; slices of incomplete volumes dropped.</summary>
  /// <remarks>A slice's volume number is how often its slice number came before it; a volume is full when it has every slice number from 1 to the most.</remarks>
  internal static int[] Sort(ParRecFile file) {
    var most = _MaxSlices(file) ?? file.Slices.Max(static s => s.SliceNumber);
    var numbers = file.Slices.Select(static s => s.SliceNumber).ToArray();
    var volumes = new int[numbers.Length];
    var seen = new Dictionary<int, int>();
    for (var i = 0; i < numbers.Length; ++i) {
      volumes[i] = seen.GetValueOrDefault(numbers[i]);
      seen[numbers[i]] = volumes[i] + 1;
    }

    var full = new bool[numbers.Length];
    foreach (var volume in volumes.Distinct()) {
      var members = Enumerable.Range(0, numbers.Length).Where(i => volumes[i] == volume).ToArray();
      var isFull = members.Select(i => numbers[i]).ToHashSet().SetEquals(Enumerable.Range(1, most));
      foreach (var i in members)
        full[i] = isFull;
    }

    var order = Enumerable.Range(0, numbers.Length).OrderBy(i => full[i] ? 0 : 1).ThenBy(i => volumes[i]).ThenBy(i => numbers[i]).ToArray();
    var sliceCount = numbers.Distinct().Count();
    var volumeCount = volumes.Where((_, i) => full[i]).Distinct().Count();
    return order[..Math.Min(order.Length, sliceCount * Math.Max(1, volumeCount))];
  }
}
