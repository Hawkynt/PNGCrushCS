using System;

namespace FileFormat.KofaxKfx;

/// <summary>Assembles Kofax Group 4 fax image file bytes.</summary>
public static class KofaxKfxWriter {

  public static byte[] ToBytes(KofaxKfxFile file) {
    ArgumentNullException.ThrowIfNull(file);

    // The file is the bitmap and nothing else. A size used to be written into its first six bytes
    // as though there were a header; the pixels copied over it straight after, and a picture
    // shorter than six bytes failed with an index out of range instead.
    if (file.Width != KofaxKfxFile.RowWidth)
      throw new ArgumentException($"A Kofax KFX is {KofaxKfxFile.RowWidth} pixels wide, not {file.Width}.", nameof(file));
    if (file.Height < 1)
      throw new ArgumentException($"A Kofax KFX needs at least one row, not {file.Height}.", nameof(file));

    var pixelBytes = file.Height * KofaxKfxFile.BytesPerRow;
    if (file.PixelData.Length < pixelBytes)
      throw new ArgumentException($"{file.Height} rows need {pixelBytes} bytes of pixel data, not {file.PixelData.Length}.", nameof(file));

    return file.PixelData[..pixelBytes];
  }
}
