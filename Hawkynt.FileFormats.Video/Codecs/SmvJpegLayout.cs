using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Geometry shared by the SigmaTel JPEG codec and its container.</summary>
internal static class SmvJpegLayout {

  internal const int MaxU24 = 0xFFFFFF;
  internal const int MaxPixels = 64 * 1024 * 1024;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("SMVJ");

  internal static int GroupSize(MediaStreamInfo stream, bool allowDefault = false) {
    var extra = stream.CodecPrivateData.Span;
    if (extra.IsEmpty && allowDefault)
      return 1;
    if (extra.Length != 4)
      throw new InvalidDataException("SMV JPEG requires a four-byte frames-per-JPEG count.");
    var count = BinaryPrimitives.ReadInt32LittleEndian(extra);
    ValidateGeometry(stream.Width, stream.Height, count);
    return count;
  }

  internal static void ValidateGeometry(int width, int height, int count) {
    if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue || count <= 0
        || (long)height * count > ushort.MaxValue || (long)width * height * count > MaxPixels)
      throw new InvalidDataException("SMV JPEG has invalid or excessive stacked picture geometry.");
  }

  internal static byte[] Extra(int count) {
    var bytes = new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, count);
    return bytes;
  }

  /// <summary>Reads the coded width and height from a baseline JPEG's frame header.</summary>
  internal static (int Width, int Height) FrameSize(ReadOnlySpan<byte> jpeg) {
    var pos = 2;
    if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8)
      throw new InvalidDataException("SMV block does not start with a JPEG.");
    while (pos <= jpeg.Length - 4) {
      if (jpeg[pos] != 0xff)
        break;
      var marker = jpeg[pos + 1];
      if (marker == 0xff) {
        ++pos;
        continue;
      }
      var size = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 2)..]);
      if (size < 2 || size > jpeg.Length - pos - 2 || marker is 0xd9 or 0xda)
        break;
      if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc)) {
        if (marker != 0xc0 || size < 8)
          throw new NotSupportedException("SMV JPEG supports only eight-bit baseline JPEG (SOF0).");
        return (BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 5)..]));
      }
      pos += 2 + size;
    }
    throw new InvalidDataException("SMV JPEG has no frame header before its scan.");
  }

  // Inspect the SOF before the JPEG reader can allocate from untrusted coded dimensions.
  internal static void ValidateJpeg(ReadOnlySpan<byte> jpeg, int width, int height, int count, int visibleCount) {
    if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8
        || JpegChunkLayout.FirstImageLength(jpeg) != jpeg.Length)
      throw new InvalidDataException("SMV packet must contain one complete JPEG.");
    var pos = 2;
    var foundFrame = false;
    var foundScan = false;
    while (pos < jpeg.Length - 1) {
      if (jpeg[pos++] != 0xff)
        break;
      while (pos < jpeg.Length && jpeg[pos] == 0xff)
        ++pos;
      if (pos >= jpeg.Length)
        break;
      var marker = jpeg[pos++];
      if (marker == 0xd9)
        break;
      if (marker == 0xd8)
        throw new InvalidDataException("SMV JPEG contains a nested image.");
      if (marker is 0x01 or >= 0xd0 and <= 0xd7)
        continue;
      if (pos > jpeg.Length - 2)
        break;
      var size = BinaryPrimitives.ReadUInt16BigEndian(jpeg[pos..]);
      if (size < 2 || size > jpeg.Length - pos)
        break;
      if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc)) {
        if (marker != 0xc0 || size < 8 || jpeg[pos + 2] != 8)
          throw new NotSupportedException("SMV JPEG supports only eight-bit baseline JPEG (SOF0).");
        if (foundFrame || foundScan)
          throw new InvalidDataException("SMV JPEG contains multiple frame headers.");
        var components = jpeg[pos + 7];
        if (components is not (1 or 3 or 4) || size != 8 + 3 * components)
          throw new InvalidDataException("SMV JPEG has an invalid component count or frame header length.");
        for (var i = 0; i < components; ++i) {
          var sampling = jpeg[pos + 9 + 3 * i];
          if ((sampling >> 4) is < 1 or > 4 || (sampling & 15) is < 1 or > 4)
            throw new InvalidDataException("SMV JPEG has invalid sampling factors.");
        }
        var h = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 3)..]);
        var w = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 5)..]);
        // FFmpeg's picture height is the JPEG's divided by the frames per JPEG (mjpegdec.c);
        // the rows left over by that division belong to no picture.
        _ = visibleCount;
        if (w != width || h / count != height || (long)w * h > MaxPixels)
          throw new InvalidDataException("SMV JPEG coded dimensions disagree with the visible stack.");
        foundFrame = true;
      }
      if (marker == 0xda) {
        if (!foundFrame || size < 6 || jpeg[pos + 2] == 0 || size != 6 + 2 * jpeg[pos + 2])
          throw new InvalidDataException("SMV JPEG has an invalid scan header.");
        foundScan = true;
        pos += size;
        // Entropy bytes are not marker segments; skip stuffed bytes and restart markers.
        while (pos < jpeg.Length - 1) {
          var next = jpeg[pos..].IndexOf((byte)0xff);
          if (next < 0) {
            pos = jpeg.Length;
            break;
          }
          pos += next;
          if (pos == jpeg.Length - 1)
            break;
          var following = jpeg[pos + 1];
          if (following == 0xff) {
            ++pos;
            continue;
          }
          if (following is 0x00 or >= 0xd0 and <= 0xd7) {
            pos += 2;
            continue;
          }
          break;
        }
      } else
        pos += size;
    }
    if (!foundFrame || !foundScan)
      throw new InvalidDataException("SMV JPEG has no baseline frame or scan header.");
  }
}
