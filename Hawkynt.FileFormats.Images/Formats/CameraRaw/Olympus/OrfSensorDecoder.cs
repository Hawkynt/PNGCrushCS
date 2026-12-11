using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Olympus/OM System ORF and ORI files.</summary>
/// <remarks>
/// An ORF is a TIFF whose magic word is <c>RO</c> (<c>IIRO</c>), <c>RS</c> (<c>IIRS</c>) or, big-endian,
/// <c>OR</c> (<c>MMOR</c>); an ORI, which an OM body writes beside a high-resolution shot, is the same
/// file holding the base exposure. The first directory names the sensor data and the maker note's
/// ImageProcessing directory (tag 0x2040) says how to read it: how many bits are valid, the black
/// level per filter position, the white balance, the crop and the compression parameters.
/// <para/>
/// Four sensor layouts are read, chosen the way LibRaw chooses them so that the samples match its
/// <c>raw_image</c> exactly:
/// <list type="bullet">
///   <item>16-bit storage whose first strip is more than a seventh of a byte per sample: Olympus'
///   compression (12-bit, and 14-bit on the OM-1 Mark II), see <see cref="OlympusDecompressor"/>;</item>
///   <item>other 16-bit storage: unpacked words, the sample at the top — shifted down by 4, or 6
///   where only 10 bits are valid (E-1, E-10);</item>
///   <item>12-bit storage of 1.5 bytes a sample: Olympus' packing, little-endian 32-bit words read
///   from the top down;</item>
///   <item>other 12-bit storage: big-endian packing, interlaced where the directory says RGB.</item>
/// </list>
/// </remarks>
internal static class OrfSensorDecoder {

  private const ushort _TagWidth = 0x0100;
  private const ushort _TagHeight = 0x0101;
  private const ushort _TagBitsPerSample = 0x0102;
  private const ushort _TagCompression = 0x0103;
  private const ushort _TagPhotometric = 0x0106;
  private const ushort _TagMake = 0x010F;
  private const ushort _TagModel = 0x0110;
  private const ushort _TagStripOffsets = 0x0111;
  private const ushort _TagStripByteCounts = 0x0117;
  private const ushort _TagExif = 0x8769;
  private const ushort _TagDngVersion = 0xC612;
  private const ushort _TagCfaPattern = 0xA302;
  private const ushort _TagMakerNote = 0x927C;

  // Maker note, main directory (the oldest bodies keep these here).
  private const ushort _TagImageProcessing = 0x2040;
  private const ushort _TagOldBlackLevel = 0x1012;
  private const ushort _TagOldRedBalance = 0x1017;
  private const ushort _TagOldBlueBalance = 0x1018;
  private const ushort _TagOldValidBits = 0x102C;

  // Maker note, ImageProcessing directory.
  private const ushort _TagWhiteBalance = 0x0100;
  private const ushort _TagBlackLevel = 0x0600;
  private const ushort _TagValidBits = 0x0611;
  private const ushort _TagCropLeft = 0x0612;
  private const ushort _TagCropTop = 0x0613;
  private const ushort _TagCropWidth = 0x0614;
  private const ushort _TagCropHeight = 0x0615;

  /// <summary>Larger than any Olympus sensor, the 80-megapixel high-resolution mode included (10400 × 7792).</summary>
  private const int _MaxDimension = 16384;

  /// <summary>Samples beyond which a stated geometry is refused rather than allocated.</summary>
  private const long _MaxSamples = 128L * 1024 * 1024;

  /// <summary>How much of a plain TIFF is looked at to decide whether Olympus wrote it.</summary>
  private const int _ClaimWindow = 1 << 20;

  private enum Layout { Compressed, Unpacked, Packed }

  /// <summary>What the headers say about the sensor data.</summary>
  private sealed record Header(
    CameraRawSensor Sensor,
    Layout Layout,
    int Offset,
    long DeclaredEnd,
    bool LittleEndian,
    int Shift,
    int PackBits,
    int PackFlags,
    bool CompressionTagSet,
    OlympusCodecParameters Parameters);

