using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Tiff;

namespace FileFormat.MetaMorphStk;

/// <summary>Reads MetaMorph stacks: a TIFF whose one directory carries the UIC tags and whose planes follow each other.</summary>
/// <remarks>
/// The UIC tags are read as tifffile's <c>read_uic1tag</c> … <c>read_uic4tag</c> read them (BSD-3-Clause, see
/// THIRD-PARTY-NOTICE.tifffile.txt); where the planes lie follows Bio-Formats' MetamorphReader, used as a description
/// only. See SPEC.md.
/// </remarks>
public static class MetaMorphStkReader {

  internal const ushort Uic1 = 33628, Uic2 = 33629, Uic3 = 33630, Uic4 = 33631;

  private const ushort _TYPE_LONG = 4, _TYPE_RATIONAL = 5;

  /// <summary>UIC1 tags tifffile passes over in a stack of more than one plane; their values come with UIC4.</summary>
  private static readonly int[] _skippedInStacks = [MetaMorphStkTag.StagePosition, MetaMorphStkTag.CameraChipOffset, MetaMorphStkTag.StageLabel, MetaMorphStkTag.AbsoluteZ, MetaMorphStkTag.AbsoluteZValid];

  public static MetaMorphStkFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MetaMorph stack not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static MetaMorphStkFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static MetaMorphStkFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static MetaMorphStkFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var (bigEndian, bigTiff, first) = TiffDirectory.ReadHeader(data);
    if (bigEndian || bigTiff)
      throw new InvalidDataException("A MetaMorph stack is a little-endian classic TIFF.");

    var directory = TiffDirectory.Read(data, first, false, false);
    var uic = _UicEntries(data, (int)first);
    if (!uic.TryGetValue(Uic1, out var uic1))
      throw new InvalidDataException("This TIFF has no UIC1 tag, so it is no MetaMorph stack.");

    var planeCount = uic.TryGetValue(Uic2, out var uic2) ? checked((int)uic2.Count) : 1;
    if (planeCount < 1)
      throw new InvalidDataException("The MetaMorph stack states no planes.");

    var width = checked((int)directory.Get(TiffConstants.TagImageWidth, 0));
    var height = checked((int)directory.Get(TiffConstants.TagImageLength, 0));
    var samples = (int)directory.Get(TiffConstants.TagSamplesPerPixel, 1);
    var bits = (int)directory.Get(TiffConstants.TagBitsPerSample, 1);
    var sampleFormat = (int)directory.Get(339, 1);
    var compression = directory.Get(TiffConstants.TagCompression, 1);
    if (width < 1 || height < 1)
      throw new InvalidDataException("The MetaMorph stack has no pixels.");
    if (samples is not (1 or 3) || bits is not (8 or 16 or 32))
      throw new InvalidDataException($"MetaMorph stacks of {samples} samples of {bits} bits are not read.");
    if (compression != 1)
      throw new InvalidDataException($"The MetaMorph stack is compressed ({compression}); its planes follow each other only uncompressed.");
    if (samples > 1 && directory.Get(TiffConstants.TagPlanarConfig, 1) != 1)
      throw new InvalidDataException("A MetaMorph stack in separate colour planes is not read.");

    var planes = _Planes(data, directory, width, height, samples, bits, planeCount);
    var infos = _PlaneInfos(data, uic2, uic.GetValueOrDefault(Uic3), planeCount, uic.ContainsKey(Uic2));
    var description = directory.GetBytes(270);

