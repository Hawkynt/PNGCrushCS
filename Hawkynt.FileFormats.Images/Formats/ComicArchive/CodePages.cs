using System.Text;

namespace FileFormat.ComicArchive;

/// <summary>The character set of names from the time before Unicode.</summary>
internal static class CodePages {

  /// <summary>Code page 437, which PKZIP, RAR and ACE wrote names in under DOS.</summary>
  public static Encoding Oem { get; } = _Load();

  private static Encoding _Load() {
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    return Encoding.GetEncoding(437);
  }
}
