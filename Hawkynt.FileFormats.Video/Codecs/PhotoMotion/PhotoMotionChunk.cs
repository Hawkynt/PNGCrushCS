namespace FileFormat.Codecs.PhotoMotion;

/// <summary>The chunk types of PhotoMotion films. A chunk is its type, 16 bits, the length of its data, 32 bits, and the data.</summary>
internal static class PhotoMotionChunk {

  public const int PreambleSize = 6;

  public const ushort Header = 0x00;
  public const ushort Raw = 0x02;
  public const ushort Masked = 0x04;
  public const ushort Strips = 0x05;
  public const ushort Runs = 0x08;
  public const ushort RunsHalfWidth = 0x0C;
  public const ushort StripsHalfWidth = 0x0D;
  public const ushort RunsHalfSize = 0x0E;
  public const ushort StripsHalfSize = 0x0F;
  public const ushort Sound8000 = 0x15;
  public const ushort Sound11025 = 0x16;
  public const ushort FullPalette = 0x30;
  public const ushort Palette = 0x31;

  public static bool IsPicture(ushort type) => type is Raw or Masked or Strips or Runs or (>= RunsHalfWidth and <= StripsHalfSize);
  public static bool IsPalette(ushort type) => type is FullPalette or Palette;
}