    return new() {
      Width = width,
      Height = height,
      SamplesPerPixel = samples,
      BitsPerSample = bits,
      SampleFormat = sampleFormat,
      IsWhiteZero = samples == 1 && directory.Get(TiffConstants.TagPhotometric, 1) == 0,
      Planes = planes,
      PlaneInfos = infos,
      HasWavelengths = uic.ContainsKey(Uic3),
      Tags = _Uic1(data, uic1, planeCount),
      PlaneTags = uic.TryGetValue(Uic4, out var uic4) ? _Uic4(data, uic4, planeCount) : [],
      Descriptions = description == null ? [] : Encoding.Latin1.GetString(description).TrimEnd('\0').Split('\0'),
    };
  }

  /// <summary>Whether the first directory carries a UIC1 tag; open where the directory lies beyond the bytes.</summary>
  internal static bool? Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      return null;
    if (data[0] != 0x49 || data[1] != 0x49 || BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) != TiffConstants.MagicNumber)
      return false;

    var first = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (first < 8 || first > data.Length - 2)
      return null;

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)first..]);
    for (var i = 0; i < count; ++i) {
      var at = (long)first + 2 + i * 12L;
      if (at + 2 > data.Length)
        return null;

      var tag = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)at..]);
      if (tag == Uic1)
        return true;
      if (tag > Uic1)
        return false;
    }

    return false;
  }

  private readonly record struct _Entry(ushort Type, long Count, int Offset);

  /// <summary>The UIC entries as they stand: their field is always an offset, whatever its type and count would say.</summary>
  private static Dictionary<ushort, _Entry> _UicEntries(byte[] data, int first) {
    var result = new Dictionary<ushort, _Entry>();
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(first));
    for (var i = 0; i < count && first + 2 + (i + 1) * 12 <= data.Length; ++i) {
      var at = first + 2 + i * 12;
      var tag = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
      if (tag is < Uic1 or > Uic4)
        continue;

      var offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 8));
      if (offset < 8 || offset >= data.Length)
        throw new InvalidDataException($"The MetaMorph tag {tag} points outside the file.");

      result.TryAdd(tag, new(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2)), BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4)), (int)offset));
    }

    return result;
  }

  /// <summary>
  /// The planes: where StripOffsets lists the strips of every plane, those; otherwise the planes follow the first one,
  /// each strip of plane <c>p</c> as far after the first plane's strip as <c>p</c> planes are long.
  /// </summary>
  private static byte[][] _Planes(byte[] data, TiffDirectory directory, int width, int height, int samples, int bits, int planeCount) {
    var rowBytes = checked(width * samples * bits / 8);
    var planeBytes = checked(rowBytes * height);
    var offsets = directory.GetAll(TiffConstants.TagStripOffsets) ?? throw new InvalidDataException("The MetaMorph stack has no strips.");
    var rowsPerStrip = (int)Math.Clamp(directory.Get(TiffConstants.TagRowsPerStrip, height), 1, height);
    var stripsPerPlane = (height + rowsPerStrip - 1) / rowsPerStrip;
    if (offsets.Length < stripsPerPlane)
      throw new InvalidDataException($"The MetaMorph stack lists {offsets.Length} strips where a plane needs {stripsPerPlane}.");

    var listsEveryPlane = offsets.Length >= (long)stripsPerPlane * planeCount && planeCount > 1;
    var planes = new byte[planeCount][];
    for (var p = 0; p < planeCount; ++p) {
      var plane = planes[p] = new byte[planeBytes];
      for (var s = 0; s < stripsPerPlane; ++s) {
        var start = listsEveryPlane ? offsets[p * stripsPerPlane + s] : offsets[s] + (long)p * planeBytes;
        var length = Math.Min(rowsPerStrip, height - s * rowsPerStrip) * rowBytes;
        if (start < 0 || start + length > data.Length)
          throw new InvalidDataException($"Plane {p} of the MetaMorph stack runs past the end of the file.");

        data.AsSpan((int)start, length).CopyTo(plane.AsSpan(s * rowsPerStrip * rowBytes));
      }
    }

    return planes;
  }

  private static MetaMorphStkPlane[] _PlaneInfos(byte[] data, _Entry uic2, _Entry? uic3, int planeCount, bool hasUic2) {
    var result = new MetaMorphStkPlane[planeCount];
    if (hasUic2) {
      if (uic2.Type != _TYPE_RATIONAL || uic2.Offset + 24L * planeCount > data.Length)
        throw new InvalidDataException("The MetaMorph UIC2 tag is not six numbers a plane.");

      for (var p = 0; p < planeCount; ++p) {
        var at = data.AsSpan(uic2.Offset + p * 24);
        result[p] = new(_U32(at, 0), _U32(at, 4), _U32(at, 8), _U32(at, 12), _U32(at, 16), _U32(at, 20));
      }
    }

    if (uic3 is { } wavelengths && wavelengths.Type == _TYPE_RATIONAL && wavelengths.Offset + 8L * planeCount <= data.Length)
      for (var p = 0; p < planeCount; ++p) {
        var at = data.AsSpan(wavelengths.Offset + p * 8);
        result[p] = result[p] with { WavelengthNumerator = _U32(at, 0), WavelengthDenominator = _U32(at, 4) };
      }

    return result;
  }

  /// <summary>
  /// The UIC1 list: pairs of a tag number and a value or an offset. What tifffile cannot read here (an offset below 8,
  /// a value running past the end, the per-plane tags of a stack) is left out, as tifffile leaves it out.
  /// </summary>
  private static List<MetaMorphStkTag> _Uic1(byte[] data, _Entry uic1, int planeCount) {
    var result = new List<MetaMorphStkTag>();
    if (uic1.Type != _TYPE_LONG)
      return result;

    for (long i = 0; i < uic1.Count; ++i) {
      var at = uic1.Offset + i * 8;
      if (at + 8 > data.Length)
        break;

      var id = (int)_U32(data, (int)at);
      var value = _U32(data, (int)at + 4);
      if (planeCount > 1 && _skippedInStacks.Contains(id))
        continue;

      if (MetaMorphStkTag.KindOf(id) == MetaMorphStkTagKind.Integer) {
        result.Add(MetaMorphStkTag.OfInteger(id, value));
        continue;
      }

      if (value < 8 || value >= data.Length)
        continue;

      var size = MetaMorphStkTag.SizeAt(id, data, (int)value, planeCount);
      if (size >= 0)
        result.Add(new(id, data.AsSpan((int)value, size).ToArray()));
    }

    return result;
  }

  /// <summary>The UIC4 list: a 16-bit tag number and its value in place, until the number 0.</summary>
  private static List<MetaMorphStkTag> _Uic4(byte[] data, _Entry uic4, int planeCount) {
    var result = new List<MetaMorphStkTag>();
    if (uic4.Type != _TYPE_LONG)
      return result;

    var at = uic4.Offset;
    while (at + 2 <= data.Length) {
      int id = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
      at += 2;
      if (id == 0)
        break;

      var size = MetaMorphStkTag.SizeAt(id, data, at, planeCount);
      if (size < 0)
        throw new InvalidDataException($"The MetaMorph UIC4 tag {id} runs past the end of the file.");

      result.Add(new(id, data.AsSpan(at, size).ToArray()));
      at += size;
    }

    return result;
  }

  private static uint _U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
