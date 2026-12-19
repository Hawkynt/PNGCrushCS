using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegXt;

/// <summary>One reassembled JPEG XT box: its four-character type, its enumerator and its payload.</summary>
/// <param name="Type">The box type as a big-endian four-character code.</param>
/// <param name="Enumerator">The <c>En</c> field that tells boxes of one type apart.</param>
/// <param name="Payload">The box content without the length and type fields.</param>
internal sealed record JpegXtBox(uint Type, int Enumerator, byte[] Payload);

/// <summary>
/// Collects the APP11 segments of a JPEG XT codestream (ISO/IEC 18477-3 Annex A) and the legacy
/// JPEG-HDR APP11 segments (ISO/IEC 18477-2), and reassembles the boxes they carry.
/// </summary>
/// <remarks>
/// <para>
/// An XT segment is <c>FF EB Le 'JP' En(16) Z(32) LBox(32) TBox(32) [XLBox(64)] payload</c>. A box
/// too large for one marker is split over several, each repeating <c>En</c>, <c>LBox</c> and
/// <c>TBox</c> and counting <c>Z</c> up from one; the pieces are joined in <c>Z</c> order. Boxes are
/// told apart by type and enumerator together, which is how the refinement boxes of one layer can
/// all share a type.
/// </para>
/// <para>
/// Every length is checked against what the segments actually hold before anything is allocated,
/// so a corrupted length field fails here rather than as an oversized allocation further on.
/// </para>
/// </remarks>
internal static class JpegXtBoxes {

  /// <summary>The APP11 marker byte.</summary>
  public const byte App11 = 0xEB;

  /// <summary>Builds a four-character code.</summary>
  public static uint FourCc(ReadOnlySpan<byte> code) => BinaryPrimitives.ReadUInt32BigEndian(code);

  public static readonly uint FileType = FourCc("ftyp"u8);
  public static readonly uint Checksum = FourCc("LCHK"u8);
  public static readonly uint Spec = FourCc("SPEC"u8);
  public static readonly uint AlphaSpec = FourCc("ASPC"u8);
  public static readonly uint Tone = FourCc("TONE"u8);
  public static readonly uint Curve = FourCc("CURV"u8);
  public static readonly uint Residual = FourCc("RESI"u8);
  public static readonly uint Refinement = FourCc("FINE"u8);
  public static readonly uint ResidualRefinement = FourCc("RFIN"u8);
  public static readonly uint Alpha = FourCc("ALFA"u8);
  public static readonly uint AlphaRefinement = FourCc("AFIN"u8);
  public static readonly uint AlphaResidual = FourCc("ARES"u8);
  public static readonly uint AlphaResidualRefinement = FourCc("ARRF"u8);
  public static readonly uint FloatTone = FourCc("FTON"u8);
  public static readonly uint IntegerMatrix = FourCc("MTRX"u8);
  public static readonly uint FloatMatrix = FourCc("FTRX"u8);

  /// <summary>Renders a four-character code for messages.</summary>
  public static string Name(uint type) => new([(char)(type >> 24), (char)((type >> 16) & 0xFF), (char)((type >> 8) & 0xFF), (char)(type & 0xFF)]);

  /// <summary>Whether the marker segments before the first scan carry a JPEG XT box.</summary>
  /// <remarks>
  /// Walks only the segment headers, never reads entropy data, and stops at the first scan or at
  /// the end of what was handed over, so it serves signature detection on a short header as well as
  /// a whole file.
  /// </remarks>
  public static bool HasExtensionSegment(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      return false;

    var pos = 2;
    while (pos + 4 <= data.Length) {
      if (data[pos] != 0xFF)
        return false;

      var marker = data[pos + 1];
      if (marker == 0xFF) {
        ++pos;
        continue;
      }

      if (marker == 0xDA || marker == 0xD9)
        return false;

      var length = (data[pos + 2] << 8) | data[pos + 3];
      if (length < 2)
        return false;

      if (marker == App11) {
        var body = data[(pos + 4)..Math.Min(data.Length, pos + 2 + length)];
        if (_IsXtSegment(body, length - 2))
          return true;
      }

      pos += 2 + length;
    }

    return false;
  }

  private static bool _IsXtSegment(ReadOnlySpan<byte> body, int declared)
    => declared >= 2 + 2 + 4 + 4 + 4 && body.Length >= 2 && body[0] == (byte)'J' && body[1] == (byte)'P';

