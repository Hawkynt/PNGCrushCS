using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Fujifilm RAF files.</summary>
/// <remarks>
/// A RAF opens with a fixed header — the model name at 28, then big-endian offsets at 84: the JPEG
/// preview, a container of tagged metadata, and the sensor area ("CFA"). Newer files put a small
/// little-endian TIFF at the start of the sensor area whose 0xF000 directory states the raw size
/// (0xF001/0xF002), bits per sample (0xF003), where the samples start and how many bytes they take
/// (0xF007/0xF008), the black level over the filter cell (0xF00A) and the white balance as shot
/// (0xF00E); older ones start the samples there directly and leave the size to the metadata container
/// (tag 0x100). The container also carries the X-Trans layout (0x131, stored back to front), the
/// SuperCCD layout (0x130), the camera's crop (0x110/0x111), and on older bodies the black level
/// (0x4000) and the white balance (0x2FF0), both in G R G B order.
/// <para/>
/// The samples come in one of four encodings, told apart the way LibRaw tells them apart:
/// <list type="bullet">
/// <item>12 bits packed into 24-bit little-endian groups, two samples a group, the pair swapped
/// (where 0xF006 is present; without it the groups are bytes);</item>
/// <item>14 bits packed, seven bytes holding four samples in 32-bit-swapped order, where the byte count
/// is exactly 7/4 per sample;</item>
/// <item>16 bits a sample, where the byte count is exactly two per sample, in the byte order of the
/// preview's Exif header (the older SuperCCD bodies);</item>
/// <item>anything else that opens with the compressed stream header — Fujifilm's own lossless or lossy
/// compression, for X-Trans and Bayer (<see cref="FujiCompressedDecompressor"/>).</item>
/// </list>
/// The samples are what LibRaw's <c>raw_image</c> holds — the whole stored sensor, masked border
/// included — and the decoder is held to it sample for sample. A SuperCCD sensor's samples stay in
/// their stored diagonal order; <see cref="CameraRawSensor.FujiLayoutWidth"/> carries what the
/// renderer needs to turn the picture upright (<see cref="FujiSuperCcd"/>).
/// <para/>
/// Some EXR and SuperCCD SR bodies store a second frame after the first (the dynamic-range or
/// low-noise half of a pair), with a metadata container and a sensor area of its own in the offsets
/// table's second row. The first frame is the one developed — the one LibRaw returns by default; the
/// second decodes on request (<see cref="Decode(byte[], int)"/>), and the two are not merged.
/// <para/>
/// Sourcing: rung 1, the container and the choice of encoding as LibRaw's <c>identify</c>,
/// <c>parse_fuji</c>, <c>parse_tiff_ifd</c> and <c>apply_tiff</c> handle them, and the loaders
/// <c>packed_load_raw</c>, <c>fuji_14bit_load_raw</c> and <c>unpacked_load_raw</c> (LGPL-2.1 or
/// CDDL-1.0) — see THIRD-PARTY-NOTICE.Fujifilm.txt.
/// </remarks>
internal static class RafSensorDecoder {

  private static ReadOnlySpan<byte> _Magic => "FUJIFILMCCD-RAW"u8;

  /// <summary>The offsets table ends here.</summary>
  private const int _MinimumHeader = 108;

  /// <summary>No Fujifilm sensor is wider or taller than the compressed header can state.</summary>
  private const int _MaxDimension = 0x4200;

  /// <summary>How the samples are stored.</summary>
  private enum SampleEncoding { Packed, Packed14, Unpacked16, Compressed }

  /// <summary>Everything the headers say, before any sample is read.</summary>
  private sealed record Layout(
    SampleEncoding Kind,
    int Width,
    int Height,
    int Bits,
    long DataOffset,
    long DataLength,
    int PackedFlags,
    bool BigEndian,
    FujiCompressedDecompressor.Header Compressed,
    CameraRawSensor Sensor);

