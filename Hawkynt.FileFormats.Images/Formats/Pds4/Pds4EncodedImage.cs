namespace FileFormat.Pds4;

/// <summary>A picture that is stored as a file of another format, as browse products and thumbnails are.</summary>
/// <param name="DataFileName">The file beside the label.</param>
/// <param name="Offset">Where in it the picture begins.</param>
/// <param name="Standard">What the label calls the format: GIF, J2C, JP2, JPEG, PNG or TIFF.</param>
public sealed record Pds4EncodedImage(string DataFileName, long Offset, string Standard) {

  /// <summary>How many bytes the picture takes, or <c>null</c> where the label leaves it open.</summary>
  public long? Length { get; internal init; }
}
