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

  // Inspect the SOF before the JPEG reader can allocate from untrusted coded dimensions.
  internal static void ValidateJpeg(ReadOnlySpan<byte> jpeg, int width, int height, int count, int visibleCount) {
    if (jpeg.Length < 4 || jpeg[0] != 0xff || jpeg[1] != 0xd8
        || JpegChunkLayout.FirstImageLength(jpeg) != jpeg.Length)
      throw new InvalidDataException("SMV packet must contain one complete JPEG.");
    var pos = 2;
    while (pos < jpeg.Length - 1) {
      if (jpeg[pos++] != 0xff)
        break;
      while (pos < jpeg.Length && jpeg[pos] == 0xff)
        ++pos;
      if (pos >= jpeg.Length)
        break;
      var marker = jpeg[pos++];
      if (marker is 0xda or 0xd9)
        break;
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
        var h = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 3)..]);
        var w = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(pos + 5)..]);
        if (w != width || h < (long)height * visibleCount || h > (long)height * count
            || (long)w * h > MaxPixels)
          throw new InvalidDataException("SMV JPEG coded dimensions disagree with the visible stack.");
        return;
      }
      pos += size;
    }
    throw new InvalidDataException("SMV JPEG has no baseline frame header.");
  }
}
