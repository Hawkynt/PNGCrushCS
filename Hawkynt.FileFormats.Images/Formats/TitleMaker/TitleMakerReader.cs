using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Gif;

namespace FileFormat.TitleMaker;

/// <summary>Reads Title-Maker executables. Nothing in the stub is interpreted or run.</summary>
public static class TitleMakerReader {

  public static TitleMakerFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Title-Maker file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TitleMakerFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TitleMakerFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static TitleMakerFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 2 + TitleMakerFile.IndexSize || data[0] != (byte)'M' || data[1] != (byte)'Z')
      throw new InvalidDataException("Not a Title-Maker executable: no MZ stub.");
    if (!TryReadIndex(data, out var offsets))
      throw new InvalidDataException("Not a Title-Maker executable: the trailing index does not point at four GIF displays.");

    var displays = new byte[TitleMakerDisplays.Count][];
    for (var i = 0; i < displays.Length; ++i) {
      var gif = data[(int)offsets[i]..(int)_End(offsets, i, data.Length)];
      var display = (TitleMakerDisplay)i;
      TitleMakerGifStream.Check(gif, display);

      // The block walk bounded the raster; now the GIF reader decodes it, and every pixel must name a colour.
      displays[i] = gif.ToArray();
      var file = GifReader.FromBytes(displays[i]);
      if (file.Frames.Count != 1)
        throw new InvalidDataException($"Title-Maker {display} display decodes to {file.Frames.Count} frames.");
    }

    var result = new TitleMakerFile { Stub = data[..(int)offsets[0]].ToArray(), Displays = displays };
    for (var i = 0; i < displays.Length; ++i)
      TitleMakerFile.ToRawImage(result, i);

    return result;
  }

  /// <summary>Reads the trailing index and checks it frames four GIF streams that each end in a trailer, without decoding them.</summary>
  internal static bool TryReadIndex(ReadOnlySpan<byte> data, out uint[] offsets) {
    offsets = [];
    if (data.Length < 2 + 13 * TitleMakerDisplays.Count + TitleMakerFile.IndexSize || data[0] != (byte)'M' || data[1] != (byte)'Z')
      return false;

    var index = data[^TitleMakerFile.IndexSize..];
    var found = new uint[TitleMakerDisplays.Count];
    for (var i = 0; i < found.Length; ++i)
      found[i] = BinaryPrimitives.ReadUInt32LittleEndian(index[(i * 4)..]);

    var limit = (uint)(data.Length - TitleMakerFile.IndexSize);
    for (var i = 0; i < found.Length; ++i) {
      var start = found[i];
      var end = _End(found, i, data.Length);
      // Compared as long: an offset near uint.MaxValue would otherwise wrap past the end check.
      if (start < 2 || end > limit || (long)start + 13 > end)
        return false;
      if (!data.Slice((int)start, 4).SequenceEqual("GIF8"u8) || data[(int)end - 1] != 0x3B)
        return false;
    }

    offsets = found;
    return true;
  }

  private static uint _End(uint[] offsets, int i, int length)
    => i + 1 < offsets.Length ? offsets[i + 1] : (uint)(length - TitleMakerFile.IndexSize);
}
