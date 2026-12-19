using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.CameraRaw;

/// <summary>
/// Kodak's raw files: DCR, KDC and the DCS TIFFs. Every one is a TIFF whose Make names Kodak; what
/// differs is where the sensor sits and how it is coded, which LibRaw decides from the compression,
/// the photometric interpretation, Kodak's private tags and, for the oldest bodies, the model.
/// </summary>
/// <remarks>
/// The choice of decoder, the geometry and the linearisation curve follow LibRaw's
/// <c>identify.cpp</c>, <c>tiff.cpp</c> and <c>kodak.cpp</c> (LGPL-2.1); the decoders themselves are in
/// <see cref="KodakDecompressors"/> and <see cref="KodakRadcDecoder"/>. The samples are LibRaw's
/// <c>raw_image</c>: the curve the file states is applied, as LibRaw applies it while decoding, and
/// nothing else.
/// </remarks>
internal static class KodakSensorDecoder {

  private const ushort _Exif = 0x8769;
  private const ushort _KodakIfd = 0x8290;
  private const ushort _KodakIfdAlternative = 0xfe00;
  private const ushort _GrayResponseCurve = 0x0123;
  private const ushort _CompressedBitsPerPixel = 0x9102;
  private const ushort _KodakLinearTable = 0x090d;
  private const ushort _KodakWidth = 0xfa13;
  private const ushort _KodakHeight = 0xfa14;
  private const ushort _KodakDataOffset = 0xfd04;
  private const ushort _KodakCfa = 0xfd09;
  private const int _MaxDirectories = 64;
  private const long _MaxSamples = 120L * 1024 * 1024;

  /// <summary>How the sensor of one file is coded.</summary>
  internal enum Codec { Radc, Dc120, KodakJpeg, Kodak65000, KodakRgb, KodakYCbCr, Kodak262, LosslessJpeg, EightBit, Packed12 }

  /// <summary>Everything needed to decode the sensor, read from the directories alone.</summary>
  internal sealed record Layout(
    Codec Codec, string Model, int Width, int Height, int Offset, int Length, bool LittleEndian,
    ushort[] Curve, int CurveMaximum, byte[] Pattern, int AbsoluteBits, int CropLeft, int CropWidth);

