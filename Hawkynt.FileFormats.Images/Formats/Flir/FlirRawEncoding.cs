namespace FileFormat.Flir;

/// <summary>How a frame's sensor counts are stored in its raw data record.</summary>
public enum FlirRawEncoding {
  /// <summary>Tightly packed sixteen-bit counts in the record's own byte order.</summary>
  Uncompressed,
  /// <summary>A sixteen-bit grey PNG whose samples are byte-swapped, as FLIR cameras write them.</summary>
  Png,
  /// <summary>A JPEG-LS stream (CSQ sequences).</summary>
  JpegLs,
}
