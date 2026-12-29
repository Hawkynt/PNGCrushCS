using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using FileFormat.BigTiff;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;
using FileFormat.Tiff;

namespace FileFormat.LeicaLif;

/// <summary>Reads projects of many files: folders (XLEF, XLCF, XLLF) that name descriptions of images (XLIF), which name the files with the samples.</summary>
/// <remarks>
/// The samples of an image are in one LOF, or in TIFF, PNG, BMP or JPEG files of a plane each, or in the pages of one
/// TIFF. All of them are put together to the memory block the description speaks of, so that an image is the same
/// whatever it was saved as.
/// </remarks>
internal static class LeicaLifProject {

  private const string _ROOT = "LMSDataContainerHeader";

  /// <summary>How many files may name each other in a row.</summary>
  private const int _DEEPEST = 32;

  /// <summary>Whether the bytes are XML that opens with Leica's root element, in UTF-8 or UTF-16.</summary>
  public static bool IsStart(ReadOnlySpan<byte> data) {
    var text = data[..Math.Min(data.Length, 1024)];
    var plain = text.StartsWith("\uFEFF"u8) ? Encoding.UTF8.GetString(text[3..])
      : text.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || text.StartsWith("<\0"u8) ? Encoding.Unicode.GetString(text)
      : text.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]) || text.StartsWith("\0<"u8) ? Encoding.BigEndianUnicode.GetString(text)
      : text.StartsWith("<"u8) ? Encoding.UTF8.GetString(text) : string.Empty;

    var rest = plain.AsSpan().TrimStart('\uFEFF').TrimStart();
    while (rest.StartsWith("<?") || rest.StartsWith("<!--")) {
      var end = rest.StartsWith("<?") ? "?>" : "-->";
      var length = rest.IndexOf(end);
      if (length < 0)
        return false;

      rest = rest[(length + end.Length)..].TrimStart();
    }

    return rest.StartsWith("<" + _ROOT) && rest.Length > _ROOT.Length + 1 && (char.IsWhiteSpace(rest[_ROOT.Length + 1]) || rest[_ROOT.Length + 1] == '>');
  }

  /// <summary>Loads a file by its path from another, or <see langword="null"/>. Windows does not care for capitals, so where none is called exactly so, one that differs in them is taken.</summary>
  public static byte[]? Load(FileInfo origin, string name) {
    var path = origin.DirectoryName!;
    var parts = name.Split('/');
    for (var i = 0; i < parts.Length; ++i) {
      var next = Path.Combine(path, parts[i]);
      var isFile = i == parts.Length - 1;
      if (parts[i] != ".." && !(isFile ? File.Exists(next) : Directory.Exists(next))) {
        if (!Directory.Exists(path))
          return null;

        var found = (isFile ? Directory.EnumerateFiles(path) : Directory.EnumerateDirectories(path))
          .FirstOrDefault(p => Path.GetFileName(p).Equals(parts[i], StringComparison.OrdinalIgnoreCase));
        if (found == null)
          return null;

        next = found;
      }

      path = next;
    }

    return File.ReadAllBytes(path);
  }

  /// <summary>Reads a project from its first file and a way to load others by their paths from it.</summary>
  public static LeicaLifFile Read(byte[] data, Func<string, byte[]?> load) {
    var state = new Reading(load);
    var root = LeicaLifReader.Parse(data);
    state.Open(root, string.Empty, string.Empty, 0);
    if (state.Images.Count == 0)
      throw new InvalidDataException(state.Missing.Count > 0
        ? $"No image of this Leica project can be read, as {string.Join(", ", state.Missing.Take(3))} {(state.Missing.Count == 1 ? "is" : "are")} not there."
        : "Leica project has no image.");

    using var text = new StreamReader(new MemoryStream(data), data.AsSpan().StartsWith("<\0"u8) ? Encoding.Unicode : data.AsSpan().StartsWith("\0<"u8) ? Encoding.BigEndianUnicode : Encoding.UTF8);
    return new() {
      Version = int.TryParse((string?)root.Attribute("Version"), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : 2,
      Kind = root.Element("Element")?.Element("Data")?.Element("Image") != null ? LeicaLifKind.Description : LeicaLifKind.Folder,
      Header = text.ReadToEnd(),
      Source = data,
      Images = state.Images,
      Files = state.Files,
      MissingFiles = [.. state.Missing],
    };
  }

  /// <summary>
  /// Puts a path as it stands in the XML — percent-encoded, with backslashes — behind the folder of the file it stands
  /// in, or gives <see langword="null"/> where it leads to a place of its own rather than from there.
  /// </summary>
  public static string? Resolve(string folder, string reference) {
    if (reference.Length == 0 || reference[0] is '/' or '\\' || reference.AsSpan().ContainsAny(':', '\0'))
      return null;

    var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
    foreach (var part in reference.Split('/', '\\'))
      switch (part) {
        case "" or ".": break;
        case ".." when parts.Count > 0 && parts[^1] != "..": parts.RemoveAt(parts.Count - 1); break;
        default: parts.Add(part); break;
      }

    return parts.Count == 0 || parts[^1] == ".." ? null : string.Join('/', parts);
  }

  private static string _FolderOf(string name) => name.LastIndexOf('/') is var end and >= 0 ? name[..end] : string.Empty;

  private sealed class Reading(Func<string, byte[]?> load) {

    public List<LeicaLifImage> Images { get; } = [];
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Missing { get; } = new(StringComparer.Ordinal);
    private readonly HashSet<string> _opened = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads what one XML file has and names.</summary>
    /// <param name="folder">Where the file is, seen from the first one.</param>
    /// <param name="parent">The names of the folders of the project above it.</param>
    public void Open(XElement root, string folder, string parent, int depth) {
      if (root.Name.LocalName != _ROOT)
        throw new InvalidDataException($"Leica project file has <{root.Name.LocalName}> for its root.");
      if (depth > _DEEPEST)
        throw new InvalidDataException($"More than {_DEEPEST} files of this Leica project name each other in a row.");

      foreach (var element in root.Elements("Element")) {
        var name = (string?)element.Attribute("Name") ?? string.Empty;
        var path = depth == 0 || parent.Length == 0 ? name : parent + "/" + name;
        if (LeicaLifReader.Describe(element, path) is { } image && this._Memory(element, image, folder) is { } memory)
          this.Images.Add(image.Attach(memory));

        foreach (var reference in element.Element("Children")?.Elements("Reference") ?? [])
          if (this._Find(folder, reference) is var (file, data) && this._opened.Add(file))
            this._Follow(file, data, depth == 0 ? string.Empty : path, depth + 1);
      }
    }

    private void _Follow(string file, byte[] data, string parent, int depth) {
      if (IsStart(data)) {
        this.Open(LeicaLifReader.Parse(data), _FolderOf(file), parent, depth);
        return;
      }

      // A folder may hold whole LIF and LOF files too.
      if (LeicaLifReader.HasSignature(data))
        this.Images.AddRange(LeicaLifReader.FromSpan(data).Images);
    }

    /// <summary>Loads the file an element names; one that is not there is noted.</summary>
    private (string File, byte[] Data)? _Find(string folder, XElement reference) {
      if ((string?)reference.Attribute("File") is not { Length: > 0 } text)
        return null;

      foreach (var name in new[] { Resolve(folder, Uri.UnescapeDataString(text)), Resolve(folder, text) }) {
        if (name == null)
          continue;
        if (this.Files.TryGetValue(name, out var known))
          return (name, known);
        if (load(name) is not { } data)
          continue;

        this.Files.Add(name, data);
        return (name, data);
      }

      this.Missing.Add(Uri.UnescapeDataString(text).Replace('\\', '/'));
      return null;
    }

    /// <summary>Puts together the memory block of an image, or gives <see langword="null"/> where files are missing.</summary>
    private byte[]? _Memory(XElement element, LeicaLifImage image, string folder) {
      var parts = new List<(long Offset, string File, byte[] Data)>();
      var isWhole = true;
      foreach (var part in element.Element("Memory")?.Elements() ?? []) {
        if (part.Attribute("File") == null)
          continue;

        if (this._Find(folder, part) is not var (file, data)) {
          isWhole = false;
          continue;
        }

        var offset = long.TryParse((string?)part.Attribute("Offset"), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        parts.Add((offset, file, data));
      }

      if (!isWhole)
        return null;
      if (parts.Count == 0)
        throw new InvalidDataException($"Leica image '{image.Path}' names no file with its samples.");

      if (parts is [var (_, _, single)] && LeicaLifReader.HasSignature(single)) {
        var memory = LeicaLifReader.ReadObjectMemory(single);
        _ = LeicaLifReader.Check(image, memory.Length);
        return memory;
      }

      return _Assemble(image, parts);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Samples from pictures
  // ------------------------------------------------------------------------------------------

  /// <summary>Lays pictures of a plane each into the memory of the image they are of.</summary>
  private static byte[] _Assemble(LeicaLifImage image, List<(long Offset, string File, byte[] Data)> parts) {
    var groups = image.ChannelGroups;
    var expected = new SortedDictionary<long, LeicaLifChannel[]>();
    var pictures = new List<(long Offset, string File, RawImage Picture)>();
    foreach (var (offset, file, data) in parts)
      foreach (var picture in _Decode(file, data, parts.Count == 1))
        pictures.Add((offset, file, picture));

    var held = 0L;
    foreach (var (_, file, picture) in pictures) {
      if (picture.Width != image.Width || picture.Height != image.Height)
        throw new InvalidDataException($"Leica image '{image.Path}' is {image.Width}x{image.Height}, {file} {picture.Width}x{picture.Height}.");
      held += (long)picture.Width * picture.Height;
    }

    // The files hold the samples without gaps, so a description that needs far more memory is not of them.
    var samples = image.Channels.Max(static c => c.SampleSize) * 3L;
    var size = LeicaLifReader.Check(image, Math.Min(Array.MaxLength, held * samples * 4 + 4096));
    if (pictures.Count != image.Pages)
      throw new InvalidDataException($"Leica image '{image.Path}' has {image.Pages} plane(s), its files {pictures.Count}.");

    for (var plane = 0L; plane < image.Planes; ++plane)
      foreach (var group in groups)
        expected[image.OffsetOf(plane) + group.Min(static c => c.BytesInc)] = group;

    // The pages of one TIFF are in the order of the memory; files of one page each say where they belong.
    if (parts.Count == 1 && pictures.Count == expected.Count) {
      var offsets = expected.Keys.ToArray();
      for (var i = 0; i < offsets.Length; ++i)
        pictures[i] = pictures[i] with { Offset = offsets[i] };
    }

    var memory = new byte[size];
    foreach (var (offset, file, picture) in pictures)
      if (expected.Remove(offset, out var group))
        _Lay(image, group, offset, file, picture, memory);
      else
        throw new InvalidDataException($"No plane of Leica image '{image.Path}' begins at byte {offset}, where {file} belongs, or two files do.");

    return memory;
  }

  private static IEnumerable<RawImage> _Decode(string file, byte[] data, bool isEveryPage) {
    if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]))
      return [FormatIO.Decode<PngFile>(data)];
    if (data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]))
      return [FormatIO.Decode<JpegFile>(data)];
    if (data.AsSpan().StartsWith("BM"u8))
      return [FormatIO.Decode<BmpFile>(data)];
    if (data.AsSpan().StartsWith("II\x2A\0"u8) || data.AsSpan().StartsWith("MM\0\x2A"u8))
      return _Pages<TiffFile>(data, isEveryPage);
    if (data.AsSpan().StartsWith("II\x2B\0"u8) || data.AsSpan().StartsWith("MM\0\x2B"u8))
      return _Pages<BigTiffFile>(data, isEveryPage);

    throw new NotSupportedException($"{file} of this Leica project is neither LOF, TIFF, PNG, BMP nor JPEG.");
  }

  private static IEnumerable<RawImage> _Pages<T>(byte[] data, bool isEveryPage) where T : IImageFormatReader<T>, IImageToRawImage<T>, IMultiImageFileFormat<T> {
    var file = T.FromSpan(data);
    return Enumerable.Range(0, isEveryPage ? T.ImageCount(file) : 1).Select(i => T.ToRawImage(file, i));
  }

  /// <summary>Copies the samples of a picture to where the byte increments put them.</summary>
  private static void _Lay(LeicaLifImage image, LeicaLifChannel[] group, long offset, string file, RawImage picture, byte[] memory) {
    // Grey pictures may be stored in colour, with the grey in each component. Palettes come out as colours.
    var plain = picture.Format switch {
      PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayF32 or PixelFormat.Rgb24 or PixelFormat.Rgb48 => picture,
      PixelFormat.Rgba64 => picture.EnsureFormat(PixelFormat.Rgb48),
      PixelFormat.GrayAlpha32 => picture.EnsureFormat(PixelFormat.Gray16),
      _ => picture.EnsureFormat(PixelFormat.Rgb24),
    };
    var components = plain.Format is PixelFormat.Rgb24 or PixelFormat.Rgb48 ? 3 : 1;
    var from = plain.Format switch { PixelFormat.GrayF32 => 4, PixelFormat.Gray16 or PixelFormat.Rgb48 => 2, _ => 1 };
    var channel = group[0];
    var to = channel.SampleSize;

    // JPEG keeps the upper 8 bits of deeper samples.
    var isWidened = from == 1 && to == 2 && channel.DataType == 0;
    var isHalf = from == 4 && to == 2 && channel.DataType == 1;
    if (from != to && !isWidened && !isHalf || from == 4 && channel.DataType == 0)
      throw new NotSupportedException($"{file} has samples of {from * 8} bits for {channel.Resolution} bits in Leica image '{image.Path}'.");

    var shift = channel.Resolution - 8;
    var first = group.Min(static c => c.BytesInc);
    var xStep = image.Dimension(1)?.BytesInc ?? 0;
    var yStep = image.RowDimension?.BytesInc ?? 0;
    var source = plain.PixelData.AsSpan();
    for (var y = 0; y < plain.Height; ++y)
      for (var x = 0; x < plain.Width; ++x) {
        var at = ((long)y * plain.Width + x) * components * from;
        for (var c = 0; c < group.Length; ++c) {
          var sample = source.Slice((int)(at + Math.Min(c, components - 1) * from), from);
          var target = memory.AsSpan((int)(offset + group[c].BytesInc - first + y * yStep + x * xStep), to);
          if (isWidened)
            BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)(sample[0] << shift));
          else if (isHalf)
            BinaryPrimitives.WriteHalfLittleEndian(target, (Half)BinaryPrimitives.ReadSingleLittleEndian(sample));
          else if (to == 2)
            (target[0], target[1]) = (sample[1], sample[0]);
          else
            sample.CopyTo(target);
        }
      }
  }
}
