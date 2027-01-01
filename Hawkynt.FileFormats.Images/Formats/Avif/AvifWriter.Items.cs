using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FileFormat.Avif.Codec;

namespace FileFormat.Avif;

public static partial class AvifWriter {

  private const ushort _PRIMARY_ITEM_ID = 1;
  private const ushort _ALPHA_ITEM_ID = 2;
  private const ushort _EXIF_ITEM_ID = 3;
  private const ushort _XMP_ITEM_ID = 4;
  private const string _ALPHA_URN = "urn:mpeg:mpegB:cicp:systems:auxiliary:alpha\0";

  /// <summary>An item of a <c>meta</c> box.</summary>
  /// <param name="Reference">The type of its reference to the primary item, <c>null</c> for the primary item itself.</param>
  /// <param name="ContentType">The content type of a <c>mime</c> item.</param>
  private sealed record _Item(ushort Id, string Type, _Extent Extent, string? Reference = null, string? ContentType = null);

  /// <summary>The file's <c>meta</c> box: the primary picture, its alpha and its metadata.</summary>
  private static byte[] _BuildMetaBox(_Content content, uint mediaOffset) {
    List<_Item> items = [new(_PRIMARY_ITEM_ID, "av01", content.Colour[0])];
    if (content.Alpha.Count > 0)
      items.Add(new(_ALPHA_ITEM_ID, "av01", content.Alpha[0], "auxl"));
    items.AddRange(_MetadataItems(content));

    return _FullBox(IsoBmffBox.Meta, [
      .. _BuildHdlrBox(),
      .. _FullBox(IsoBmffBox.Pitm, _U16(_PRIMARY_ITEM_ID)),
      .. _BuildIlocBox(items, mediaOffset),
      .. _BuildIinfBox(items),
      .. _BuildIrefBox(items),
      .. _BuildIprpBox(content),
    ]);
  }

  /// <summary>A track's <c>meta</c> box, which holds its Exif and XMP; <c>null</c> when there is neither.</summary>
  private static byte[]? _BuildTrackMetaBox(_Content content, uint mediaOffset) {
    var items = _MetadataItems(content).ToList();
    return items.Count == 0
      ? null
      : _FullBox(IsoBmffBox.Meta, [.. _BuildHdlrBox(), .. _BuildIlocBox(items, mediaOffset), .. _BuildIinfBox(items)]);
  }

  private static IEnumerable<_Item> _MetadataItems(_Content content) {
    if (content.Exif is { } exif)
      yield return new(_EXIF_ITEM_ID, "Exif", exif, "cdsc");
    if (content.Xmp is { } xmp)
      yield return new(_XMP_ITEM_ID, "mime", xmp, "cdsc", AvifReader.XmpContentType);
  }

  private static byte[] _BuildHdlrBox() =>
    _FullBox(IsoBmffBox.Hdlr, [0, 0, 0, 0, .. _FourCc("pict"), .. new byte[12], 0]);

  private static byte[] _BuildIinfBox(IReadOnlyList<_Item> items) {
    // infe version 2: item_ID(2), item_protection_index(2), item_type(4), item_name (empty string),
    // and the content type of a mime item.
    var entries = items.SelectMany(item => IsoBmffBox.BuildBox(IsoBmffBox.Infe, [
      2, 0, 0, 0,
      .. _U16(item.Id), 0, 0, .. _FourCc(item.Type), 0,
      .. item.ContentType == null ? [] : Encoding.ASCII.GetBytes(item.ContentType + '\0'),
    ]));
    return _FullBox(IsoBmffBox.Iinf, [.. _U16((ushort)items.Count), .. entries]);
  }

  private static byte[] _BuildIlocBox(IReadOnlyList<_Item> items, uint mediaOffset) {
    // Version 0: offset_size 4, length_size 4, base_offset_size 0; then per item its ID,
    // data_reference_index 0 and one extent.
    var entries = items.SelectMany(item => (byte[])[
      .. _U16(item.Id), 0, 0, 0, 1,
      .. _U32(checked(mediaOffset + (uint)item.Extent.Offset)), .. _U32((uint)item.Extent.Length),
    ]);
    return _FullBox(IsoBmffBox.Iloc, [0x44, 0x00, .. _U16((ushort)items.Count), .. entries]);
  }

