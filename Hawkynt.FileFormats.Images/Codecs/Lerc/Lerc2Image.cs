namespace FileFormat.Codecs.Lerc;

/// <summary>
/// The element types a LERC2 blob can carry. The numeric values are the codes stored in the blob
/// header, so they must not be renumbered.
/// </summary>
internal enum Lerc2DataType {
  Char = 0,
  Byte = 1,
  Short = 2,
  UShort = 3,
  Int = 4,
  UInt = 5,
  Float = 6,
  Double = 7,
}

/// <summary>
/// A decoded LERC2 raster: every band of the blob, with its values in the native element type.
/// </summary>
/// <param name="Width">Columns per band.</param>
/// <param name="Height">Rows per band.</param>
/// <param name="Depth">Values per pixel (for example 3 for interleaved RGB).</param>
/// <param name="Bands">Number of bands decoded from the concatenated blobs.</param>
/// <param name="DataType">The <see cref="Lerc2DataType"/> code of the elements.</param>
/// <param name="Values">
/// Little-endian element bytes laid out <c>[band][row][col][depth]</c>. Invalid pixels hold what the
/// reference decoder leaves there: zero, except for the lossless floating-point mode, which stores
/// every pixel.
/// </param>
/// <param name="Mask">
/// One byte per pixel laid out <c>[band][row][col]</c>, 1 for valid and 0 for invalid, or
/// <see langword="null"/> when every pixel of every band is valid.
/// </param>
internal sealed record Lerc2Image(int Width, int Height, int Depth, int Bands, int DataType, byte[] Values, byte[]? Mask);
