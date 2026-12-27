using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Tiff;

namespace FileFormat.MetaMorphStk;

/// <summary>Writes MetaMorph stacks: one little-endian TIFF directory with the UIC tags, then every plane in turn.</summary>
/// <remarks>
/// The UIC lists are laid out as tifffile's <c>read_uic1tag</c> … <c>read_uic4tag</c> read them (BSD-3-Clause, see
/// THIRD-PARTY-NOTICE.tifffile.txt). One strip covers the first plane; the others follow it, as MetaMorph writes them.
/// </remarks>
public static class MetaMorphStkWriter {

  /// <summary>The Julian day MetaMorph counts as 1 January 1970, written where a picture has no date.</summary>
  public const uint Epoch = 2440587;

  private const ushort _SHORT = 3, _LONG = 4, _RATIONAL = 5, _ASCII = 2;

  private sealed record _Field(ushort Tag, ushort Type, uint Count, byte[] Value, bool IsOffset = false);

  public static byte[] ToBytes(MetaMorphStkFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var planeCount = file.Planes.Count;
    if (planeCount < 1)
      throw new ArgumentException("A stack has at least one plane.", nameof(file));
    if (file.Width < 1 || file.Height < 1 || file.SamplesPerPixel is not (1 or 3) || file.BitsPerSample is not (8 or 16 or 32))
      throw new ArgumentException("A stack is 1 or 3 samples of 8, 16 or 32 bits, at least one pixel large.", nameof(file));

    var planeBytes = checked(file.Width * file.Height * file.SamplesPerPixel * file.BitsPerSample / 8);
    if (file.Planes.Any(p => p.Length < planeBytes))
      throw new ArgumentException($"A plane holds fewer than the {planeBytes} bytes it needs.", nameof(file));

    var bits = new byte[2 * file.SamplesPerPixel];
    for (var i = 0; i < file.SamplesPerPixel; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(bits.AsSpan(2 * i), (ushort)file.BitsPerSample);

    var infos = Enumerable.Range(0, planeCount).Select(p => p < file.PlaneInfos.Count ? file.PlaneInfos[p] : new(0, 1, Epoch, 0, Epoch, 0)).ToArray();
    var tags = file.Tags.Where(static t => t.Id != MetaMorphStkTag.PlaneProperty).ToArray();

    var fields = new List<_Field> {
      new(TiffConstants.TagImageWidth, _LONG, 1, _U32((uint)file.Width)),
      new(TiffConstants.TagImageLength, _LONG, 1, _U32((uint)file.Height)),
      new(TiffConstants.TagBitsPerSample, _SHORT, (uint)file.SamplesPerPixel, bits),
      new(TiffConstants.TagCompression, _SHORT, 1, _U16(1)),
      new(TiffConstants.TagPhotometric, _SHORT, 1, _U16((ushort)(file.SamplesPerPixel == 3 ? 2 : file.IsWhiteZero ? 0 : 1))),
    };

    if (file.Descriptions.Count > 0) {
      var text = Encoding.Latin1.GetBytes(string.Join('\0', file.Descriptions) + "\0");
      fields.Add(new(270, _ASCII, (uint)text.Length, text));
    }

    fields.Add(new(TiffConstants.TagStripOffsets, _LONG, 1, new byte[4]));
    fields.Add(new(TiffConstants.TagSamplesPerPixel, _SHORT, 1, _U16((ushort)file.SamplesPerPixel)));
    fields.Add(new(TiffConstants.TagRowsPerStrip, _LONG, 1, _U32((uint)file.Height)));
    fields.Add(new(TiffConstants.TagStripByteCounts, _LONG, 1, _U32((uint)planeBytes)));
    fields.Add(new(TiffConstants.TagPlanarConfig, _SHORT, 1, _U16(1)));
    if (file.SampleFormat != 1)
      fields.Add(new(339, _SHORT, 1, _U16((ushort)file.SampleFormat)));

    // The UIC entries' fields are offsets whatever their count, so their blocks are filled in once the layout is known.
    fields.Add(new(MetaMorphStkReader.Uic1, _LONG, (uint)tags.Length, [], true));
    fields.Add(new(MetaMorphStkReader.Uic2, _RATIONAL, (uint)planeCount, _Uic2(infos), true));
    // Bio-Formats takes a TIFF for a stack only with UIC1, UIC3 and UIC4, so the last two are always written.
    fields.Add(new(MetaMorphStkReader.Uic3, _RATIONAL, (uint)planeCount, _Uic3(infos), true));
    fields.Add(new(MetaMorphStkReader.Uic4, _LONG, (uint)planeCount, _Uic4(file.PlaneTags), true));

    var ifdSize = 2 + fields.Count * 12 + 4;
    using var body = new MemoryStream();
    var bodyStart = 8 + ifdSize;
    var offsets = new long[fields.Count];

    long Place(byte[] block) {
      if (body.Length % 2 == 1)
        body.WriteByte(0);

      var at = bodyStart + body.Length;
      body.Write(block);
      return at;
    }

    for (var i = 0; i < fields.Count; ++i) {
      var field = fields[i];
      if (field.Tag == MetaMorphStkReader.Uic1)
        offsets[i] = _PlaceUic1(tags, body, bodyStart);
      else if (field.IsOffset || field.Value.Length > 4)
        offsets[i] = Place(field.Value);
    }

    if (body.Length % 2 == 1)
      body.WriteByte(0);

    var pixelStart = bodyStart + body.Length;
    var total = checked(pixelStart + (long)planeBytes * planeCount);
    if (total > uint.MaxValue)
      throw new ArgumentException("The stack is larger than a TIFF can hold.", nameof(file));

    var result = new byte[total];
    "II"u8.CopyTo(result);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), TiffConstants.MagicNumber);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8), (ushort)fields.Count);
    for (var i = 0; i < fields.Count; ++i) {
      var field = fields[i];
      var at = result.AsSpan(10 + i * 12);
      BinaryPrimitives.WriteUInt16LittleEndian(at, field.Tag);
      BinaryPrimitives.WriteUInt16LittleEndian(at[2..], field.Type);
      BinaryPrimitives.WriteUInt32LittleEndian(at[4..], field.Count);
      if (field.Tag == TiffConstants.TagStripOffsets)
        BinaryPrimitives.WriteUInt32LittleEndian(at[8..], (uint)pixelStart);
      else if (field.IsOffset || field.Value.Length > 4)
        BinaryPrimitives.WriteUInt32LittleEndian(at[8..], (uint)offsets[i]);
      else
        field.Value.CopyTo(at[8..]);
    }

    body.ToArray().CopyTo(result, bodyStart);
    for (var p = 0; p < planeCount; ++p)
      file.Planes[p].AsSpan(0, planeBytes).CopyTo(result.AsSpan((int)(pixelStart + (long)p * planeBytes)));

    return result;
  }

  /// <summary>The UIC1 list: a pair of tag number and value per tag, then the values kept elsewhere, each pair pointing at its own.</summary>
  private static long _PlaceUic1(MetaMorphStkTag[] tags, MemoryStream body, int bodyStart) {
    if (body.Length % 4 != 0)
      body.Write(new byte[4 - body.Length % 4]);

    var listStart = bodyStart + body.Length;
    var pairs = new byte[Math.Max(8, tags.Length * 8)];
    var payloads = new MemoryStream();
    var payloadStart = listStart + pairs.Length;
    for (var i = 0; i < tags.Length; ++i) {
      var tag = tags[i];
      BinaryPrimitives.WriteUInt32LittleEndian(pairs.AsSpan(i * 8), (uint)tag.Id);
      if (tag.Kind == MetaMorphStkTagKind.Integer) {
        BinaryPrimitives.WriteUInt32LittleEndian(pairs.AsSpan(i * 8 + 4), tag.Integer);
        continue;
      }

      if (payloads.Length % 2 == 1)
        payloads.WriteByte(0);

      BinaryPrimitives.WriteUInt32LittleEndian(pairs.AsSpan(i * 8 + 4), (uint)(payloadStart + payloads.Length));
      payloads.Write(tag.Data);
    }

    body.Write(pairs);
    payloads.WriteTo(body);
    return listStart;
  }

  private static byte[] _Uic2(MetaMorphStkPlane[] planes) {
    var result = new byte[planes.Length * 24];
    for (var p = 0; p < planes.Length; ++p) {
      var (zn, zd, dc, tc, dm, tm, _, _) = planes[p];
      uint[] values = [zn, zd, dc, tc, dm, tm];
      for (var i = 0; i < values.Length; ++i)
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(p * 24 + i * 4), values[i]);
    }

    return result;
  }

  private static byte[] _Uic3(MetaMorphStkPlane[] planes) {
    var result = new byte[planes.Length * 8];
    for (var p = 0; p < planes.Length; ++p) {
      // No wavelength is written as 0/1, which tifffile reads as none rather than as a division by zero.
      var (numerator, denominator) = (planes[p].WavelengthNumerator, planes[p].WavelengthDenominator);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(p * 8), numerator);
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(p * 8 + 4), numerator == 0 && denominator == 0 ? 1 : denominator);
    }

    return result;
  }

  /// <summary>The UIC4 list: each tag's 16-bit number and its value in place, ended by the number 0.</summary>
  private static byte[] _Uic4(IReadOnlyList<MetaMorphStkTag> tags) {
    using var result = new MemoryStream();
    foreach (var tag in tags) {
      if (tag.Id is <= 0 or > ushort.MaxValue)
        continue;

      result.Write(_U16((ushort)tag.Id));
      result.Write(tag.Data);
    }

    result.Write(_U16(0));
    return result.ToArray();
  }

  private static byte[] _U16(ushort value) {
    var result = new byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(result, value);
    return result;
  }

  private static byte[] _U32(uint value) {
    var result = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(result, value);
    return result;
  }
}