  private static byte[] _BuildIrefBox(IReadOnlyList<_Item> items) {
    var references = items.Where(item => item.Reference != null)
      .SelectMany(item => IsoBmffBox.BuildBox(
        IsoBmffBox.FourCC(item.Reference!), [.. _U16(item.Id), 0, 1, .. _U16(_PRIMARY_ITEM_ID)]))
      .ToArray();
    return references.Length == 0 ? [] : _FullBox(IsoBmffBox.Iref, references);
  }

  private static byte[] _BuildIprpBox(_Content content) {
    // Every property once, and for each item the one-based numbers of its own; the high bit marks the
    // ones a reader must understand.
    var properties = new List<byte[]>();
    byte Add(byte[] property, bool essential = false) {
      properties.Add(property);
      return (byte)(properties.Count | (essential ? 0x80 : 0));
    }

    var size = Add(_FullBox(IsoBmffBox.Ispe, [.. _U32((uint)content.Width), .. _U32((uint)content.Height)]), true);
    List<byte> colour = [size, Add(_BuildPixiBox(3)), Add(_BuildAv1CBox(false), true), Add(_BuildColrBox())];
    if (content.IccProfile != null)
      colour.Add(Add(_BuildIccBox(content.IccProfile)));
    List<(ushort Id, List<byte> Numbers)> associations = [(_PRIMARY_ITEM_ID, colour)];
    if (content.Alpha.Count > 0)
      associations.Add((_ALPHA_ITEM_ID, [
        size, Add(_BuildPixiBox(1)), Add(_BuildAv1CBox(true), true),
        Add(_FullBox(IsoBmffBox.AuxC, Encoding.ASCII.GetBytes(_ALPHA_URN)), true),
      ]));

    var entries = associations.SelectMany(a => (byte[])[.. _U16(a.Id), (byte)a.Numbers.Count, .. a.Numbers]);
    return IsoBmffBox.BuildBox(IsoBmffBox.Iprp, [
      .. IsoBmffBox.BuildBox(IsoBmffBox.Ipco, [.. properties.SelectMany(p => p)]),
      .. _FullBox(IsoBmffBox.Ipma, [.. _U32((uint)associations.Count), .. entries]),
    ]);
  }

  private static byte[] _BuildPixiBox(int channels) =>
    _FullBox(IsoBmffBox.Pixi, [(byte)channels, .. Enumerable.Repeat((byte)8, channels)]);

  private static byte[] _BuildAv1CBox(bool monochrome) =>
    // AV1CodecConfigurationRecord: it repeats the sequence header's profile and colour layout so a
    // reader can size buffers without decoding, and must agree with the bitstream exactly.
    IsoBmffBox.BuildBox(IsoBmffBox.Av1C, [
      0x81, // marker = 1, version = 1
      (byte)((monochrome ? 0 : 1) << 5 | 31), // seq_profile, seq_level_idx_0 = 31
      (byte)(monochrome ? 0x1C : 0x00), // tier 0, 8-bit; monochrome counts as 4:2:0, colour is 4:4:4
      0x00, // no initial presentation delay
    ]);

  private static byte[] _BuildColrBox() => IsoBmffBox.BuildBox(IsoBmffBox.Colr, [
    .. _FourCc("nclx"),
    .. _U16((ushort)Av1ColorPrimaries.Bt709),
    .. _U16((ushort)Av1TransferCharacteristics.Srgb),
    .. _U16((ushort)Av1MatrixCoefficients.Identity),
    0x80, // full_range_flag
  ]);

  private static byte[] _BuildIccBox(byte[] profile) => IsoBmffBox.BuildBox(IsoBmffBox.Colr, [.. _FourCc("prof"), .. profile]);

  /// <summary>A box of version 0 without flags.</summary>
  private static byte[] _FullBox(uint type, byte[] payload) => IsoBmffBox.BuildBox(type, [0, 0, 0, 0, .. payload]);

  private static byte[] _FourCc(string fourCc) => Encoding.ASCII.GetBytes(fourCc);

  private static byte[] _U16(ushort value) {
    var result = new byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(result, value);
    return result;
  }

  private static byte[] _U32(uint value) {
    var result = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(result, value);
    return result;
  }
}
