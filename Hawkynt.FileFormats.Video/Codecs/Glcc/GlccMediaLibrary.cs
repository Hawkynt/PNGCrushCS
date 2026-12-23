using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Codecs;

/// <summary>
/// The media files a Giga Link Video Codec stream's references point into, found through the
/// vendor's catalog files.
/// </summary>
/// <remarks>
/// <b>Catalog files</b> (<c>*.cat</c>) are text, one media file per line:
/// <c>{GUID},"file name","local folder","UNC folder",size,comment</c> — the GUID in registry form,
/// fields separated by commas, a field optionally quoted, the comment taking the rest of the line.
/// Empty lines and lines starting with <c>;</c> are skipped. <b>The directory file</b> lists catalog
/// file paths, one per line, with the same skipping. The vendor's reader joins the local folder and
/// the file name for a catalog on a local drive and the UNC folder and the file name otherwise; on a
/// machine where neither Windows path exists this library also looks for the file name beside the
/// catalog, which is how a copied capture is found again.
/// </remarks>
public sealed class GlccMediaLibrary {

  private readonly Dictionary<Guid, string> _paths = [];

  /// <summary>How many media files the library knows.</summary>
  public int Count => this._paths.Count;

  /// <summary>Maps a media file's GUID to a path, replacing any earlier mapping.</summary>
  public void Add(Guid mediaFile, string path) {
    ArgumentNullException.ThrowIfNull(path);
    this._paths[mediaFile] = path;
  }

  /// <summary>The path a media file's GUID maps to, if the library knows it.</summary>
  public bool TryGetPath(Guid mediaFile, out string path) => this._paths.TryGetValue(mediaFile, out path!);

  /// <summary>Builds a library from the vendor's directory file, which lists catalog files.</summary>
  public static GlccMediaLibrary FromDirectoryFile(FileInfo directoryFile) {
    ArgumentNullException.ThrowIfNull(directoryFile);
    var library = new GlccMediaLibrary();
    foreach (var line in File.ReadAllLines(directoryFile.FullName, Encoding.Latin1)) {
      var path = line.Trim();
      if (path.Length == 0 || path[0] == ';')
        continue;

      var catalog = _Locate(path, directoryFile.DirectoryName);
      if (catalog != null)
        library.AddCatalog(new FileInfo(catalog));
    }

    return library;
  }

  /// <summary>Adds every media file one catalog file lists.</summary>
  public void AddCatalog(FileInfo catalog) {
    ArgumentNullException.ThrowIfNull(catalog);
    foreach (var entry in ParseCatalog(File.ReadAllText(catalog.FullName, Encoding.Latin1))) {
      var path = _Locate(_Join(entry.LocalFolder, entry.FileName), null)
        ?? _Locate(_Join(entry.UncFolder, entry.FileName), null)
        ?? Path.Combine(catalog.DirectoryName ?? ".", entry.FileName);
      this.Add(entry.MediaFile, path);
    }
  }

  /// <summary>One media file a catalog lists.</summary>
  public readonly record struct CatalogEntry(Guid MediaFile, string FileName, string LocalFolder, string UncFolder, string Size, string Comment);

  /// <summary>Reads the entries of a catalog file's text; lines that do not start with a GUID are skipped, as the vendor skips them.</summary>
  public static IReadOnlyList<CatalogEntry> ParseCatalog(string text) {
    ArgumentNullException.ThrowIfNull(text);
    var entries = new List<CatalogEntry>();
    foreach (var raw in text.Split('\n')) {
      var line = raw.TrimEnd('\r');
      if (line.Length == 0 || line[0] == ';')
        continue;

      var rest = line;
      if (!_TakeField(ref rest, out var id) || !Guid.TryParseExact(id, "B", out var guid))
        continue;
      if (!_TakeField(ref rest, out var fileName) || !_TakeField(ref rest, out var localFolder)
          || !_TakeField(ref rest, out var uncFolder) || !_TakeField(ref rest, out var size))
        continue;

      entries.Add(new(guid, fileName, localFolder, uncFolder, size, rest));
    }

    return entries;
  }

  /// <summary>One catalog line as the vendor's capture program writes it.</summary>
  public static string FormatCatalogLine(Guid mediaFile, string fileName, string localFolder, string uncFolder, long sizeInMegabytes, string comment)
    => string.Create(CultureInfo.InvariantCulture,
      $"{mediaFile.ToString("B").ToUpperInvariant()},\"{fileName}\",\"{localFolder}\",\"{uncFolder}\",{sizeInMegabytes} MB,{comment}");

  /// <summary>The bytes of the frame a reference points at.</summary>
  /// <exception cref="FileNotFoundException">The library does not know the media file, or it is gone.</exception>
  /// <exception cref="InvalidDataException">The reference points past the end of the media file.</exception>
  public byte[] Read(GlccReference reference) {
    if (!this._paths.TryGetValue(reference.MediaFile, out var path))
      throw new FileNotFoundException(
        $"A GLCC reference points into media file {reference.MediaFile:B}, which no catalog in the library lists.");

    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    // Against the file's real length before the buffer is asked for, so a damaged reference cannot
    // make a reader allocate what the file does not hold.
    if (reference.Offset > (ulong)stream.Length || reference.Length > (ulong)stream.Length - reference.Offset)
      throw new InvalidDataException(
        $"A GLCC reference asks for {reference.Length} byte(s) at offset {reference.Offset} of media file "
        + $"{reference.MediaFile:B}, which holds {stream.Length}.");

    var bytes = new byte[reference.Length];
    stream.Position = (long)reference.Offset;
    stream.ReadExactly(bytes);
    return bytes;
  }

  private static string _Join(string folder, string fileName) {
    if (folder.Length == 0)
      return fileName;
    return folder.EndsWith('\\') || folder.EndsWith('/') ? folder + fileName : folder + '\\' + fileName;
  }

  /// <summary>The path as written if it exists, then with the platform's separators, then its file name beside <paramref name="near"/>.</summary>
  private static string? _Locate(string path, string? near) {
    if (File.Exists(path))
      return path;

    var native = path.Replace('\\', Path.DirectorySeparatorChar);
    if (File.Exists(native))
      return native;

    if (near == null)
      return null;

    var beside = Path.Combine(near, Path.GetFileName(native));
    return File.Exists(beside) ? beside : null;
  }

  /// <summary>Takes one comma-separated field, unquoting it; leading blanks are skipped as the vendor skips them.</summary>
  private static bool _TakeField(ref string rest, out string field) {
    var at = 0;
    while (at < rest.Length && rest[at] is ' ' or '\t')
      ++at;

    if (at < rest.Length && rest[at] == '"') {
      var close = rest.IndexOf('"', at + 1);
      if (close < 0) {
        field = string.Empty;
        return false;
      }

      field = rest[(at + 1)..close];
      var comma = rest.IndexOf(',', close + 1);
      rest = comma < 0 ? string.Empty : rest[(comma + 1)..];
      return true;
    }

    var end = rest.IndexOf(',', at);
    if (end < 0) {
      field = rest[at..];
      rest = string.Empty;
      return field.Length != 0;
    }

    field = rest[at..end];
    rest = rest[(end + 1)..];
    return true;
  }
}
