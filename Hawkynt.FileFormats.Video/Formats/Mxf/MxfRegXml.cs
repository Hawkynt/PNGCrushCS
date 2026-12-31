using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;

namespace FileFormat.Mxf;

/// <summary>States the essence descriptor of a written track file as XML (SMPTE ST 2001-1), which a composition playlist repeats.</summary>
/// <remarks>
/// The descriptor is read back from the header metadata of the file, so the playlist cannot say anything the file does
/// not. The names are the symbols of the SMPTE Metadata Registers; every item <see cref="MxfWriter"/> and
/// <see cref="MxfTrackFile"/> put into a descriptor is known here.
/// </remarks>
internal static class MxfRegXml {

  private static readonly XNamespace _Groups = "http://www.smpte-ra.org/reg/395/2014/13/1/aaf";
  private static readonly XNamespace _Elements = "http://www.smpte-ra.org/reg/335/2012";
  private static readonly XNamespace _Types = "http://www.smpte-ra.org/reg/2003/2012";

  private enum Kind { Integer, Rational, Label, Uuid, Text, Iso7, Boolean, FrameLayout, ScanningDirection, Lines, Layout, Bytes, ComponentSizing, Sets }

  private static readonly Dictionary<ushort, string> _GroupNames = new() {
    [MxfLabels.SetCdciDescriptor] = "CDCIDescriptor",
    [MxfLabels.SetRgbaDescriptor] = "RGBADescriptor",
    [MxfLabels.SetMpeg2VideoDescriptor] = "MPEGVideoDescriptor",
    [MxfLabels.SetWaveDescriptor] = "WAVEPCMDescriptor",
    [MxfLabels.SetJpeg2000SubDescriptor] = "JPEG2000SubDescriptor",
    [MxfLabels.SetAudioChannelLabelSubDescriptor] = "AudioChannelLabelSubDescriptor",
    [MxfLabels.SetSoundfieldGroupLabelSubDescriptor] = "SoundfieldGroupLabelSubDescriptor",
  };