  /// <summary>Whether the bytes are a Fujifilm RAF (the FUJIFILMCCD-RAW header) whose sensor encoding is decoded here.</summary>
  /// <remarks>
  /// A RAF whose headers hold but whose encoding is not one of the four above is left to the preview
  /// path, which shows the camera's own JPEG; one whose headers are cut short or contradict themselves
  /// is claimed, so that decoding refuses it rather than drawing something else in its place.
  /// </remarks>
  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (data.Length < _Magic.Length || !data[.._Magic.Length].SequenceEqual(_Magic))
      return false;

    try {
      _Parse(data.ToArray());
      return true;
    } catch (NotSupportedException) {
      return false;
    } catch (InvalidDataException) {
      return true;
    }
  }

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is truncated or states an impossible geometry.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Parse(data).Sensor;
  }

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or states an impossible geometry.</exception>
  internal static CameraRawSensor Decode(byte[] data) => Decode(data, 0);

  /// <summary>One frame of the sensor with its samples decoded: 0 the first, 1 the second of a two-frame EXR or SuperCCD SR file.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, states an impossible geometry, or has no such frame.</exception>
  internal static CameraRawSensor Decode(byte[] data, int frame) {
    ArgumentNullException.ThrowIfNull(data);
    ArgumentOutOfRangeException.ThrowIfNegative(frame);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(frame, 1);
    var layout = _Parse(data, frame);
    var sensor = layout.Sensor;
    var samples = layout.Kind switch {
      SampleEncoding.Compressed => FujiCompressedDecompressor.Decompress(
        data, layout.DataOffset, layout.DataLength, layout.Compressed, sensor.CfaPattern, sensor.CfaWidth),
      SampleEncoding.Packed => _Packed(data, layout),
      SampleEncoding.Packed14 => _Packed14(data, layout),
      _ => _Unpacked16(data, layout),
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
      FujiLayoutWidth = sensor.FujiLayoutWidth,
      Codec = sensor.Codec,
    };
  }

  /// <summary>Reads every header and decides the encoding.</summary>
  /// <exception cref="InvalidDataException">A header is cut short or impossible.</exception>
  /// <exception cref="NotSupportedException">The headers hold, but the samples are in an encoding not decoded here.</exception>
  private static Layout _Parse(byte[] data, int frame = 0) {
    if (data.Length < _MinimumHeader || !data.AsSpan(0, _Magic.Length).SequenceEqual(_Magic))
      throw new InvalidDataException("Not a Fujifilm RAF: the header is missing or cut short.");

    var model = System.Text.Encoding.ASCII.GetString(data, 0x1C, 0x20).TrimEnd('\0', ' ');
    var jpegOffset = _U32(data, 84);
    var metaOffset = _U32(data, 92);
    var cfaOffset = _U32(data, 100);
    var cfaLength = _U32(data, 104);
    var hasSecondFrame = jpegOffset > 120 && data.Length >= 124 && _U32(data, 120) != 0;

    var meta = _ReadMetadata(data, metaOffset, new());

    // The second frame has a metadata container of its own over the first's, and its own sensor area
    // in the offsets table's second row.
    if (frame == 1) {
      if (!hasSecondFrame || data.Length < 136)
        throw new InvalidDataException("The RAF holds only one frame.");

      meta = _ReadMetadata(data, _U32(data, 120), meta);
      cfaOffset = _U32(data, 128);
      cfaLength = _U32(data, 132);
    }

    // The sensor area: a little TIFF on newer bodies, the samples themselves on older ones.
    if (cfaOffset <= 0 || cfaOffset >= data.Length)
      throw new InvalidDataException("The RAF's sensor area lies outside the file.");

    var tiff = _ReadSensorTiff(data, cfaOffset);
    int width, height, bits;
    long dataOffset, dataLength;
    var packedFlags = -1;
    if (tiff != null) {
      width = tiff.Width;
      height = tiff.Height;
      bits = tiff.Bits;
      dataOffset = tiff.Offset;
      dataLength = tiff.ByteCount;
      packedFlags = tiff.PackedFlags;
    } else {
      width = meta.RawWidth;
      height = meta.RawHeight;
      bits = 0;
      dataOffset = cfaOffset;
      dataLength = cfaLength;
    }

    // A two-frame SuperCCD SR body with the rotated layout stores both frames side by side in a row.
    if (meta.FujiLayout == 1 && hasSecondFrame)
      width *= 2;

    if (width <= 0 || height <= 0)
      throw new InvalidDataException("The RAF does not state its sensor size.");
    if (width > _MaxDimension || height > _MaxDimension)
      throw new InvalidDataException($"The RAF states a sensor of {width}×{height}, larger than any Fujifilm sensor.");
    if (dataOffset < 0 || dataOffset >= data.Length)
      throw new InvalidDataException("The RAF's samples start outside the file.");

    // Which encoding: the same tests, in the same order, as LibRaw makes them.
    var samples = (long)width * height;
    SampleEncoding kind;
    FujiCompressedDecompressor.Header compressed = default;
    var bigEndian = false;
    if (tiff == null) {
      kind = SampleEncoding.Unpacked16;
      bigEndian = _ExifIsBigEndian(data, jpegOffset) ?? true;
    } else if (bits <= 12) {
      if (bits != 12)
        throw new NotSupportedException($"RAF samples of {bits} bits are not decoded here.");

      kind = SampleEncoding.Packed;
    } else if (bits is 14 or 16) {
      var header = data.AsSpan((int)dataOffset, (int)Math.Min(data.Length - dataOffset, FujiCompressedDecompressor.HeaderSize));
      var isCompressed = FujiCompressedDecompressor.TryReadHeader(header, out compressed);
      if (dataLength == samples * 2 && !(isCompressed && dataOffset + dataLength > data.Length)) {
        kind = SampleEncoding.Unpacked16;
        bigEndian = _ExifIsBigEndian(data, jpegOffset) ?? !tiff.LittleEndian;
      } else if (dataLength == samples * 7 / 4)
        kind = SampleEncoding.Packed14;
      else if (isCompressed) {
        kind = SampleEncoding.Compressed;
        width = compressed.Width;
        height = compressed.Height;
        bits = compressed.Bits;
      } else if (header.Length < FujiCompressedDecompressor.HeaderSize)
        throw new InvalidDataException("The RAF is cut short before its samples.");
      else if (header.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(header) == FujiCompressedDecompressor.Signature)
        throw new InvalidDataException("The RAF's compressed stream header states an impossible geometry.");
      else
        throw new NotSupportedException($"The RAF's {bits}-bit samples are neither packed, unpacked nor in Fujifilm's compression.");
    } else
      throw new NotSupportedException($"RAF samples of {bits} bits are not decoded here.");

    var sensor = _Describe(model, meta, tiff, kind, width, height, bits, compressed, frame);
    return new(kind, width, height, sensor.BitsPerSample, dataOffset, dataLength, Math.Max(0, packedFlags), bigEndian, compressed, sensor);
  }

  /// <summary>The colour filter, levels, crop and layout around the samples.</summary>
  private static CameraRawSensor _Describe(string model, Metadata meta, SensorTiff? tiff, SampleEncoding kind, int width, int height, int bits,
      FujiCompressedDecompressor.Header compressed, int frame) {
    var superCcd = meta.FujiWidthFlag && tiff == null;
    var isS2Pro = superCcd && width == 2944;

    // The picture area: the camera's own crop where it states one that fits, the S2Pro's by its size.
    int cropLeft = 0, cropTop = 0, cropWidth = width, cropHeight = height;
    if (isS2Pro) {
      (cropWidth, cropHeight) = (2880, 2144);
      cropLeft = (width - cropWidth) >> 2 << 1;
      cropTop = (height - cropHeight) >> 2 << 1;
    } else if (meta.CropWidth > 0 && meta.CropHeight > 0
               && meta.CropLeft + meta.CropWidth <= width && meta.CropTop + meta.CropHeight <= height) {
      (cropLeft, cropTop, cropWidth, cropHeight) = (meta.CropLeft, meta.CropTop, meta.CropWidth, meta.CropHeight);
    } else if (superCcd && meta.ImageWidth > 0 && meta.ImageHeight > 0) {
      var imageWidth = Math.Min(width, meta.ImageWidth >> meta.FujiLayout);
      var imageHeight = Math.Min(height, meta.ImageHeight << meta.FujiLayout);
      (cropWidth, cropHeight) = (imageWidth, imageHeight);
      cropLeft = (width - imageWidth) >> 2 << 1;
      cropTop = (height - imageHeight) >> 2 << 1;
    }

    // The colour filter, in sensor coordinates.
    byte[] pattern;
    int cellWidth, cellHeight;
    var layoutWidth = 0;
    if (meta.XTrans != null) {
      pattern = meta.XTrans;
      (cellWidth, cellHeight) = (6, 6);
    } else if (superCcd) {
      layoutWidth = cropWidth >> (meta.FujiLayout == 0 ? 1 : 0);
      if (layoutWidth <= 0)
        throw new InvalidDataException("The RAF's SuperCCD picture area is empty.");

      var (stored, storedWidth, storedHeight) = FujiSuperCcd.StoredPattern(cropWidth, cropHeight, layoutWidth, FujiSuperCcd.UprightPattern(layoutWidth));
      (cellWidth, cellHeight) = (storedWidth, storedHeight);
      pattern = new byte[cellWidth * cellHeight];
      for (var y = 0; y < cellHeight; ++y)
        for (var x = 0; x < cellWidth; ++x)
          pattern[y * cellWidth + x] = stored[_Mod(y - cropTop, cellHeight) * cellWidth + _Mod(x - cropLeft, cellWidth)];
    } else {
      // Bayer bodies are R G / G B, except the few whose sensor LibRaw knows by its width as B G / G R.
      var bggr = width is 2944 or 3664 || (width == 3328 && meta.CropLeft == 8);
      pattern = bggr ? [2, 1, 1, 0] : [0, 1, 1, 2];
      (cellWidth, cellHeight) = (2, 2);
    }

    if (kind == SampleEncoding.Compressed && compressed.XTrans != (cellWidth == 6))
      throw new InvalidDataException("The RAF's compressed stream and its colour filter disagree.");

    // Bits and white level: what the stream states, with LibRaw's level for the older 14-bit bodies.
    if (bits == 0)
      bits = isS2Pro ? 12 : 14;

    var white = (1 << bits) - 1;
    if (!isS2Pro && kind != SampleEncoding.Packed && !model.StartsWith("X-", StringComparison.Ordinal) && cellWidth != 6 && bits == 14)
      white = frame == 1 ? 0x2F00 : 0x3E00;

    var black = _BlackLevels(meta, tiff, pattern, cellWidth, cellHeight);
    var balance = meta.WhiteBalance ?? tiff?.WhiteBalance;
    if (balance != null && _NeedsBalanceCorrection(model)) {
      balance[0] *= (float)(10.0 / 17.0 / 0.652941);
      balance[2] *= (float)(2.0 / 3.0 / (3.0 / 4.0 + 1.0 / 300.0));
    }

    var codec = kind switch {
      SampleEncoding.Compressed => compressed.Lossless ? "Fujifilm compressed (lossless)" : "Fujifilm compressed (lossy)",
      SampleEncoding.Packed => "Fujifilm packed 12-bit",
      SampleEncoding.Packed14 => "Fujifilm packed 14-bit",
      _ => superCcd ? "Fujifilm SuperCCD uncompressed" : "Fujifilm uncompressed 16-bit",
    };

    return new() {
      Width = width,
      Height = height,
      BitsPerSample = bits,
      CfaWidth = cellWidth,
      CfaHeight = cellHeight,
      CfaPattern = pattern,
      BlackLevels = black,
      WhiteLevel = white,
      WhiteBalance = balance,
      CropLeft = cropLeft,
      CropTop = cropTop,
      CropWidth = cropWidth,
      CropHeight = cropHeight,
      FujiLayoutWidth = layoutWidth,
      Codec = codec,
    };
  }

  /// <summary>The older bodies whose stated balance LibRaw scales before use.</summary>
  private static bool _NeedsBalanceCorrection(string model)
    => model.Contains("S2Pro", StringComparison.Ordinal) || model.Contains("S20Pro", StringComparison.Ordinal)
       || model.Contains("F700", StringComparison.Ordinal) || model.Contains("S5000", StringComparison.Ordinal)
       || model.Contains("S7000", StringComparison.Ordinal);

  /// <summary>The black level over the filter cell: 0xF00A per position, else 0x4000 per colour, else none.</summary>
  private static int[] _BlackLevels(Metadata meta, SensorTiff? tiff, byte[] pattern, int cellWidth, int cellHeight) {
    var cell = cellWidth * cellHeight;
    if (tiff?.Black is { Length: > 0 } stated) {
      if (stated.Length == cell)
        return stated;

      long sum = 0;
      foreach (var value in stated)
        sum += value;

      return [(int)(sum / stated.Length)];
    }

    if (meta.BlackRgb is { } rgb) {
      var levels = new int[cell];
      for (var i = 0; i < cell; ++i)
        levels[i] = rgb[Math.Clamp((int)pattern[i], 0, 2)];

      return levels;
    }

    return [0];
  }

  // ---------------------------------------------------------------------------------------------
  // The metadata container
  // ---------------------------------------------------------------------------------------------

  private sealed class Metadata {
    public int RawWidth;
    public int RawHeight;
    public int CropLeft;
    public int CropTop;
    public int CropWidth;
    public int CropHeight;
    public int ImageWidth;
    public int ImageHeight;
    public int FujiLayout;
    public bool FujiWidthFlag;
    public byte[]? XTrans;
    public float[]? WhiteBalance;
    public int[]? BlackRgb;
  }

  /// <summary>The tagged, big-endian metadata container.</summary>
  private static Metadata _ReadMetadata(byte[] data, long offset, Metadata meta) {
    if (offset <= 0 || offset + 4 > data.Length)
      throw new InvalidDataException("The RAF's metadata lies outside the file.");

    var entries = _U32(data, (int)offset);
    if (entries > 255)
      throw new InvalidDataException("The RAF's metadata states more entries than it can hold.");

    var position = offset + 4;
    var hasFullSize = false;
    for (var i = 0; i < entries; ++i) {
      if (position + 4 > data.Length)
        throw new InvalidDataException("The RAF's metadata is cut short.");

      var tag = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)position));
      var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)position + 2));
      var at = (int)position + 4;
      if (at + length > data.Length)
        throw new InvalidDataException("The RAF's metadata is cut short.");

      var value = data.AsSpan(at, length);
      ushort U16(int index) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + index * 2));
      switch (tag) {
        case 0x100 when length >= 4:
          (meta.RawHeight, meta.RawWidth) = (U16(0), U16(1));
          hasFullSize = true;
          break;
        case 0x110 when length >= 4 && hasFullSize:
          (meta.CropTop, meta.CropLeft) = (U16(0), U16(1));
          break;
        case 0x111 when length >= 4 && hasFullSize:
          (meta.CropHeight, meta.CropWidth) = (U16(0), U16(1));
          break;
        case 0x121 when length >= 4:
          meta.ImageHeight = U16(0);
          meta.ImageWidth = U16(1) == 4284 ? 4287 : U16(1);
          break;
        case 0x130 when length >= 2:
          meta.FujiLayout = value[0] >> 7;
          meta.FujiWidthFlag = (value[1] & 8) == 0;
          break;
        case 0x131 when length >= 36: {
          // Stored back to front: the first byte is the cell's last position.
          var pattern = new byte[36];
          for (var c = 0; c < 36; ++c)
            pattern[35 - c] = (byte)Math.Min((int)value[c], 2);

          meta.XTrans = pattern;
          break;
        }
        case 0x2FF0 when length >= 8: {
          // G R G B, averaged with the second set where there are two.
          float g = U16(0), r = U16(1), b = U16(3);
          if (length >= 16) {
            g = (int)(g + U16(4)) / 2;
            r = (int)(r + U16(5)) / 2;
            b = (int)(b + U16(7)) / 2;
          }

          meta.WhiteBalance = [r, g, b];
          break;
        }
        case 0x4000 when length is 8 or 16: {
          int g = U16(0), r = U16(1), g2 = U16(2), b = U16(3);
          if (length == 16) {
            g = (g + U16(4)) / 2;
            r = (r + U16(5)) / 2;
            g2 = (g2 + U16(6)) / 2;
            b = (b + U16(7)) / 2;
          }

          meta.BlackRgb = [r, (g + g2) / 2, b];
          break;
        }
      }

      position = at + length;
    }

    return meta;
  }

  // ---------------------------------------------------------------------------------------------
  // The TIFF at the start of the sensor area
  // ---------------------------------------------------------------------------------------------

  private sealed class SensorTiff {
    public bool LittleEndian;
    public int Width;
    public int Height;
    public int Bits;
    public long Offset;
    public long ByteCount;
    public int PackedFlags = -1;
    public int[]? Black;
    public float[]? WhiteBalance;
  }

  /// <summary>The 0xF000 directory of the sensor area's TIFF, or null where the area holds no TIFF.</summary>
  private static SensorTiff? _ReadSensorTiff(byte[] data, long baseOffset) {
    if (baseOffset + 8 > data.Length)
      return null;

    var span = data.AsSpan((int)baseOffset);
    bool little;
    if (span[0] == 'I' && span[1] == 'I' && span[2] == 42 && span[3] == 0)
      little = true;
    else if (span[0] == 'M' && span[1] == 'M' && span[2] == 0 && span[3] == 42)
      little = false;
    else
      return null;

    uint U32(long at) {
      if (at < 0 || at + 4 > data.Length)
        throw new InvalidDataException("The RAF's sensor directory is cut short.");

      return little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at));
    }

    ushort U16(long at) {
      if (at < 0 || at + 2 > data.Length)
        throw new InvalidDataException("The RAF's sensor directory is cut short.");

      return little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)at));
    }

    var result = new SensorTiff { LittleEndian = little };
    var found = false;

    void Directory(long at, int depth) {
      var count = U16(at);
      if (count > 512)
        throw new InvalidDataException("The RAF's sensor directory states more entries than it can hold.");

      for (var i = 0; i < count; ++i) {
        var entry = at + 2 + 12L * i;
        var tag = U16(entry);
        var type = U16(entry + 2);
        var n = U32(entry + 4);
        var size = type switch { 3 or 8 => 2, 4 or 9 or 13 => 4, 5 or 10 or 12 => 8, _ => 1 };
        var valueAt = (long)n * size <= 4 ? entry + 8 : baseOffset + U32(entry + 8);
        long Int(int index) => size == 2 ? U16(valueAt + index * 2L) : U32(valueAt + index * 4L);

        switch (tag) {
          case 0xF000 when depth == 0:
            found = true;
            Directory(baseOffset + U32(entry + 8), 1);
            break;
          case 0xF001 when depth == 1: result.Width = (int)Math.Min(Int(0), int.MaxValue); break;
          case 0xF002 when depth == 1: result.Height = (int)Math.Min(Int(0), int.MaxValue); break;
          case 0xF003 when depth == 1: result.Bits = (int)Math.Min(Int(0), 64); break;
          case 0xF006 when depth == 1 && result.Bits <= 12: result.PackedFlags = Int(0) != 0 ? 24 : 80; break;
          case 0xF007 when depth == 1: result.Offset = baseOffset + Int(0); break;
          case 0xF008 when depth == 1: result.ByteCount = Int(0); break;
          case 0xF00A when depth == 1 && n is > 0 and <= 64 && size == 4: {
            var black = new int[n];
            for (var k = 0; k < n; ++k)
              black[k] = (int)Math.Min(Int(k), 65535);

            result.Black = black;
            break;
          }
          case 0xF00E when depth == 1 && n >= 3 && size == 4:
            // G R B.
            result.WhiteBalance = [Int(1), Int(0), Int(2)];
            break;
        }
      }
    }

    Directory(baseOffset + U32(baseOffset + 4), 0);
    return found ? result : throw new InvalidDataException("The RAF's sensor TIFF has no Fujifilm raw directory.");
  }

  /// <summary>The byte order of the preview's Exif header, which LibRaw is left reading 16-bit samples in.</summary>
  private static bool? _ExifIsBigEndian(byte[] data, long jpegOffset) {
    var at = jpegOffset + 12;
    if (jpegOffset <= 0 || at + 2 > data.Length)
      return null;

    return (data[at], data[at + 1]) switch {
      ((byte)'M', (byte)'M') => true,
      ((byte)'I', (byte)'I') => false,
      _ => null,
    };
  }

  // ---------------------------------------------------------------------------------------------
  // The uncompressed encodings
  // ---------------------------------------------------------------------------------------------

  /// <summary>
  /// Packed samples, as LibRaw's <c>packed_load_raw</c>: groups of 8, or with 0xF006 of 24 bits, read
  /// little-endian and consumed from the top, a row padded to whole bits; with flag 64 each pair swapped.
  /// </summary>
  private static ushort[] _Packed(byte[] data, Layout layout) {
    int width = layout.Width, height = layout.Height, bits = layout.Bits, flags = layout.PackedFlags;
    var rowBytes = width * bits / 8;
    rowBytes += rowBytes & (flags >> 7);
    var rowPadding = rowBytes * 8 - width * bits;
    var bite = 8 + (flags & 24);
    var swap = (flags >> 6) & 1;
    if (swap != 0 && (width & 1) != 0)
      throw new InvalidDataException("Packed RAF rows with swapped pairs need an even width.");

    var needed = (long)rowBytes * height;
    if (layout.DataOffset + needed > data.Length)
      throw new InvalidDataException("The RAF's packed samples run past the end of the file.");

    var raw = new ushort[width * height];
    var position = layout.DataOffset;
    ulong buffer = 0;
    var available = 0;
    for (var row = 0; row < height; ++row) {
      var output = row * width;
      for (var col = 0; col < width; ++col) {
        for (available -= bits; available < 0; available += bite) {
          buffer <<= bite;
          for (var i = 0; i < bite; i += 8) {
            if (position >= data.Length)
              throw new InvalidDataException("The RAF's packed samples run past the end of the file.");

            buffer |= (ulong)data[position++] << i;
          }
        }

        raw[output + (col ^ swap)] = (ushort)((buffer << (64 - bits - available)) >> (64 - bits));
      }

      available -= rowPadding;
    }

    return raw;
  }

  /// <summary>14-bit samples, four to seven bytes, as LibRaw's <c>fuji_14bit_load_raw</c>.</summary>
  private static ushort[] _Packed14(byte[] data, Layout layout) {
    int width = layout.Width, height = layout.Height;
    var lineLength = width * 7 / 4;
    if (layout.DataOffset + (long)lineLength * height > data.Length)
      throw new InvalidDataException("The RAF's packed samples run past the end of the file.");

    var raw = new ushort[width * height];
    var line = new byte[lineLength];
    for (var row = 0; row < height; ++row) {
      Array.Copy(data, layout.DataOffset + (long)row * lineLength, line, 0, lineLength);
      var output = raw.AsSpan(row * width, width);
      if (lineLength % 28 != 0) {
        for (var i = 0; i + 4 <= lineLength; i += 4)
          BinaryPrimitives.WriteUInt32BigEndian(line.AsSpan(i), BinaryPrimitives.ReadUInt32LittleEndian(line.AsSpan(i)));

        for (int source = 0, target = 0; target < width - 3 && source < lineLength - 6; source += 7, target += 4) {
          var s = line.AsSpan(source, 7);
          output[target] = (ushort)((s[0] << 6) | (s[1] >> 2));
          output[target + 1] = (ushort)(((s[1] & 0x3) << 12) | (s[2] << 4) | (s[3] >> 4));
          output[target + 2] = (ushort)(((s[3] & 0xF) << 10) | (s[4] << 2) | (s[5] >> 6));
          output[target + 3] = (ushort)(((s[5] & 0x3F) << 8) | s[6]);
        }
      } else {
        for (int source = 0, target = 0; target < width - 15 && source < lineLength - 27; source += 28, target += 16)
          _Unpack28(line.AsSpan(source, 28), output.Slice(target, 16));
      }
    }

    return raw;
  }

  /// <summary>Sixteen 14-bit samples from 28 bytes stored as seven 32-bit little-endian words.</summary>
  private static void _Unpack28(ReadOnlySpan<byte> s, Span<ushort> d) {
    d[0] = (ushort)((s[3] << 6) | (s[2] >> 2));
    d[1] = (ushort)(((s[2] & 0x3) << 12) | (s[1] << 4) | (s[0] >> 4));
    d[2] = (ushort)(((s[0] & 0xF) << 10) | (s[7] << 2) | (s[6] >> 6));
    d[3] = (ushort)(((s[6] & 0x3F) << 8) | s[5]);
    d[4] = (ushort)((s[4] << 6) | (s[11] >> 2));
    d[5] = (ushort)(((s[11] & 0x3) << 12) | (s[10] << 4) | (s[9] >> 4));
    d[6] = (ushort)(((s[9] & 0xF) << 10) | (s[8] << 2) | (s[15] >> 6));
    d[7] = (ushort)(((s[15] & 0x3F) << 8) | s[14]);
    d[8] = (ushort)((s[13] << 6) | (s[12] >> 2));
    d[9] = (ushort)(((s[12] & 0x3) << 12) | (s[19] << 4) | (s[18] >> 4));
    d[10] = (ushort)(((s[18] & 0xF) << 10) | (s[17] << 2) | (s[16] >> 6));
    d[11] = (ushort)(((s[16] & 0x3F) << 8) | s[23]);
    d[12] = (ushort)((s[22] << 6) | (s[21] >> 2));
    d[13] = (ushort)(((s[21] & 0x3) << 12) | (s[20] << 4) | (s[27] >> 4));
    d[14] = (ushort)(((s[27] & 0xF) << 10) | (s[26] << 2) | (s[25] >> 6));
    d[15] = (ushort)(((s[25] & 0x3F) << 8) | s[24]);
  }

  /// <summary>Two bytes a sample in the stated byte order, as LibRaw's <c>unpacked_load_raw</c>.</summary>
  private static ushort[] _Unpacked16(byte[] data, Layout layout) {
    var count = (long)layout.Width * layout.Height;
    if (layout.DataOffset + count * 2 > data.Length)
      throw new InvalidDataException("The RAF's samples run past the end of the file.");

    var raw = new ushort[count];
    var source = data.AsSpan((int)layout.DataOffset, (int)(count * 2));
    for (var i = 0; i < raw.Length; ++i)
      raw[i] = layout.BigEndian
        ? BinaryPrimitives.ReadUInt16BigEndian(source[(i * 2)..])
        : BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);

    return raw;
  }

  private static long _U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));

  private static int _Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;
}