  private static bool _IsTiff(ReadOnlySpan<byte> data)
    => data.Length >= 8 && (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8));

  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (!_IsTiff(data))
      return false;
    try {
      // Kodak's directories, Kodak IFD included, all sit near the start; the window keeps an ordinary
      // TIFF from being copied whole only to be turned away.
      return _Layout(data[..Math.Min(data.Length, 1 << 20)].ToArray(), data.Length) != null;
    } catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) {
      return false;
    }
  }

  internal static CameraRawSensor ReadHeader(byte[] data) => _Sensor(_RequireLayout(data), []);

  internal static CameraRawSensor Decode(byte[] data) {
    var layout = _RequireLayout(data);
    var samples = layout.Codec switch {
      Codec.Radc => KodakRadcDecoder.Decode(data.AsSpan(layout.Offset), layout.Width, layout.Height, layout.AbsoluteBits),
      Codec.Dc120 => KodakDecompressors.DecodeDc120(data, layout.Offset, layout.Width, layout.Height),
      Codec.KodakJpeg => _KodakJpeg(data, layout),
      Codec.Kodak65000 => KodakDecompressors.Decode65000(data, layout.Offset, layout.Width, layout.Height, layout.LittleEndian, layout.Curve),
      Codec.KodakRgb => KodakDecompressors.DecodeRgb(data, layout.Offset, layout.Width, layout.Height, layout.LittleEndian),
      Codec.KodakYCbCr => KodakDecompressors.DecodeYCbCr(data, layout.Offset, layout.Width, layout.Height, layout.LittleEndian, layout.Curve),
      Codec.Kodak262 => KodakDecompressors.Decode262(data, layout.Offset, layout.Width, layout.Height, layout.Curve),
      Codec.LosslessJpeg => _LosslessJpeg(data, layout),
      Codec.EightBit => KodakDecompressors.DecodeEightBit(data, layout.Offset, layout.Width, layout.Height, layout.Curve),
      Codec.Packed12 => KodakDecompressors.DecodePacked12(data, layout.Offset, layout.Width, layout.Height),
      _ => throw new NotSupportedException(),
    };
    return _Sensor(layout, samples);
  }

  private static Layout _RequireLayout(byte[] data)
    => (_IsTiff(data) ? _Layout(data, data.Length) : null)
       ?? throw new InvalidDataException("Not a Kodak raw file whose sensor encoding is understood here.");

  private static CameraRawSensor _Sensor(Layout layout, ushort[] samples) {
    var linear = layout.Codec is Codec.KodakRgb or Codec.KodakYCbCr;
    var white = layout.Codec switch {
      Codec.Radc => 0x3fff,
      Codec.Dc120 => 0xff,
      Codec.KodakJpeg => 0xff << 1,
      Codec.Packed12 => 0xfff,
      Codec.KodakRgb => 0xfff,
      _ => layout.CurveMaximum,
    };
    var bits = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Max(1, white));
    return new() {
      Width = layout.Width, Height = layout.Height, Channels = linear ? 3 : 1, Samples = samples,
      BitsPerSample = bits, WhiteLevel = white,
      CfaWidth = linear ? 0 : 2, CfaHeight = linear ? 0 : 2, CfaPattern = linear ? [] : layout.Pattern,
      CropLeft = layout.CropLeft, CropWidth = layout.CropWidth,
      Codec = layout.Codec switch {
        Codec.Radc => "Kodak RADC",
        Codec.Dc120 => "Kodak DC120",
        Codec.KodakJpeg => "Kodak DC120 JPEG",
        Codec.Kodak65000 => "Kodak 65000",
        Codec.KodakRgb => "Kodak 65000 RGB",
        Codec.KodakYCbCr => "Kodak 65000 YCbCr",
        Codec.Kodak262 => "Kodak 262",
        Codec.LosslessJpeg => "Kodak lossless JPEG",
        Codec.EightBit => "Kodak 8-bit",
        _ => "Kodak packed 12-bit",
      },
    };
  }

  /// <summary>Every directory of the file: the IFD chain, SubIFDs, EXIF and Kodak's private IFD.</summary>
  private static (List<OrfDirectory> Images, OrfDirectory? Kodak) _Directories(byte[] data) {
    var little = data[0] == 'I';
    var images = new List<OrfDirectory>();
    OrfDirectory? kodak = null;
    var pending = new Stack<(uint Offset, bool Private)>();
    var visited = new HashSet<uint>();
    pending.Push((RawTiffParser.ReadUInt32(data, 4, little), false));
    while (pending.TryPop(out var item)) {
      var (offset, isPrivate) = item;
      if (offset == 0)
        continue;
      if (offset < 8 || offset > (uint)(data.Length - 2) || !visited.Add(offset) || visited.Count > _MaxDirectories)
        throw new InvalidDataException("Kodak TIFF directory offset, cycle or count is invalid.");

      var directory = new OrfDirectory(data, (int)offset, little, 0);
      if (isPrivate) {
        kodak ??= directory;
        continue;
      }

      images.Add(directory);
      if (directory.Next != 0)
        pending.Push(((uint)directory.Next, false));
      foreach (var tag in new[] { _KodakIfd, _KodakIfdAlternative })
        if (directory.Value(tag) is { } at)
          pending.Push((at, true));
      if (directory.Value(_Exif) is { } exif)
        pending.Push((exif, false));
      if (directory.TryGet(RawTiffParser.TAG_SUB_IFDS, out var sub)) {
        if (sub.Count > _MaxDirectories)
          throw new InvalidDataException("Kodak TIFF has too many SubIFDs.");
        var offsets = directory.Values(RawTiffParser.TAG_SUB_IFDS);
        for (var i = offsets.Length - 1; i >= 0; --i)
          pending.Push((offsets[i], false));
      }
    }

    return (images, kodak);
  }

  /// <summary>The layout of the sensor, or null where the file is not a Kodak raw understood here.</summary>
  /// <param name="data">The file, or a prefix of it holding the directories.</param>
  /// <param name="fileLength">The length of the whole file, against which offsets are checked.</param>
  private static Layout? _Layout(byte[] data, long fileLength) {
    var (images, kodak) = _Directories(data);
    if (images.Count == 0)
      return null;
    var root = images[0];
    var make = root.Text(RawTiffParser.TAG_MAKE);
    if (!make.Contains("KODAK", StringComparison.OrdinalIgnoreCase) || images.Any(d => d.Has(RawTiffParser.TAG_DNG_VERSION)))
      return null;

    var model = root.Text(RawTiffParser.TAG_MODEL);
    var little = root.LittleEndian;
    var (curve, curveMaximum) = _Curve(images, kodak);

    var cfa = images
      .Where(d => d.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION) == 32803)
      .OrderByDescending(d => (long)(d.Value(RawTiffParser.TAG_IMAGE_WIDTH) ?? 0) * (d.Value(RawTiffParser.TAG_IMAGE_LENGTH) ?? 0))
      .FirstOrDefault();

    if (_HasModel(model, "DC40") || _HasModel(model, "DC50")) {
      // LibRaw fixes the geometry and start of both: the directory's 756 x 504 is the visible part.
      var cbpp = (int)(cfa?.Value(_CompressedBitsPerPixel) ?? images.Select(d => d.Value(_CompressedBitsPerPixel)).FirstOrDefault(v => v != null) ?? 0);
      var start = _HasModel(model, "DC40") ? 1152 : 19712;
      return _Checked(new(Codec.Radc, model, 768, 512, start, 0, little, curve, curveMaximum, [1, 0, 2, 1], cbpp == 243 ? 6 : 5, 0, 0), fileLength);
    }

    if (_HasModel(model, "DC120")) {
      if (cfa == null)
        return null;
      var compression = cfa.Value(RawTiffParser.TAG_COMPRESSION) ?? 1;
      var (start, length) = _Strip(cfa);
      return _Checked(new(compression == 7 ? Codec.KodakJpeg : Codec.Dc120, model, 848, 976, start, length, little, curve, curveMaximum, [1, 0, 2, 1], 0, 0, 0), fileLength);
    }

    if (cfa != null) {
      var compression = cfa.Value(RawTiffParser.TAG_COMPRESSION) ?? 1;
      var codec = compression switch {
        65000 => Codec.Kodak65000,
        262 => Codec.Kodak262,
        7 => Codec.LosslessJpeg,
        1 when cfa.Value(RawTiffParser.TAG_BITS_PER_SAMPLE) == 8 => Codec.EightBit,
        _ => (Codec?)null,
      };
      if (codec == null)
        return null;
      var (start, length) = _Strip(cfa);
      return _Checked(new(codec.Value, model, _Dimension(cfa, RawTiffParser.TAG_IMAGE_WIDTH), _Dimension(cfa, RawTiffParser.TAG_IMAGE_LENGTH),
        start, length, little, curve, curveMaximum, _Pattern(cfa, RawTiffParser.TAG_CFA_PATTERN), 0, 0, 0), fileLength);
    }

    if (images.FirstOrDefault(d => d.Has(_KodakDataOffset)) is { } packed && kodak != null) {
      // EasyShare and P-series KDC: the geometry is in Kodak's IFD, the start in a private table.
      var width = (int)(kodak.Value(_KodakWidth) ?? 0);
      var height = (int)((kodak.Value(_KodakHeight) ?? 0) + 1) & -2;
      if (!packed.TryGet(_KodakDataOffset, out var table) || table.Count < 13)
        return null;
      var start = (long)packed.U32(table.ValueAt + 16) + packed.U32(table.ValueAt + 48);
      if (_StripModel(model, make).StartsWith("EasyShare", StringComparison.OrdinalIgnoreCase))
        start = start < 0x15000 ? 0x15000 : 0x17000;
      if (start > int.MaxValue)
        return null;
      return _Checked(new(Codec.Packed12, model, width, height, (int)start, 0, little, curve, curveMaximum, _Pattern(packed, _KodakCfa), 0, 0, 0), fileLength);
    }

    // The DCS 4x0 and EOS DCS keep their mosaic as an ordinary 8-bit grey picture beside the thumbnail.
    var grey = images
      .Where(d => d.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION) is 1 && (d.Value(RawTiffParser.TAG_SAMPLES_PER_PIXEL) ?? 1) == 1
        && d.Value(RawTiffParser.TAG_BITS_PER_SAMPLE) == 8 && (d.Value(RawTiffParser.TAG_COMPRESSION) ?? 1) == 1 && d.Value(254) == 0)
      .OrderByDescending(d => (long)(d.Value(RawTiffParser.TAG_IMAGE_WIDTH) ?? 0) * (d.Value(RawTiffParser.TAG_IMAGE_LENGTH) ?? 0))
      .FirstOrDefault();
    if (grey != null && (model.Contains("DCS", StringComparison.OrdinalIgnoreCase) || _HasModel(model, "NC2000"))) {
      var (start, length) = _Strip(grey);
      var width = _Dimension(grey, RawTiffParser.TAG_IMAGE_WIDTH);
      var bordered = _HasModel(model, "NC2000") || model.StartsWith("EOSDCS", StringComparison.Ordinal) || model.StartsWith("DCS4", StringComparison.Ordinal);
      return _Checked(new(Codec.EightBit, model, width, _Dimension(grey, RawTiffParser.TAG_IMAGE_LENGTH), start, length, little,
        curve, curveMaximum, [1, 0, 2, 1], 0, bordered ? 2 : 0, bordered ? width - 4 : 0), fileLength);
    }

    // A file holding only the full-colour 65000 encodings: the largest one is the picture.
    var colour = images
      .Where(d => d.Value(RawTiffParser.TAG_COMPRESSION) == 65000 && d.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION) is 2 or 6)
      .OrderByDescending(d => (long)(d.Value(RawTiffParser.TAG_IMAGE_WIDTH) ?? 0) * (d.Value(RawTiffParser.TAG_IMAGE_LENGTH) ?? 0))
      .FirstOrDefault();
    if (colour != null) {
      var (start, length) = _Strip(colour);
      var codec = colour.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION) == 2 ? Codec.KodakRgb : Codec.KodakYCbCr;
      return _Checked(new(codec, model, _Dimension(colour, RawTiffParser.TAG_IMAGE_WIDTH), _Dimension(colour, RawTiffParser.TAG_IMAGE_LENGTH),
        start, length, little, curve, curveMaximum, [], 0, 0, 0), fileLength);
    }

    return null;
  }

  /// <summary>Whether a model string names this body, as a word of its own.</summary>
  private static bool _HasModel(string model, string name) {
    var at = model.IndexOf(name, StringComparison.OrdinalIgnoreCase);
    return at >= 0 && (at + name.Length == model.Length || !char.IsDigit(model[at + name.Length]));
  }

  /// <summary>The model without the maker's name in front, as LibRaw compares it.</summary>
  private static string _StripModel(string model, string make) {
    foreach (var prefix in new[] { "KODAK ", "Kodak ", "EASTMAN KODAK COMPANY " })
      if (model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        return model[prefix.Length..];
    return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model[make.Length..].TrimStart() : model;
  }

  private static int _Dimension(OrfDirectory directory, ushort tag) => (int)Math.Min(int.MaxValue, directory.Value(tag) ?? 0);

  private static (int Offset, int Length) _Strip(OrfDirectory directory) {
    var offset = directory.Value(RawTiffParser.TAG_STRIP_OFFSETS) ?? 0;
    var length = directory.Value(RawTiffParser.TAG_STRIP_BYTE_COUNTS) ?? 0;
    return ((int)Math.Min(int.MaxValue, offset), (int)Math.Min(int.MaxValue, length));
  }

  private static byte[] _Pattern(OrfDirectory directory, ushort tag) {
    if (!directory.TryGet(tag, out var entry) || entry.Count != 4)
      return [1, 0, 2, 1];
    var pattern = directory.Values(tag).Select(v => (byte)v).ToArray();
    return pattern.Count(v => v == 0) == 1 && pattern.Count(v => v == 1) == 2 && pattern.Count(v => v == 2) == 1 ? pattern : [1, 0, 2, 1];
  }

  /// <summary>
  /// The linearisation curve: Kodak's own table where its IFD states one, otherwise the TIFF grey
  /// response curve, otherwise the identity. Like LibRaw, a short table is extended with its last value.
  /// </summary>
  private static (ushort[] Curve, int Maximum) _Curve(List<OrfDirectory> images, OrfDirectory? kodak) {
    var source = kodak != null && kodak.Has(_KodakLinearTable) ? (kodak, _KodakLinearTable)
      : images.LastOrDefault(d => d.Has(_GrayResponseCurve)) is { } grey ? (grey, _GrayResponseCurve)
      : ((OrfDirectory?)null, (ushort)0);
    var curve = new ushort[0x10000];
    if (source.Item1 is not { } directory) {
      for (var i = 0; i < curve.Length; ++i)
        curve[i] = (ushort)i;
      return (curve, 0xffff);
    }

    var table = directory.Values(source.Item2);
    var length = Math.Min(table.Length, 0x10000);
    if (length == 0)
      throw new InvalidDataException("A Kodak linearisation table is empty.");
    for (var i = 0; i < length; ++i)
      curve[i] = (ushort)table[i];
    for (var i = length; i < curve.Length; ++i)
      curve[i] = curve[i - 1];
    return (curve, curve[length < 0x1000 ? 0xfff : length - 1]);
  }

  /// <summary>The layout, after its geometry and start are checked against the file.</summary>
  private static Layout _Checked(Layout layout, long fileLength) {
    if (layout.Width <= 0 || layout.Height <= 0 || layout.Width > 65535 || layout.Height > 65535
        || (long)layout.Width * layout.Height * (layout.Codec is Codec.KodakRgb or Codec.KodakYCbCr ? 3 : 1) > _MaxSamples)
      throw new InvalidDataException($"Kodak sensor geometry {layout.Width} x {layout.Height} is invalid.");
    if (layout.Offset < 8 || layout.Offset >= fileLength)
      throw new InvalidDataException("Kodak sensor data starts outside the file.");
    return layout;
  }

  private static ushort[] _LosslessJpeg(byte[] data, Layout layout) {
    var length = layout.Length > 0 ? Math.Min(layout.Length, data.Length - layout.Offset) : data.Length - layout.Offset;
    if ((long)layout.Width * layout.Height > 8L * length)
      throw new InvalidDataException("Kodak lossless JPEG strip is too short for the stated geometry.");
    var decoded = LosslessJpegDecoder.Decode(data.AsSpan(layout.Offset, length).ToArray());
    var count = layout.Width * layout.Height;
    if ((long)decoded.Width * decoded.Height * decoded.ComponentCount < count)
      throw new InvalidDataException("Kodak lossless JPEG does not cover the sensor.");
    var samples = new ushort[count];
    for (var i = 0; i < count; ++i)
      samples[i] = layout.Curve[decoded.Samples[i]];
    return samples;
  }

  private static ushort[] _KodakJpeg(byte[] data, Layout layout) {
    var length = layout.Length > 0 ? Math.Min(layout.Length, data.Length - layout.Offset) : data.Length - layout.Offset;
    var swapped = data.AsSpan(layout.Offset, length & ~1).ToArray();
    for (var i = 0; i + 1 < swapped.Length; i += 2)
      (swapped[i], swapped[i + 1]) = (swapped[i + 1], swapped[i]);
    var picture = JpegFile.ToRawImage(JpegReader.FromSpan(swapped));
    if (picture.Width != layout.Width || picture.Height * 2 != layout.Height)
      throw new InvalidDataException("The Kodak DC120 JPEG does not match the sensor geometry.");
    var rgb = PixelConverter.Convert(picture, PixelFormat.Rgb24);
    return KodakDecompressors.FromKodakJpeg(rgb.PixelData, layout.Width, layout.Height);
  }
}