  private static readonly Dictionary<int, (string Name, Kind Kind)> _Items = new() {
    [0x3C0A] = ("InstanceID", Kind.Uuid),
    [MxfWriter.SUB_DESCRIPTORS] = ("SubDescriptors", Kind.Sets),
    [0x3006] = ("LinkedTrackID", Kind.Integer),
    [0x3001] = ("SampleRate", Kind.Rational),
    [0x3002] = ("EssenceLength", Kind.Integer),
    [0x3004] = ("ContainerFormat", Kind.Label),
    [0x320C] = ("FrameLayout", Kind.FrameLayout),
    [0x3203] = ("StoredWidth", Kind.Integer),
    [0x3202] = ("StoredHeight", Kind.Integer),
    [0x3209] = ("DisplayWidth", Kind.Integer),
    [0x3208] = ("DisplayHeight", Kind.Integer),
    [0x320E] = ("ImageAspectRatio", Kind.Rational),
    [0x3210] = ("TransferCharacteristic", Kind.Label),
    [0x321A] = ("CodingEquations", Kind.Label),
    [0x3219] = ("ColorPrimaries", Kind.Label),
    [0x3201] = ("PictureCompression", Kind.Label),
    [0x320D] = ("VideoLineMap", Kind.Lines),
    [0x3301] = ("ComponentDepth", Kind.Integer),
    [0x3302] = ("HorizontalSubsampling", Kind.Integer),
    [0x3308] = ("VerticalSubsampling", Kind.Integer),
    [0x3303] = ("ColorSiting", Kind.Integer),
    [0x3304] = ("BlackRefLevel", Kind.Integer),
    [0x3305] = ("WhiteRefLevel", Kind.Integer),
    [0x3306] = ("ColorRange", Kind.Integer),
    [0x3406] = ("ComponentMaxRef", Kind.Integer),
    [0x3407] = ("ComponentMinRef", Kind.Integer),
    [0x3405] = ("ScanningDirection", Kind.ScanningDirection),
    [0x3401] = ("PixelLayout", Kind.Layout),
    [0x3D03] = ("AudioSampleRate", Kind.Rational),
    [0x3D02] = ("Locked", Kind.Boolean),
    [0x3D07] = ("ChannelCount", Kind.Integer),
    [0x3D01] = ("QuantizationBits", Kind.Integer),
    [0x3D0A] = ("BlockAlign", Kind.Integer),
    [0x3D09] = ("AverageBytesPerSecond", Kind.Integer),
    [0x3D32] = ("ChannelAssignment", Kind.Label),
    [MxfWriter.REFERENCE_IMAGE_EDIT_RATE] = ("ReferenceImageEditRate", Kind.Rational),
    [MxfWriter.J2K_RSIZ] = ("Rsiz", Kind.Integer),
    [MxfWriter.J2K_XSIZ] = ("Xsiz", Kind.Integer),
    [MxfWriter.J2K_YSIZ] = ("Ysiz", Kind.Integer),
    [MxfWriter.J2K_XOSIZ] = ("XOsiz", Kind.Integer),
    [MxfWriter.J2K_YOSIZ] = ("YOsiz", Kind.Integer),
    [MxfWriter.J2K_XTSIZ] = ("XTsiz", Kind.Integer),
    [MxfWriter.J2K_YTSIZ] = ("YTsiz", Kind.Integer),
    [MxfWriter.J2K_XTOSIZ] = ("XTOsiz", Kind.Integer),
    [MxfWriter.J2K_YTOSIZ] = ("YTOsiz", Kind.Integer),
    [MxfWriter.J2K_CSIZ] = ("Csiz", Kind.Integer),
    [MxfWriter.J2K_COMPONENT_SIZING] = ("PictureComponentSizing", Kind.ComponentSizing),
    [MxfWriter.J2K_CODING_STYLE] = ("CodingStyleDefault", Kind.Bytes),
    [MxfWriter.J2K_QUANTIZATION] = ("QuantizationDefault", Kind.Bytes),
    [MxfWriter.J2K_LAYOUT] = ("J2CLayout", Kind.Layout),
    [MxfWriter.MCA_LABEL_DICTIONARY_ID] = ("MCALabelDictionaryID", Kind.Label),
    [MxfWriter.MCA_TAG_SYMBOL] = ("MCATagSymbol", Kind.Text),
    [MxfWriter.MCA_TAG_NAME] = ("MCATagName", Kind.Text),
    [MxfWriter.MCA_LINK_ID] = ("MCALinkID", Kind.Uuid),
    [MxfWriter.MCA_SOUNDFIELD_GROUP_LINK_ID] = ("SoundfieldGroupLinkID", Kind.Uuid),
    [MxfWriter.MCA_CHANNEL_ID] = ("MCAChannelID", Kind.Integer),
    [MxfWriter.MCA_SPOKEN_LANGUAGE] = ("RFC5646SpokenLanguage", Kind.Iso7),
    [MxfWriter.MCA_TITLE] = ("MCATitle", Kind.Text),
    [MxfWriter.MCA_TITLE_VERSION] = ("MCATitleVersion", Kind.Text),
    [MxfWriter.MCA_CONTENT_KIND] = ("MCAAudioContentKind", Kind.Text),
    [MxfWriter.MCA_ELEMENT_KIND] = ("MCAAudioElementKind", Kind.Text),
  };

  /// <summary>
  /// The descriptor of the one track of a file written by this package, and the UUID a composition names the file by:
  /// the last sixteen bytes of its file package's UMID (ST 2067-2).
  /// </summary>
  internal static (XElement Descriptor, byte[] TrackFileId) Describe(ReadOnlyMemory<byte> file) {
    var sets = _ReadSets(file);
    var package = sets.Values.First(static s => s.Type == MxfLabels.SetSourcePackage);
    var descriptor = sets[package.Reference(0x4701)!.Value];
    return (_Set(descriptor, sets), package.Raw(0x4401)[16..].ToArray());
  }

