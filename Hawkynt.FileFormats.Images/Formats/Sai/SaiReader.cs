using System;
using System.IO;

namespace FileFormat.Sai;

/// <summary>Reads PaintTool SAI documents (<c>.sai</c>) from bytes, streams, or file paths.</summary>
public static class SaiReader {

  /// <summary>Above this many pixels a canvas has to come with a fitting number of bytes.</summary>
  private const long _PlausiblePixels = 1L << 24;

  private const int _PixelsPerByte = 4096;

  public static SaiFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PaintTool SAI document not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static SaiFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static SaiFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static SaiFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var volume = new SaiVolume(data);
    return new(data, volume, Read(volume, data.Length, false));
  }

  /// <summary>Reads what the document says, and refuses a canvas that its size makes unlikely.</summary>
  internal static SaiDocument Read(SaiVolume volume, int size, bool isCanvasOnly) {
    var document = SaiDocument.Read(volume, isCanvasOnly);
    var pixels = (long)document.Width * document.Height;
    if (pixels > _PlausiblePixels && pixels / _PixelsPerByte > size)
      throw new InvalidDataException($"A canvas of {document.Width} by {document.Height} pixels does not come in {size} bytes.");

    return document;
  }
}
