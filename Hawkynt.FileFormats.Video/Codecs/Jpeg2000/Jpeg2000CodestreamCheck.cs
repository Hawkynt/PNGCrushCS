using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Jpeg2000;

/// <summary>Refuses a codestream that is cut off, has lost a tile or states an absurd size, before anything is allocated for it.</summary>
/// <remarks>
/// The still-image reader tolerates missing tiles and a cut-off last tile-part. A film's packet that claims a
/// whole picture must not silently put neutral samples in their place.
/// </remarks>
internal static class Jpeg2000CodestreamCheck {

  /// <summary>
  /// Checks the tile-parts from <paramref name="position"/>, the first marker behind SIZ, to the EOC marker, and
  /// returns the offset behind that. A tile-part of unstated length ends at the first EOC, which no packet can contain.
  /// </summary>
  internal static int TileParts(ReadOnlySpan<byte> data, int position, int tileCount) {
    var nextPart = new int[tileCount];
    var declaredParts = new int[tileCount];
    var hasCodingStyle = false;
    var hasQuantization = false;
    var hasTile = false;
    var end = data.Length;
    var closed = false;

    while (!closed) {
      if (end - position >= 2 && BinaryPrimitives.ReadUInt16BigEndian(data[position..]) == 0xffd9) {
        position += 2;
        closed = true;
        continue;
      }

      if (end - position < 4)
        throw new InvalidDataException("Truncated JPEG 2000 marker.");
      var marker = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
      if (marker == 0xff90) {
        if (!hasCodingStyle || !hasQuantization || end - position < 12
            || BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]) != 10)
          throw new InvalidDataException("JPEG 2000 tile-part header is incomplete.");
        var tile = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 4)..]);
        var partLength = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 6)..]);
        var part = data[position + 10];
        var total = data[position + 11];
        if (tile >= tileCount || part != nextPart[tile]
            || (total != 0 && (part >= total || declaredParts[tile] != 0 && declaredParts[tile] != total)))
          throw new InvalidDataException("Invalid JPEG 2000 tile-part numbering.");
        ++nextPart[tile];
        if (total != 0)
          declaredParts[tile] = total;

        if (partLength != 0 && (partLength < 14 || partLength > (uint)(end - position)))
          throw new InvalidDataException("JPEG 2000 tile-part length extends outside the packet.");
        var tileEnd = partLength == 0 ? end : position + (int)partLength;
        position += 12;
        while (tileEnd - position >= 2 && BinaryPrimitives.ReadUInt16BigEndian(data[position..]) != 0xff93)
          position = _SkipMarker(data, position, tileEnd);
        if (tileEnd - position < 2)
          throw new InvalidDataException("JPEG 2000 tile-part has no SOD marker.");
        position += 2;
        var eoc = data[position..tileEnd].IndexOf((ReadOnlySpan<byte>)[0xff, 0xd9]);
        if (partLength == 0 && eoc >= 0)
          tileEnd = position + eoc;
        else if (partLength == 0 || eoc >= 0)
          throw new InvalidDataException("JPEG 2000 codestream is cut off or ends inside a tile-part.");
        if (position == tileEnd)
          throw new InvalidDataException("Empty JPEG 2000 tile-part.");
        position = tileEnd;
        hasTile = true;
        continue;
      }

      if (hasTile)
        throw new InvalidDataException("Unexpected JPEG 2000 marker between tile-parts.");
      hasCodingStyle |= marker == 0xff52;
      hasQuantization |= marker == 0xff5c;
      position = _SkipMarker(data, position, end);
    }

    for (var tile = 0; tile < tileCount; ++tile)
      if (nextPart[tile] == 0 || declaredParts[tile] != 0 && nextPart[tile] != declaredParts[tile])
        throw new InvalidDataException("JPEG 2000 packet has missing tile-parts.");

    return position;
  }

  private static int _SkipMarker(ReadOnlySpan<byte> data, int position, int end) {
    if (end - position < 4)
      throw new InvalidDataException("Truncated JPEG 2000 marker segment.");
    var marker = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
    if ((marker & 0xff00) != 0xff00 || marker is 0xff4f or 0xff51 or 0xff90 or 0xff93 or 0xffd9)
      throw new InvalidDataException("Unexpected JPEG 2000 marker in a header.");
    var length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
    if (length < 2 || length > end - position - 2)
      throw new InvalidDataException("Invalid JPEG 2000 marker segment length.");
    return position + 2 + length;
  }
}
