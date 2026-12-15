using System;
using System.Buffers.Binary;
using FileFormat.Mp4;
using FileFormat.Riff;

namespace FileFormat.Crm;

/// <summary>Visible sensor rectangle within the coded readout, in pixels.</summary>
public readonly record struct CrmActiveArea(int Left, int Top, int Width, int Height);

/// <summary>Canon CMP1 compression parameters, distinct from the visual sample entry's display size.</summary>
/// <remarks>
/// Field positions are documented in CRM-SPEC.md from the public crm-container parser
/// and C200 structural capture. No codec is instantiated. An absent or inconsistent
/// IAD1 rectangle is not guessed from the coded and displayed dimensions.
/// </remarks>
public sealed record CrmCompressionInfo(
  ushort Version, uint CodedWidth, uint CodedHeight, uint TileWidth, uint TileHeight,
  byte BitsPerSample, byte MedianBits, byte PlaneCount, byte CfaLayout,
  byte EncodingType, byte WaveletLevels, uint MediaHeaderSize, CrmActiveArea? ActiveArea) {

  internal static CrmCompressionInfo? Parse(ReadOnlyMemory<byte> entry, int displayWidth, int displayHeight) {
    foreach (var box in BoxScanner.Walk(entry, 0, entry.Length)) {
      if (box.Type != new FourCC("CRAW") || box.Body.Length < 78)
        return null;

      ReadOnlyMemory<byte> compression = default;
      ReadOnlyMemory<byte> active = default;
      foreach (var child in BoxScanner.Children(entry, box, 78)) {
        if (child.Type == new FourCC("CMP1"))
          compression = child.Body;
        else if (child.Type == new FourCC("CDI1"))
          foreach (var crop in BoxScanner.Children(entry, child, 4))
            if (crop.Type == new FourCC("IAD1"))
              active = crop.Body;
      }

      if (compression.Length < 32)
        return null;

      var data = compression.Span;
      var width = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
      var height = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
      var bits = data[24];
      var planes = (byte)(data[25] >> 4);
      var median = bits;
      if (planes == 4 && data.Length > 84 && (data[32] & 0x80) != 0 && (data[56] & 0x40) != 0)
        median = data[84];

      return new(
        BinaryPrimitives.ReadUInt16BigEndian(data[4..]), width, height,
        BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]),
        bits, median, planes, (byte)(data[25] & 15), (byte)(data[26] >> 4), (byte)(data[26] & 15),
        BinaryPrimitives.ReadUInt32BigEndian(data[28..]),
        _ReadActiveArea(active.Span, width, height, displayWidth, displayHeight));
    }

    return null;
  }

  private static CrmActiveArea? _ReadActiveArea(ReadOnlySpan<byte> data, uint codedWidth, uint codedHeight, int width, int height) {
    if (data.Length < 24)
      return null;

    var left = BinaryPrimitives.ReadUInt16BigEndian(data[16..]);
    var top = BinaryPrimitives.ReadUInt16BigEndian(data[18..]);
    var right = BinaryPrimitives.ReadUInt16BigEndian(data[20..]);
    var bottom = BinaryPrimitives.ReadUInt16BigEndian(data[22..]);
    if (right < left || bottom < top || right >= codedWidth || bottom >= codedHeight
        || right - left + 1 != width || bottom - top + 1 != height)
      return null;

    return new(left, top, width, height);
  }
}

/// <summary>A bounded, uninterpreted child of the Canon metadata UUID.</summary>
public readonly record struct CrmMetadataBlock(string Type, ReadOnlyMemory<byte> Data);