  /// <summary>Whether the bytes are an Olympus ORF/ORI: an Olympus magic word, or a plain TIFF (not a DNG) whose Make is Olympus or OM Digital.</summary>
  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 16)
      return false;

    if (_IsOlympusMagic(data))
      return true;

    var tiff = (data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0)
               || (data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42);
    if (!tiff)
      return false;

    try {
      var window = data[..Math.Min(data.Length, _ClaimWindow)].ToArray();
      var little = data[0] == 'I';
      var ifd0 = new OrfDirectory(window, _FirstIfd(window, little), little, 0);
      return !ifd0.Has(_TagDngVersion) && _IsOlympusMake(ifd0.Text(_TagMake));
    } catch (Exception ex) when (ex is InvalidDataException or ArgumentException) {
      return false;
    }
  }

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is truncated or states an impossible geometry.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) => _ReadHeader(data).Sensor;

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or states an impossible geometry.</exception>
  internal static CameraRawSensor Decode(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var header = _ReadHeader(data);
    var sensor = header.Sensor;
    if (header.DeclaredEnd > data.Length)
      throw new InvalidDataException(
        $"The Olympus sensor data is stated to end at byte {header.DeclaredEnd}, but the file has only {data.Length}; it is truncated.");

    var samples = header.Layout switch {
      Layout.Compressed => OlympusDecompressor.Decode(data, header.Offset, data.Length - header.Offset, sensor.Width, sensor.Height, header.Parameters),
      Layout.Unpacked => OlympusUncompressed.Unpacked(data, header.Offset, sensor.Width, sensor.Height, header.LittleEndian, header.Shift),
      _ => OlympusUncompressed.Packed(data, header.Offset, sensor.Width, sensor.Height, header.PackBits, header.PackFlags, header.CompressionTagSet),
    };

    return new() {
      Width = sensor.Width,
      Height = sensor.Height,
      Samples = samples,
      BitsPerSample = sensor.BitsPerSample,
      CfaWidth = sensor.CfaWidth,
      CfaHeight = sensor.CfaHeight,
      CfaPattern = sensor.CfaPattern,
      BlackLevels = sensor.BlackLevels,
      WhiteLevel = sensor.WhiteLevel,
      WhiteBalance = sensor.WhiteBalance,
      CropLeft = sensor.CropLeft,
      CropTop = sensor.CropTop,
      CropWidth = sensor.CropWidth,
      CropHeight = sensor.CropHeight,
      Codec = sensor.Codec,
    };
  }

  private static bool _IsOlympusMagic(ReadOnlySpan<byte> data)
    => (data[0] == 'I' && data[1] == 'I' && data[2] == 'R' && data[3] is (byte)'O' or (byte)'S')
       || (data[0] == 'M' && data[1] == 'M' && data[2] == 'O' && data[3] == 'R');

  private static bool _IsOlympusMake(string make)
    => make.StartsWith("OLYMPUS", StringComparison.OrdinalIgnoreCase)
       || make.StartsWith("OM Digi", StringComparison.OrdinalIgnoreCase);

  private static int _FirstIfd(byte[] data, bool littleEndian) {
    if (data.Length < 8)
      throw new InvalidDataException("Too small for an Olympus raw file.");

    var offset = littleEndian
      ? data[4] | data[5] << 8 | data[6] << 16 | data[7] << 24
      : data[4] << 24 | data[5] << 16 | data[6] << 8 | data[7];
    if (offset < 8 || offset >= data.Length)
      throw new InvalidDataException($"The Olympus raw file's first directory offset {offset} is outside the file.");

    return offset;
  }

  private static Header _ReadHeader(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 16 || !(data[0] == 'I' && data[1] == 'I' || data[0] == 'M' && data[1] == 'M'))
      throw new InvalidDataException("Not an Olympus raw file: no TIFF byte order mark.");

    var little = data[0] == 'I';
    var ifd0 = new OrfDirectory(data, _FirstIfd(data, little), little, 0);

    var width = (long)(ifd0.Value(_TagWidth) ?? 0);
    var height = (long)(ifd0.Value(_TagHeight) ?? 0);
    if (width <= 0 || height <= 0 || width > _MaxDimension || height > _MaxDimension || width * height > _MaxSamples)
      throw new InvalidDataException($"The Olympus raw file states a {width} × {height} sensor, which is not a real one.");

    var offsets = ifd0.Values(_TagStripOffsets);
    var counts = ifd0.Values(_TagStripByteCounts);
    if (offsets.Length == 0 || counts.Length == 0)
      throw new InvalidDataException("The Olympus raw file names no sensor data.");

    var compression = ifd0.Value(_TagCompression) ?? 1;
    if (compression > 1)
      throw new InvalidDataException($"The Olympus raw file states compression {compression}, which no ORF sensor layout uses.");

    var bits = (int)(ifd0.Value(_TagBitsPerSample) ?? 16);
    var photometric = ifd0.Value(_TagPhotometric) ?? 32803;
    var make = ifd0.Text(_TagMake);

    var notes = _MakerNote(data, ifd0, little);

    var validBits = (int)(notes.ImageProcessing?.Value(_TagValidBits) ?? notes.Main?.Value(_TagOldValidBits) ?? 12);
    if (validBits is < 8 or > 16)
      validBits = 12;

    var cfa = _CfaPattern(data, ifd0, little);

    // ---- Which layout, chosen as LibRaw chooses it (it compares the FIRST strip's byte count). ----
    var first = (long)counts[0];
    var pixels = width * height;
    Layout layout;
    var shift = 0;
    var packBits = 12;
    var packFlags = 0;
    string codec;
    long declaredEnd;
    var total = 0L;
    foreach (var count in counts)
      total += count;

    switch (bits) {
      case 14 or 16 when first * 7 > pixels:
        layout = Layout.Compressed;
        codec = $"Olympus compressed {validBits}-bit";
        declaredEnd = (long)offsets[0] + counts[0];
        break;
      case 14 or 16:
        layout = Layout.Unpacked;
        shift = 4 + (validBits == 10 ? 2 : 0);
        codec = $"Olympus unpacked {validBits}-bit";
        declaredEnd = (long)offsets[0] + pixels * 2;
        break;
      case 12:
        layout = Layout.Packed;
        if (_IsOlympusMake(make) && first * 2 == pixels * 3)
          packFlags = 24;
        if (first * 5 == pixels * 8)
          packFlags = 81;
        if (photometric == 2)
          packFlags = 6;

        codec = packFlags switch {
          24 => "Olympus packed 12-bit",
          81 => "Packed 12-bit with padding",
          6 => "Interlaced packed 12-bit",
          _ => "Packed 12-bit",
        };
        declaredEnd = (long)offsets[0] + Math.Min(total, pixels * 2);
        break;
      default:
        throw new InvalidDataException($"The Olympus raw file stores {bits} bits a sample, which no ORF sensor layout uses.");
    }

    // ---- Levels, balance and crop from the maker note. ----
    var black = _BlackLevels(notes, cfa, validBits);
    float[]? balance = null;
    if (notes.ImageProcessing?.Values(_TagWhiteBalance) is { Length: >= 2 } levels && levels[0] > 0 && levels[1] > 0)
      balance = [levels[0] / 256f, 1f, levels[1] / 256f];
    else if (notes.Main?.Value(_TagOldRedBalance) is { } red && notes.Main.Value(_TagOldBlueBalance) is { } blue && red > 0 && blue > 0)
      balance = [red / 256f, 1f, blue / 256f];

    int cropLeft = 0, cropTop = 0, cropWidth = 0, cropHeight = 0;
    if (notes.ImageProcessing is { } ip
        && ip.Value(_TagCropLeft) is { } cl && ip.Value(_TagCropTop) is { } ct
        && ip.Value(_TagCropWidth) is { } cw && ip.Value(_TagCropHeight) is { } ch
        && cw > 0 && ch > 0 && cl + cw <= width && ct + ch <= height) {
      (cropLeft, cropTop, cropWidth, cropHeight) = ((int)cl, (int)ct, (int)cw, (int)ch);
    }

    var parameters = OlympusCodecParameters.Defaults;
    if (notes.ImageProcessing is { } processing && processing.Has(0x0653)) {
      var values = new int[OlympusCodecParameters.Tags.Length];
      for (var i = 0; i < values.Length; ++i)
        values[i] = (int)(processing.Value(OlympusCodecParameters.Tags[i]) ?? 0);

      parameters = new(values[0], values[1], values[2], values[3], values[4], values[5], values[6],
        values[7], values[8], values[9], values[10], values[11], values[12], values[13]);
    }

    var sensor = new CameraRawSensor {
      Width = (int)width,
      Height = (int)height,
      BitsPerSample = validBits,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = cfa,
      BlackLevels = black,
      WhiteLevel = (1 << validBits) - 1,
      WhiteBalance = balance,
      CropLeft = cropLeft,
      CropTop = cropTop,
      CropWidth = cropWidth,
      CropHeight = cropHeight,
      Codec = codec,
    };

    var offset = offsets[0];
    if (offset >= int.MaxValue)
      throw new InvalidDataException("The Olympus sensor data starts beyond what a file this reader handles can hold.");

    return new(sensor, layout, (int)offset, declaredEnd, little, shift, packBits, packFlags, compression == 1, parameters);
  }

  /// <summary>The maker note's main directory and its ImageProcessing sub-directory, where present.</summary>
  private static (OrfDirectory? Main, OrfDirectory? ImageProcessing) _MakerNote(byte[] data, OrfDirectory ifd0, bool little) {
    try {
      if (ifd0.Value(_TagExif) is not { } exifAt || exifAt >= data.Length)
        return (null, null);

      var exif = new OrfDirectory(data, (int)exifAt, little, 0);
      if (!exif.TryGet(_TagMakerNote, out var note))
        return (null, null);

      var at = note.ValueAt;
      OrfDirectory main;
      if (_StartsWith(data, at, "OM SYSTEM\0"u8)) {
        // "OM SYSTEM\0\0\0", byte order, version; offsets relative to the note.
        var order = data[at + 12] == 'I';
        main = new(data, at + 16, order, at);
      } else if (_StartsWith(data, at, "OLYMPUS\0"u8)) {
        // "OLYMPUS\0", byte order, version; offsets relative to the note.
        var order = data[at + 8] == 'I';
        main = new(data, at + 12, order, at);
      } else if (_StartsWith(data, at, "OLYMP\0"u8)) {
        // The oldest header: two bytes of version, offsets relative to the file, the file's byte order.
        main = new(data, at + 8, little, 0);
      } else
        return (null, null);

      OrfDirectory? processing = null;
      if (main.Value(_TagImageProcessing) is { } sub && main.Base + (long)sub < data.Length)
        processing = new(data, main.Base + (int)sub, main.LittleEndian, main.Base);

      return (main, processing);
    } catch (InvalidDataException) {
      // A maker note that does not parse costs the levels and the balance, not the picture.
      return (null, null);
    }
  }

  private static bool _StartsWith(byte[] data, int at, ReadOnlySpan<byte> prefix)
    => at >= 0 && at + prefix.Length + 8 <= data.Length && data.AsSpan(at, prefix.Length).SequenceEqual(prefix);

  /// <summary>The 2×2 filter layout from EXIF's CFAPattern, or red-green-green-blue where it states none.</summary>
  private static byte[] _CfaPattern(byte[] data, OrfDirectory ifd0, bool little) {
    try {
      if (ifd0.Value(_TagExif) is { } exifAt && exifAt < data.Length) {
        var exif = new OrfDirectory(data, (int)exifAt, little, 0);
        if (exif.TryGet(_TagCfaPattern, out var entry) && entry.Count >= 8 && entry.ValueAt + 8 <= data.Length
            && exif.U32(entry.ValueAt) == 0x20002) {
          var pattern = data.AsSpan(entry.ValueAt + 4, 4).ToArray();
          if (Array.TrueForAll(pattern, static c => c <= 2))
            return pattern;
        }
      }
    } catch (InvalidDataException) {
      // Fall through to the default layout.
    }

    return [0, 1, 1, 2];
  }

  /// <summary>
  /// The black level per filter position. Olympus states it red, green, green, blue (in 12-bit
  /// units even for 14-bit data, which LibRaw scales by four); it is placed onto whichever cell of
  /// the pattern holds each colour, the first green cell taking the first green value.
  /// </summary>
  private static int[] _BlackLevels(in (OrfDirectory? Main, OrfDirectory? ImageProcessing) notes, byte[] cfa, int validBits) {
    uint[] stated = [];
    try {
      stated = notes.ImageProcessing?.Values(_TagBlackLevel) is { Length: >= 4 } fromProcessing
        ? fromProcessing
        : notes.Main?.Values(_TagOldBlackLevel) is { Length: >= 4 } fromMain ? fromMain : [];
    } catch (InvalidDataException) {
      // No levels rather than no picture.
    }

    if (stated.Length < 4)
      return [0];

    var scale = validBits == 14 ? 4 : 1;
    var result = new int[4];
    var greens = 0;
    for (var cell = 0; cell < 4; ++cell)
      result[cell] = cfa[cell] switch {
        0 => (int)stated[0] * scale,
        2 => (int)stated[3] * scale,
        _ => (int)stated[greens++ == 0 ? 1 : 2] * scale,
      };

    return result;
  }
}
