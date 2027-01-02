using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.ComicArchive;

/// <summary>A file inside an archive.</summary>
/// <param name="Name">Its path, with <c>/</c> between the folders.</param>
/// <param name="Size">How many bytes it unpacks to, as the archive states.</param>
internal readonly record struct ArchiveMember(string Name, long Size);

/// <summary>An archive of any of the kinds comic books come in, known by its first bytes.</summary>
internal abstract class PageArchive {

  /// <summary>The most a file may unpack to for each packed byte: a RAR 5 match makes 4100 bytes out of one bit.</summary>
  private const long _MOST_PER_BYTE = 4100 * 8;

  /// <summary>As far as a size goes that is not set aside before it is reached: what bzip2 unpacks grows step by step.</summary>
  protected static int CheckGrowing(string name, long size)
    => size >= 0 && size <= Array.MaxLength ? (int)size : throw new InvalidDataException($"The archive states {size} bytes for \"{name}\", which is more than can be read.");

  /// <summary>What a file may unpack to however little is packed.</summary>
  private const long _ALWAYS_ALLOWED = 1 << 16;

  /// <summary>The kind of the archive.</summary>
  public abstract ComicArchiveKind Kind { get; }

  /// <summary>The files of the archive in its own order, without folders and links.</summary>
  public abstract IReadOnlyList<ArchiveMember> Members { get; }

  /// <summary>The comment of a ZIP archive, where ComicBookInfo lies.</summary>
  public virtual byte[] Comment => [];

  /// <summary>Unpacks a file and checks it against its checksum.</summary>
  public abstract byte[] Read(int index);

  /// <summary>Which kind of archive the bytes start as, or <c>null</c>.</summary>
  public static ComicArchiveKind? KindOf(ReadOnlySpan<byte> data)
    => data.StartsWith("PK\u0003\u0004"u8) || data.StartsWith("PK\u0005\u0006"u8) ? ComicArchiveKind.Zip
      : data.StartsWith("Rar!\u001A\u0007"u8) ? ComicArchiveKind.Rar
      : data.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]) ? ComicArchiveKind.SevenZip
      : data.Length >= 14 && data[7..].StartsWith("**ACE**"u8) ? ComicArchiveKind.Ace
      : TarPages.IsTar(data) ? ComicArchiveKind.Tar
      : null;

  /// <summary>Opens an archive.</summary>
  /// <exception cref="InvalidDataException">The bytes are no archive of a known kind, or a damaged one.</exception>
  public static PageArchive Open(byte[] data) {
    try {
      return KindOf(data) switch {
        ComicArchiveKind.Zip => new ZipPages(data),
        ComicArchiveKind.Rar => new RarPages(data),
        ComicArchiveKind.SevenZip => new SevenZipPages(data),
        ComicArchiveKind.Ace => new AcePages(data),
        ComicArchiveKind.Tar => new TarPages(data),
        _ => throw new InvalidDataException("This is no ZIP, RAR, 7z, TAR or ACE archive.")
      };
    } catch (Exception failure) when (IsDamage(failure)) {
      throw new InvalidDataException("The archive is damaged: " + failure.Message, failure);
    }
  }

  /// <summary>Whether an exception of a decoder means that what it was given is damaged.</summary>
  protected static bool IsDamage(Exception failure)
    => failure is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException;

  /// <summary>Refuses a size that the packed bytes cannot hold, before memory is set aside for it.</summary>
  protected static int CheckSize(string name, long size, long packed)
    => size >= 0 && size <= Array.MaxLength && size <= _ALWAYS_ALLOWED + packed * _MOST_PER_BYTE ? (int)size
      : throw new InvalidDataException($"The archive states {size} bytes for \"{name}\", which {packed} packed bytes cannot hold.");

  /// <summary>A path with one kind of separator, without a root and without the folder it starts from.</summary>
  protected static string CleanName(string name) {
    name = name.Replace('\\', '/').TrimStart('/');
    while (name.StartsWith("./", StringComparison.Ordinal))
      name = name[2..].TrimStart('/');
    return name;
  }
}
