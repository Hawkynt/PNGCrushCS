using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ComicArchive;

/// <summary>A comic book: an archive whose pictures, in the order of their names, are the pages (<c>.cbz</c>, <c>.cbr</c>, <c>.cb7</c>, <c>.cbt</c>, <c>.cba</c>).</summary>
/// <remarks>The pages are unpacked and decoded when they are asked for. See <c>SPEC.md</c> beside this file.</remarks>
[FormatMimeType("application/vnd.comicbook+zip", "application/vnd.comicbook-rar", "application/x-cbz", "application/x-cbr", "application/x-cb7", "application/x-cbt", "application/x-cba")]
[FormatDetectionPriority(500)]
[VerifiedBy(ConformanceOracle.MuPdf)]
public sealed class ComicArchiveFile :
    IImageFormatReader<ComicArchiveFile>, IImageToRawImage<ComicArchiveFile>,
    IImageFromRawImage<ComicArchiveFile>, IImageFormatWriter<ComicArchiveFile>,
    IImageInfoReader<ComicArchiveFile>, IMultiImageFileFormat<ComicArchiveFile> {

  private const string _PREFIX = "ComicInfo.";

  /// <summary>The endings of pictures. What is in a file is decided by its contents; these say which files are pages.</summary>
  private static readonly HashSet<string> _pictures = new(StringComparer.OrdinalIgnoreCase) {
    ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".webp", ".avif", ".heic", ".heif", ".jxl", ".bmp", ".tif", ".tiff",
    ".jp2", ".j2k", ".jpx", ".jxr", ".wdp", ".hdp", ".pbm", ".pgm", ".ppm", ".pnm", ".pam", ".tga", ".pcx", ".qoi", ".svg"
  };

  static string IImageFormatMetadata<ComicArchiveFile>.PrimaryExtension => ".cbz";
  static string[] IImageFormatMetadata<ComicArchiveFile>.FileExtensions => [".cbz", ".cbr", ".cb7", ".cbt", ".cba"];
  static ComicArchiveFile IImageFormatReader<ComicArchiveFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<ComicArchiveFile>.ToBytes(ComicArchiveFile file) => ToBytes(file);
  static bool? IImageFormatMetadata<ComicArchiveFile>.MatchesSignature(ReadOnlySpan<byte> header) => MatchesSignature(header) ? true : null;

  private readonly PageArchive? _archive;
  private readonly int[] _places = [];
  private readonly byte[]? _original;
  private readonly byte[][] _written = [];

  private ComicArchiveFile(PageArchive archive, byte[] original) {
    (this._archive, this._original, this.Kind) = (archive, original, archive.Kind);
    var members = archive.Members;
    this._places = [
      .. Enumerable.Range(0, members.Count).Where(i => _IsPage(members[i].Name))
        .OrderBy(i => members[i].Name, NaturalOrder.Instance).ThenBy(static i => i)
    ];
    if (this._places.Length == 0)
      throw new InvalidDataException("The archive has no pictures, and so is no comic book with pages.");

    this.PageNames = [.. this._places.Select(i => members[i].Name)];
    this.Information = Enumerable.Range(0, members.Count).FirstOrDefault(i => ComicInformation.IsNamed(members[i].Name), -1) is >= 0 and var place ? _ReadInformation(archive, place) : new();
  }

  private ComicArchiveFile(byte[][] pages, IReadOnlyList<string> extensions, byte[] information, IReadOnlyDictionary<string, string> fields, ComicArchiveKind kind) {
    (this._written, this.Kind, this.Information, this._information) = (pages, kind, fields, information);
    this.PageNames = [.. Enumerable.Range(0, pages.Length).Select(i => ComicInformation.PageName(i, pages.Length, extensions[i]))];
  }

  private readonly byte[] _information = [];

  /// <summary>The kind of archive the book is in.</summary>
  public ComicArchiveKind Kind { get; }

  /// <summary>The names of the pages in reading order.</summary>
  public IReadOnlyList<string> PageNames { get; }

  /// <summary>The fields of <c>ComicInfo.xml</c> by their names there, such as <c>Title</c> and <c>Series</c>.</summary>
  public IReadOnlyDictionary<string, string> Information { get; }

  #region reading

  private static Dictionary<string, string> _ReadInformation(PageArchive archive, int place) {
    try {
      return new(ComicInformation.Read(archive.Read(place)));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return []; // the pages do not need it
    }
  }

  /// <summary>Whether a file is a page: a picture, and none of those a Mac puts beside the files or a program hides.</summary>
  private static bool _IsPage(string name) {
    var parts = name.Split('/');
    return _pictures.Contains(Path.GetExtension(parts[^1])) && !parts[^1].StartsWith('.') && !parts.Contains("__MACOSX");
  }

  /// <summary>Whether bytes are an archive that says by a <c>ComicInfo.xml</c> that it is a comic book.</summary>
  /// <remarks>Any other archive of pictures is one by its name alone.</remarks>
  public static bool MatchesSignature(ReadOnlySpan<byte> header) {
    switch (PageArchive.KindOf(header)) {
      case ComicArchiveKind.Zip:
        // The first bytes of a file tell it where this is the first file in it, as it is in those written here.
        const int LOCAL_HEADER = 30;
        return header.Length >= LOCAL_HEADER + ComicInformation.FileName.Length && header[26] == ComicInformation.FileName.Length && header[27] == 0
          && ComicInformation.IsNamed(Encoding.Latin1.GetString(header.Slice(LOCAL_HEADER, ComicInformation.FileName.Length)))
          || _HasInformation(header);
      case ComicArchiveKind.Tar:
        return header.Length > ComicInformation.FileName.Length && header[ComicInformation.FileName.Length] == 0
          && ComicInformation.IsNamed(Encoding.Latin1.GetString(header[..ComicInformation.FileName.Length]));
      case null:
        return false;
      default:
        return _HasInformation(header);
    }
  }

  private static bool _HasInformation(ReadOnlySpan<byte> data) {
    try {
      return PageArchive.Open(data.ToArray()).Members.Any(static m => ComicInformation.IsNamed(m.Name));
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return false;
    }
  }

  /// <summary>Whether a file is a comic book by its name and the start of an archive.</summary>
  internal static bool IsNamed(FileInfo file) {
    if (file.Extension.ToLowerInvariant() is not (".cbz" or ".cbr" or ".cb7" or ".cbt" or ".cba"))
      return false;

    try {
      using var stream = file.OpenRead();
      var start = new byte[512];
      return PageArchive.KindOf(start.AsSpan(0, stream.ReadAtLeast(start, start.Length, false))) != null;
    } catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) {
      return false;
    }
  }

  /// <summary>Reads a comic book.</summary>
  /// <exception cref="InvalidDataException">The bytes are no archive, a damaged one, or one without pictures.</exception>
  /// <exception cref="NotSupportedException">The archive is encrypted, in several volumes, or packed by a method that is not read.</exception>
  public static ComicArchiveFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Reads a comic book. The bytes are kept, and must not be changed as long as pages are read.</summary>
  /// <exception cref="InvalidDataException">The bytes are no archive, a damaged one, or one without pictures.</exception>
  /// <exception cref="NotSupportedException">The archive is encrypted, in several volumes, or packed by a method that is not read.</exception>
  public static ComicArchiveFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(PageArchive.Open(data), data);
  }

  /// <summary>The bytes of a page as they are in the archive: a JPEG, a PNG, or what else it is.</summary>
  public byte[] GetPageData(int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, this.PageNames.Count);
    return this._archive == null ? this._written[index][..] : this._archive.Read(this._places[index]);
  }

  private RawImage _Decode(int index) {
    var data = this.GetPageData(index);
    // A book as the page of a book could go on without end.
    var format = FormatRegistry.DetectFromBytes(data);
    if (format is ImageFormat.Unknown or ImageFormat.ComicArchive || FormatRegistry.Read(data) is not { } picture)
      throw new InvalidDataException($"Page {index + 1}, \"{this.PageNames[index]}\", is no picture that can be read.");

    return this.Information.Count == 0 ? picture : _With(picture, [.. picture.Metadata?.TextEntries ?? [], .. this.Information.Select(static p => new TextMetadataEntry(_PREFIX + p.Key, p.Value))]);
  }

  /// <summary>The same picture with other texts.</summary>
  private static RawImage _With(RawImage picture, IReadOnlyList<TextMetadataEntry> texts) {
    var old = picture.Metadata;
    return new() {
      Width = picture.Width, Height = picture.Height, Format = picture.Format, PixelData = picture.PixelData,
      Palette = picture.Palette, PaletteCount = picture.PaletteCount, AlphaTable = picture.AlphaTable, ColorInfo = picture.ColorInfo, CfaInfo = picture.CfaInfo,
      Metadata = new() {
        Exif = old?.Exif, XmpPacket = old?.XmpPacket, Iptc = old?.Iptc, IccProfile = old?.IccProfile, IccProfileName = old?.IccProfileName, DpiX = old?.DpiX, DpiY = old?.DpiY, TextEntries = texts
      }
    };
  }

  /// <summary>How many pages the book has.</summary>
  public static int ImageCount(ComicArchiveFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.PageNames.Count;
  }

  /// <summary>The first page.</summary>
  public static RawImage ToRawImage(ComicArchiveFile file) => ToRawImage(file, 0);

  /// <summary>A page, decoded by the reader for what it is. Of a page that has several pictures it is the first.</summary>
  public static RawImage ToRawImage(ComicArchiveFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    return file._Decode(index);
  }

  /// <summary>The size of the first page and the number of pages, or <c>null</c> where this is no comic book.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = FromSpan(header);
      var page = file.GetPageData(0);
      var format = FormatRegistry.DetectFromBytes(page);
      if (format is ImageFormat.Unknown or ImageFormat.ComicArchive)
        return null;

      var info = FormatRegistry.GetEntry(format)?.ReadImageInfo?.Invoke(page)
        ?? (FormatRegistry.Read(page) is { } picture ? new ImageInfo(picture.Width, picture.Height, RawImage.BitsPerPixel(picture.Format)) : null);
      return info is { } known ? known with { Compression = file.Kind.ToString(), FrameCount = file.PageNames.Count } : null;
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  #endregion

  #region writing

  /// <summary>Makes a book of one page.</summary>
  /// <param name="image">The page. Its texts whose names start with <c>ComicInfo.</c> become the fields of the book.</param>
  public static ComicArchiveFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return FromPages([image]);
  }

  /// <summary>Makes a book of one page for a file of the stated name: a ZIP archive for <c>.cbz</c>, a TAR archive for <c>.cbt</c>.</summary>
  /// <exception cref="NotSupportedException">The name stands for RAR, 7z or ACE, which are not written.</exception>
  public static ComicArchiveFile FromRawImage(RawImage image, string extension) {
    ArgumentNullException.ThrowIfNull(image);
    return FromPages([image], kind: extension?.ToLowerInvariant() switch {
      ".cbt" => ComicArchiveKind.Tar,
      ".cbr" or ".cb7" or ".cba" => throw new NotSupportedException($"Comic books are written as .cbz and .cbt, not as {extension}."),
      _ => ComicArchiveKind.Zip
    });
  }

  /// <summary>Makes a book of pictures. Each page is a PNG, which loses nothing.</summary>
  /// <param name="pages">The pages in reading order.</param>
  /// <param name="information">The fields of <c>ComicInfo.xml</c>; without it they are taken from the texts of the first page.</param>
  /// <param name="kind"><see cref="ComicArchiveKind.Zip"/> or <see cref="ComicArchiveKind.Tar"/>.</param>
  public static ComicArchiveFile FromPages(IReadOnlyList<RawImage> pages, IReadOnlyDictionary<string, string>? information = null, ComicArchiveKind kind = ComicArchiveKind.Zip) {
    ArgumentNullException.ThrowIfNull(pages);
    if (pages.Count == 0)
      throw new ArgumentException("A comic book has at least one page.", nameof(pages));
    _CheckWritten(kind);

    var packed = new byte[pages.Count][];
    for (var i = 0; i < packed.Length; ++i) {
      var texts = pages[i].Metadata?.TextEntries ?? [];
      var others = texts.Where(static t => !t.Keyword.StartsWith(_PREFIX, StringComparison.Ordinal)).ToList();
      if (i == 0)
        information ??= texts.Where(static t => t.Keyword.StartsWith(_PREFIX, StringComparison.Ordinal))
          .GroupBy(static t => t.Keyword[_PREFIX.Length..]).ToDictionary(static g => g.Key, static g => g.First().Text);
      packed[i] = FormatRegistry.Write(others.Count == texts.Count ? pages[i] : _With(pages[i], others), ImageFormat.Png)
        ?? throw new InvalidOperationException($"Page {i + 1} cannot be written as PNG.");
    }

    var fields = ComicInformation.Write(information!, [.. pages.Select((p, i) => (p.Width, p.Height, packed[i].Length))]);
    return new(packed, [.. packed.Select(static _ => ".png")], fields, ComicInformation.Read(fields), kind);
  }

  /// <summary>Makes a book of picture files, such as JPEGs, which go into it as they are.</summary>
  /// <param name="pages">The files in reading order.</param>
  /// <param name="information">The fields of <c>ComicInfo.xml</c>.</param>
  /// <param name="kind"><see cref="ComicArchiveKind.Zip"/> or <see cref="ComicArchiveKind.Tar"/>.</param>
  /// <exception cref="InvalidDataException">A file is no picture, or none of a kind that comic books have as pages.</exception>
  public static ComicArchiveFile FromPageData(IReadOnlyList<byte[]> pages, IReadOnlyDictionary<string, string>? information = null, ComicArchiveKind kind = ComicArchiveKind.Zip) {
    ArgumentNullException.ThrowIfNull(pages);
    if (pages.Count == 0)
      throw new ArgumentException("A comic book has at least one page.", nameof(pages));
    _CheckWritten(kind);

    var extensions = new string[pages.Count];
    var sizes = new (int Width, int Height, int Length)[pages.Count];
    for (var i = 0; i < sizes.Length; ++i) {
      var entry = FormatRegistry.GetEntry(FormatRegistry.DetectFromBytes(pages[i]));
      if (entry == null || !_pictures.Contains(entry.PrimaryExtension) || FormatRegistry.Read(pages[i]) is not { } picture)
        throw new InvalidDataException($"Page {i + 1} is no picture of a kind that comic books have as pages.");
      (extensions[i], sizes[i]) = (entry.PrimaryExtension, (picture.Width, picture.Height, pages[i].Length));
    }

    var fields = ComicInformation.Write(information ?? new Dictionary<string, string>(), sizes);
    return new([.. pages.Select(static p => p[..])], extensions, fields, ComicInformation.Read(fields), kind);
  }

  private static void _CheckWritten(ComicArchiveKind kind) {
    if (kind is not (ComicArchiveKind.Zip or ComicArchiveKind.Tar))
      throw new NotSupportedException($"Comic books are written as ZIP and TAR archives, not as {kind}.");
  }

  /// <summary>Writes the book. One that was read from a ZIP or TAR archive is returned as it was; from any other kind it becomes a ZIP archive.</summary>
  public static byte[] ToBytes(ComicArchiveFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return ToBytes(file, file.Kind is ComicArchiveKind.Tar ? ComicArchiveKind.Tar : ComicArchiveKind.Zip);
  }

  /// <summary>Writes the book as an archive of the stated kind, with every file in it, the pages among them, as it is.</summary>
  /// <param name="file">The book.</param>
  /// <param name="kind"><see cref="ComicArchiveKind.Zip"/> or <see cref="ComicArchiveKind.Tar"/>.</param>
  public static byte[] ToBytes(ComicArchiveFile file, ComicArchiveKind kind) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckWritten(kind);
    if (file._original != null && file.Kind == kind)
      return file._original[..];

    IEnumerable<(string Name, byte[] Data)> members = file._archive is { } archive
      ? Enumerable.Range(0, archive.Members.Count).OrderBy(i => ComicInformation.IsNamed(archive.Members[i].Name) ? 0 : 1).Select(i => (archive.Members[i].Name, archive.Read(i)))
      : file._written.Select((page, i) => (file.PageNames[i], page)).Prepend((ComicInformation.FileName, file._information));
    return kind == ComicArchiveKind.Tar ? _WriteTar(members) : _WriteZip(members, file._archive?.Comment ?? []);
  }

  /// <summary>The time every file is given, so that the same pages make the same bytes: the first ZIP knows.</summary>
  private static readonly DateTimeOffset _time = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

  private static byte[] _WriteZip(IEnumerable<(string Name, byte[] Data)> members, byte[] comment) {
    using var result = new MemoryStream();
    using (var archive = new ZipArchive(result, ZipArchiveMode.Create, true, Encoding.UTF8)) {
      foreach (var (name, data) in members) {
        // Pictures are packed already.
        var entry = archive.CreateEntry(name, _pictures.Contains(Path.GetExtension(name)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        entry.LastWriteTime = _time;
        using var stream = entry.Open();
        stream.Write(data);
      }

      if (comment.Length > 0)
        archive.Comment = Encoding.UTF8.GetString(comment);
    }

    return result.ToArray();
  }

  private static byte[] _WriteTar(IEnumerable<(string Name, byte[] Data)> members) {
    using var result = new MemoryStream();
    using (var archive = new TarWriter(result, TarEntryFormat.Gnu, true))
      foreach (var (name, data) in members)
        archive.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name) { ModificationTime = _time, AccessTime = _time, ChangeTime = _time, DataStream = new MemoryStream(data, false) });
    return result.ToArray();
  }

  #endregion
}