  /// <summary>Reassembles every XT box of a codestream, in the order their first piece appears.</summary>
  /// <param name="data">The whole codestream.</param>
  public static List<JpegXtBox> Collect(byte[] data) {
    var pieces = new Dictionary<(uint Type, int En), _Assembly>();
    var order = new List<(uint, int)>();

    foreach (var (offset, length) in EnumerateApp11(data)) {
      var body = data.AsSpan(offset, length);
      if (length < 2 || body[0] != (byte)'J' || body[1] != (byte)'P')
        continue;

      if (length < 16)
        throw new InvalidDataException("JPEG XT APP11 segment is too short for its box header.");

      var en = BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
      var z = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
      ulong lbox = BinaryPrimitives.ReadUInt32BigEndian(body[8..]);
      var type = BinaryPrimitives.ReadUInt32BigEndian(body[12..]);
      var header = 16;
      if (lbox == 1) {
        if (length < 24)
          throw new InvalidDataException("JPEG XT APP11 segment is too short for its extended box length.");

        lbox = BinaryPrimitives.ReadUInt64BigEndian(body[16..]);
        if (lbox < 16)
          throw new InvalidDataException("JPEG XT extended box length is invalid.");

        lbox -= 8;
        header = 24;
      } else if (lbox < 8)
        throw new InvalidDataException($"JPEG XT box length {lbox} is invalid.");

      var payloadSize = lbox - 8;
      // No box can hold more than the file it is spread over; refuse before allocating for it.
      if (payloadSize > (ulong)data.Length)
        throw new InvalidDataException($"JPEG XT box '{Name(type)}' declares {payloadSize} bytes, more than the file holds.");

      var key = (type, (int)en);
      if (!pieces.TryGetValue(key, out var assembly)) {
        assembly = new((int)payloadSize);
        pieces.Add(key, assembly);
        order.Add(key);
      } else if (assembly.Size != (int)payloadSize)
        throw new InvalidDataException($"JPEG XT box '{Name(type)}' changes its length between segments.");

      assembly.Add(z, offset + header, length - header);
    }

    var result = new List<JpegXtBox>(order.Count);
    foreach (var key in order) {
      var assembly = pieces[key];
      result.Add(new(key.Item1, key.Item2, assembly.Join(data, key.Item1)));
    }

    return result;
  }

  /// <summary>Yields the body (after the length field) of every APP11 segment before the end of the codestream.</summary>
  /// <remarks>APP11 segments may sit between scans as well as before the frame, so the walk steps over entropy data.</remarks>
  public static IEnumerable<(int Offset, int Length)> EnumerateApp11(byte[] data) {
    var pos = 2;
    while (pos + 4 <= data.Length) {
      if (data[pos] != 0xFF)
        throw new InvalidDataException($"JPEG marker expected at offset {pos}.");

      var marker = data[pos + 1];
      if (marker == 0xFF) {
        ++pos;
        continue;
      }

      if (marker == 0xD9)
        yield break;

      if (marker is >= 0xD0 and <= 0xD7 or 0x01) {
        pos += 2;
        continue;
      }

      var length = (data[pos + 2] << 8) | data[pos + 3];
      if (length < 2 || pos + 2 + length > data.Length)
        throw new InvalidDataException($"JPEG marker segment 0x{marker:X2} at offset {pos} runs past the end of the data.");

      if (marker == App11)
        yield return (pos + 4, length - 2);

      pos += 2 + length;
      if (marker == 0xDA)
        pos = SkipEntropyData(data, pos);
    }
  }

  /// <summary>Returns the offset of the first marker after the entropy-coded data starting at <paramref name="pos"/>.</summary>
  public static int SkipEntropyData(byte[] data, int pos) {
    while (pos + 1 < data.Length) {
      if (data[pos] == 0xFF) {
        var next = data[pos + 1];
        if (next != 0x00 && next != 0xFF && next is not (>= 0xD0 and <= 0xD7))
          return pos;

        pos += next == 0xFF ? 1 : 2;
        continue;
      }

      ++pos;
    }

    return data.Length;
  }

  /// <summary>Gathers the pieces of one box until all have arrived.</summary>
  private sealed class _Assembly(int size) {
    private readonly List<(uint Z, int Offset, int Length)> _parts = [];
    private long _total;

    public int Size { get; } = size;

    public void Add(uint z, int offset, int length) {
      this._total += length;
      if (this._total > this.Size)
        throw new InvalidDataException("JPEG XT box carries more data in its segments than its length states.");

      this._parts.Add((z, offset, length));
    }

    public byte[] Join(byte[] data, uint type) {
      if (this._total != this.Size)
        throw new InvalidDataException($"JPEG XT box '{Name(type)}' is incomplete: {this._total} of {this.Size} bytes present.");

      this._parts.Sort(static (a, b) => a.Z.CompareTo(b.Z));
      var result = new byte[this.Size];
      var at = 0;
      foreach (var (_, offset, length) in this._parts) {
        data.AsSpan(offset, length).CopyTo(result.AsSpan(at));
        at += length;
      }

      return result;
    }
  }
}
