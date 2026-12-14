using System;
using System.Buffers.Binary;

namespace Crush.Viewer;

/// <summary>The two things a viewer needs from a JPEG's EXIF block: which way up it is, and its preview.</summary>
/// <remarks>
/// <para>
/// A camera stores every picture the way the sensor was held and writes down in the Orientation tag
/// (0x0112 of IFD0, TIFF 6.0 / EXIF 2.3 §4.6.4) how to turn it upright, so a viewer that ignores
/// the tag shows every portrait photograph lying on its side. The same block normally carries a
/// small JPEG preview in IFD1 (JPEGInterchangeFormat 0x0201 and JPEGInterchangeFormatLength 0x0202),
/// usually 160 by 120, which is all a thumbnail cell needs and costs a fraction of a millisecond to
/// decode against the better part of a second for the picture itself.
/// </para>
/// <para>
/// Only the APP1 segments in front of the first scan are looked at, and nothing is copied until the
/// preview is asked for: this runs on every file the thumbnail list shows. A malformed block gives
/// the defaults — upright, no preview — rather than an exception, because a broken EXIF block in an
/// otherwise good picture must not cost the picture.
/// </para>
/// </remarks>
internal readonly record struct ExifPeek(int Orientation, int PreviewOffset, int PreviewLength) {

  /// <summary>Upright, no preview.</summary>
  internal static ExifPeek None => new(1, 0, 0);

  /// <summary>Whether a preview was found.</summary>
  internal bool HasPreview => this.PreviewLength > 0;

  /// <summary>The preview's bytes within the file the peek was taken of.</summary>
  internal ReadOnlySpan<byte> Preview(ReadOnlySpan<byte> jpeg) => this.HasPreview ? jpeg.Slice(this.PreviewOffset, this.PreviewLength) : [];

  /// <summary>Reads the orientation and preview location of a JPEG file's EXIF block.</summary>
  internal static ExifPeek Read(ReadOnlySpan<byte> jpeg) {
    if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
      return None;

    var position = 2;
    while (position + 4 <= jpeg.Length) {
      if (jpeg[position] != 0xFF)
        return None;

      var marker = jpeg[position + 1];
      if (marker == 0xFF) {
        ++position;
        continue;
      }

      // Start of scan or of a frame: the metadata segments are all in front of these.
      if (marker == 0xDA || marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
        return None;

      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 2)..]);
      if (length < 2 || position + 2 + length > jpeg.Length)
        return None;

      if (marker == 0xE1 && length >= 8 && jpeg.Slice(position + 4, 6).SequenceEqual("Exif\0\0"u8)) {
        var tiffStart = position + 10;
        return _Tiff(jpeg.Slice(tiffStart, length - 8), tiffStart);
      }

      position += 2 + length;
    }

    return None;
  }

  private static ExifPeek _Tiff(ReadOnlySpan<byte> tiff, int tiffStart) {
    if (tiff.Length < 8)
      return None;

    bool little;
    if (tiff[0] == 'I' && tiff[1] == 'I')
      little = true;
    else if (tiff[0] == 'M' && tiff[1] == 'M')
      little = false;
    else
      return None;

    if (_U16(tiff, 2, little) != 42)
      return None;

    var orientation = 1;
    var previewOffset = 0;
    var previewLength = 0;

    var ifd0 = (int)_U32(tiff, 4, little);
    if (!_Ifd(tiff, ifd0, little, out var ifd0Count))
      return None;

    for (var i = 0; i < ifd0Count; ++i) {
      var entry = ifd0 + 2 + i * 12;
      if (_U16(tiff, entry, little) == 0x0112 && _U16(tiff, entry + 2, little) == 3)
        orientation = _U16(tiff, entry + 8, little);
    }

    var ifd1 = (long)_U32(tiff, ifd0 + 2 + ifd0Count * 12, little);
    if (ifd1 > 0 && ifd1 < tiff.Length && _Ifd(tiff, (int)ifd1, little, out var ifd1Count)) {
      for (var i = 0; i < ifd1Count; ++i) {
        var entry = (int)ifd1 + 2 + i * 12;
        var tag = _U16(tiff, entry, little);
        var value = _U16(tiff, entry + 2, little) == 3 ? _U16(tiff, entry + 8, little) : _U32(tiff, entry + 8, little);
        if (tag == 0x0201)
          previewOffset = (int)Math.Min(value, int.MaxValue);
        else if (tag == 0x0202)
          previewLength = (int)Math.Min(value, int.MaxValue);
      }

      // A preview that runs off the end of the block, or does not start like a JPEG, is not one.
      if (previewLength < 2 || previewOffset <= 0 || (long)previewOffset + previewLength > tiff.Length
          || tiff[previewOffset] != 0xFF || tiff[previewOffset + 1] != 0xD8) {
        previewOffset = 0;
        previewLength = 0;
      }
    }

    if (orientation is < 1 or > 8)
      orientation = 1;

    return new(orientation, previewLength > 0 ? tiffStart + previewOffset : 0, previewLength);
  }

  private static bool _Ifd(ReadOnlySpan<byte> tiff, int offset, bool little, out int count) {
    count = 0;
    if (offset < 8 || offset + 2 > tiff.Length)
      return false;

    count = _U16(tiff, offset, little);
    return offset + 2 + count * 12 + 4 <= tiff.Length;
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int offset, bool little)
    => little ? BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]) : BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

  private static uint _U32(ReadOnlySpan<byte> data, int offset, bool little)
    => little ? BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]) : BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
}
