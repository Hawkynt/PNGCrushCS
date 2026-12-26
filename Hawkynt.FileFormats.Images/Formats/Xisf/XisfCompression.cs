namespace FileFormat.Xisf;

/// <summary>How the writer compresses the image data blocks it attaches.</summary>
public enum XisfCompression {
  None,
  Zlib,
  ZlibShuffled,
  Zstd,
  ZstdShuffled,
}