  private static Dictionary<UInt128, MxfSet> _ReadSets(ReadOnlyMemory<byte> file) {
    var data = file.Span;
    var sets = new Dictionary<UInt128, MxfSet>();
    var (packLength, packSize) = MxfLabels.ReadBerLength(data, 16);
    var at = 16 + packSize + (int)packLength;
    var end = at + (int)BinaryPrimitives.ReadInt64BigEndian(data[(16 + packSize + 32)..]);
    while (at < end) {
      var key = data.Slice(at, 16);
      var (length, size) = MxfLabels.ReadBerLength(data, at + 16);
      var start = at + 16 + size;
      at = start + (int)length;
      if (!key.StartsWith(MxfLabels.MetadataSetPrefix))
        continue;

      var items = new Dictionary<int, ReadOnlyMemory<byte>>();
      for (var i = start; i < at;) {
        var count = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
        items[BinaryPrimitives.ReadUInt16BigEndian(data[i..])] = file.Slice(i + 4, count);
        i += 4 + count;
      }

      var uid = BinaryPrimitives.ReadUInt128BigEndian(items[0x3C0A].Span);
      sets[uid] = new(BinaryPrimitives.ReadUInt16BigEndian(key[13..]), uid, items, 0);
    }

    return sets;
  }

  private static XElement _Set(MxfSet set, Dictionary<UInt128, MxfSet> sets)
    => new(_Groups + _GroupNames[set.Type], set.Tags.Where(static t => _Items.ContainsKey(t)).Select(tag => {
      var (name, kind) = _Items[tag];
      return new XElement(_Elements + name, _Value(set, tag, kind, sets));
    }));

  private static object _Value(MxfSet set, int tag, Kind kind, Dictionary<UInt128, MxfSet> sets) {
    var raw = set.Raw(tag).ToArray();
    switch (kind) {
      case Kind.Integer: return set.Int(tag)!.Value.ToString(CultureInfo.InvariantCulture);
      case Kind.Rational: return $"{BinaryPrimitives.ReadInt32BigEndian(raw)}/{BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(4))}";
      case Kind.Label: return MxfLabels.ToUrn(raw);
      case Kind.Uuid: return UuidUrn(raw);
      case Kind.Text: return set.Text(tag) ?? string.Empty;
      case Kind.Iso7: return Encoding.ASCII.GetString(raw);
      case Kind.Boolean: return raw[0] != 0 ? "True" : "False";
      case Kind.FrameLayout: return raw[0] == 0 ? "FullFrame" : throw new InvalidDataException($"Frame layout {raw[0]} has no name here.");
      case Kind.ScanningDirection: return raw[0] == 0 ? "ScanningDirection_LeftToRightTopToBottom" : throw new InvalidDataException($"Scanning direction {raw[0]} has no name here.");
      case Kind.Bytes: return Convert.ToHexStringLower(raw);
      case Kind.Sets: return set.References(tag).Select(id => _Set(sets[id], sets)).ToArray();
      case Kind.Lines:
        return Enumerable.Range(0, (raw.Length - 8) / 4)
          .Select(i => new XElement(_Types + "Int32", BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(8 + 4 * i)))).ToArray();
      case Kind.ComponentSizing:
        return Enumerable.Range(0, (raw.Length - 8) / 3).Select(i => new XElement(_Types + "J2KComponentSizing",
          new XElement(_Types + "Ssiz", raw[8 + 3 * i]),
          new XElement(_Types + "XRSiz", raw[9 + 3 * i]),
          new XElement(_Types + "YRSiz", raw[10 + 3 * i]))).ToArray();
      case Kind.Layout:
        return Enumerable.Range(0, raw.Length / 2).Select(i => new XElement(_Types + "RGBAComponent",
          new XElement(_Types + "Code", (char)raw[2 * i] switch {
            'R' => "CompRed",
            'G' => "CompGreen",
            'B' => "CompBlue",
            'Y' => "CompLuma",
            'U' => "CompColorDifferenceU",
            'V' => "CompColorDifferenceV",
            _ => "CompNull",
          }),
          new XElement(_Types + "ComponentSize", raw[2 * i + 1]))).ToArray();
      default: throw new ArgumentOutOfRangeException(nameof(kind));
    }
  }

  internal static string UuidUrn(ReadOnlySpan<byte> uuid) => "urn:uuid:" + new Guid(uuid, bigEndian: true).ToString("D");
}
