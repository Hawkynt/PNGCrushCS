namespace FileFormat.ComicArchive;

/// <summary>The kinds of archive comic books come in.</summary>
public enum ComicArchiveKind {

  /// <summary>ZIP, named <c>.cbz</c>.</summary>
  Zip,

  /// <summary>RAR of versions 1.5 to 7, named <c>.cbr</c>.</summary>
  Rar,

  /// <summary>7z, named <c>.cb7</c>.</summary>
  SevenZip,

  /// <summary>TAR, alone or packed with gzip, bzip2, xz or Zstandard, named <c>.cbt</c>.</summary>
  Tar,

  /// <summary>ACE, named <c>.cba</c>.</summary>
  Ace
}
