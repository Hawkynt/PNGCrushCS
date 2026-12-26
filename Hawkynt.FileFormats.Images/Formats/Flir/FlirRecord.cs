namespace FileFormat.Flir;

/// <summary>One entry of an FFF record directory with the bytes it points at, kept verbatim.</summary>
/// <param name="Type">The record type: 1 raw data, 0x0E embedded image, 0x20 camera info, 0x22 palette, …</param>
/// <param name="Subtype">For raw data 1 big-endian, 2 little-endian, 3 PNG, 4 JPEG-LS; otherwise usually 0 or 1.</param>
/// <param name="Version">The record's own version number.</param>
/// <param name="Index">The directory's index id.</param>
/// <param name="Parent">The parent field, usually 0.</param>
/// <param name="ObjectNumber">The object number field, usually 0.</param>
/// <param name="Checksum">The checksum field; 0 where the writer kept none.</param>
/// <param name="Data">The record's bytes.</param>
public sealed record FlirRecord(int Type, int Subtype, uint Version, uint Index, uint Parent, uint ObjectNumber, uint Checksum, byte[] Data) {
  public const int RawData = 0x01;
  public const int EmbeddedImage = 0x0E;
  public const int CameraInfo = 0x20;
  public const int PaletteInfo = 0x22;
}
