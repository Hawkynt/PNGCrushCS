using System;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.MinoltaRd175;

/// <summary>A Minolta RD-175 raw capture (<c>.mdc</c>), identified by its exact byte count.</summary>
/// <remarks>
/// The RD-175 split the image over three CCDs behind a beam splitter: two for green and one behind a
/// red/blue stripe filter. Its files hold the three sensors' 768-sample rows interleaved in boxes of
/// 82, which the reader reassembles, as LibRaw does, into one 1534x986 green-red/blue-green mosaic of
/// 9-bit values. The file has no signature, so only its exact length identifies it. Read-only. See SPEC.md.
/// </remarks>
[FormatDetectionPriority(1000)]
[FormatMimeType("image/x-minolta-mdc")]
public readonly record struct MinoltaRd175File :
  IImageFormatReader<MinoltaRd175File>, IImageToRawImage<MinoltaRd175File>, IImageInfoReader<MinoltaRd175File> {

  /// <summary>The only length an RD-175 file has (LibRaw's size table).</summary>
  public const int FileSize = 1138688;

  /// <summary>Where the first sensor row starts.</summary>
  public const int DataOffset = 513;

  /// <summary>Mosaic width.</summary>
  public const int SensorWidth = 1534;

  /// <summary>Mosaic height.</summary>
  public const int SensorHeight = 986;

  /// <summary>Stored rows of 768 samples.</summary>
  private const int _STORED_ROWS = 1481;

  private const int _STORED_WIDTH = 768;

  static string IImageFormatMetadata<MinoltaRd175File>.PrimaryExtension => ".mdc";
  static string[] IImageFormatMetadata<MinoltaRd175File>.FileExtensions => [".mdc"];
  static MinoltaRd175File IImageFormatReader<MinoltaRd175File>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);

  /// <summary>The reassembled mosaic: 1534x986, GRBG, 9-bit (the stored 8-bit values doubled).</summary>
  public CameraRawSensor Sensor { get; init; }

  /// <summary>The 513 bytes before the sensor rows, kept verbatim; their meaning is not known.</summary>
  public byte[] Header { get; init; }

  public int Width => SensorWidth;

  public int Height => SensorHeight;

  private static bool _Identify(ReadOnlySpan<byte> data) {
    if (data.Length != FileSize)
      return false;

    // A JPEG, PNG or BMP that happens to have this length is not a capture.
    return !data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) && !data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) && !data.StartsWith("BM"u8);
  }

  /// <summary>Only a complete file of the RD-175's length is recognised.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Identify(header) ? true : null;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _Identify(header) ? new(SensorWidth, SensorHeight, 24, "RGB (Bayer)", "Minolta RD-175 three-CCD") : null;

  /// <summary>Reassembles the mosaic exactly as LibRaw's <c>minolta_rd175_load_raw</c>, without scaling or demosaicing.</summary>
  public static MinoltaRd175File FromSpan(ReadOnlySpan<byte> data) {
    if (!_Identify(data))
      throw new InvalidDataException($"Not a Minolta RD-175 file: its length must be exactly {FileSize} bytes, not {data.Length}.");

    var raw = new ushort[SensorWidth * SensorHeight];
    for (var storedRow = 0; storedRow < _STORED_ROWS; ++storedRow) {
      var pixel = data.Slice(DataOffset + storedRow * _STORED_WIDTH, _STORED_WIDTH);
      var box = storedRow / 82;
      var row = storedRow % 82 * 12 + (box < 12 ? box | 1 : (box - 12) * 2);
      switch (storedRow) {
        case 1477:
        case 1479:
          continue;
        case 1476:
          row = 984;
          break;
        case 1480:
          row = 985;
          break;
        case 1478:
          row = 985;
          box = 1;
          break;
      }

      if (box < 12 && (box & 1) != 0) {
        // The red/blue CCD: its samples sit on alternate rows, and the columns between them are
        // the sum of their neighbours, which is the same scale as a doubled sample.
        for (var column = 0; column < SensorWidth - 1; ++column, row ^= 1)
          if (column != 1)
            raw[row * SensorWidth + column] = (ushort)(((column + 1) & 2) != 0
              ? pixel[column / 2 - 1] + pixel[column / 2 + 1]
              : pixel[column / 2] << 1);

        raw[row * SensorWidth + 1] = (ushort)(pixel[1] << 1);
        raw[row * SensorWidth + SensorWidth - 1] = (ushort)(pixel[765] << 1);
      } else
        for (var column = row & 1; column < SensorWidth; column += 2)
          raw[row * SensorWidth + column] = (ushort)(pixel[column / 2] << 1);
    }

    return new() {
      Header = data[..DataOffset].ToArray(),
      Sensor = new() {
        Width = SensorWidth,
        Height = SensorHeight,
        Samples = raw,
        BitsPerSample = 9,
        CfaWidth = 2,
        CfaHeight = 2,
        CfaPattern = [1, 0, 2, 1],
        WhiteLevel = 0xFF << 1,
        Codec = "Minolta RD-175 three-CCD",
      },
    };
  }

  /// <summary>Develops the mosaic with the shared raw renderer.</summary>
  public static RawImage ToRawImage(MinoltaRd175File file) {
    var (width, height, rgb) = SensorRenderer.Render(file.Sensor);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }
}
