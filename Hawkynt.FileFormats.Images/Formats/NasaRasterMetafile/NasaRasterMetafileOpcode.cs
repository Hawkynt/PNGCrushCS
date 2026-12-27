namespace FileFormat.NasaRasterMetafile;

/// <summary>The opcodes of a raster metafile: the top four bits of a 16-bit word (NASA-TM-102588, A.2).</summary>
internal enum NasaRasterMetafileOpcode {
  RunLength = 0x0,
  PixelData = 0x1,
  Intensity = 0x2,
  ColorNumber = 0x3,
  StartFrame = 0x4,
  LoadY = 0x5,
  EndLine = 0x6,
  EndFrame = 0x7,
  ApplicationData = 0xA,
  Map = 0xB,
  Continuation = 0xC,
  LoadX = 0xD,
  Header = 0xE,
  NoOperation = 0xF,
}
