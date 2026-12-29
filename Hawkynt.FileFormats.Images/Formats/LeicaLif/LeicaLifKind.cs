namespace FileFormat.LeicaLif;

/// <summary>Which of Leica's image files a file is.</summary>
public enum LeicaLifKind {

  /// <summary>LIF: a tree of elements and the memory blocks of all of them.</summary>
  Container,

  /// <summary>LOF: one image with its memory block.</summary>
  ObjectFile,

  /// <summary>XLEF, XLCF or XLLF: a folder, which names the files of its images.</summary>
  Folder,

  /// <summary>XLIF: the description of one image, whose samples are in the files it names.</summary>
  Description,
}
