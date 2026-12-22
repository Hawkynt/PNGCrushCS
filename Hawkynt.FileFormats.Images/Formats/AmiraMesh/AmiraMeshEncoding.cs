namespace FileFormat.AmiraMesh;

/// <summary>How the data sections are stored, as the first header line declares it.</summary>
public enum AmiraMeshEncoding {
  /// <summary><c>BINARY-LITTLE-ENDIAN</c>.</summary>
  BinaryLittleEndian,
  /// <summary><c>BINARY</c>, which is big-endian.</summary>
  BinaryBigEndian,
  /// <summary><c>ASCII</c>: whitespace-separated decimal numbers.</summary>
  Ascii,
}
