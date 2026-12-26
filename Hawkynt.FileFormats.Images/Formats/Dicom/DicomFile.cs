using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dicom;

/// <summary>A DICOM image (PS3.10 file, PS3.3 Image Pixel module): every frame, decoded to native pixel data.</summary>
/// <remarks>
/// <para>
/// <see cref="PixelData"/> always holds the frames uncompressed, whatever transfer syntax the file
/// used: little-endian, colour-by-pixel, full resolution, each sample in <see cref="BitsAllocated"/>
/// bits (one bit a pixel stays packed), frame after frame. Stored values are kept exactly — bits above
/// <see cref="BitsStored"/> included — and <see cref="GetFrameSamples"/> gives them as numbers.
/// </para>
/// <para>
/// Decoding a JPEG or JPEG 2000 frame can change the colour space: a YCbCr DCT frame or a frame with
/// the JPEG 2000 component transform comes out RGB, and <see cref="PhotometricInterpretation"/> then
/// says <see cref="DicomPhotometricInterpretation.Rgb"/>. Native 4:2:2 YCbCr is upsampled.
/// </para>
/// <para>
/// <see cref="ToRawImage(DicomFile)"/> maps the stored range linearly onto the output range — signed
/// values offset, MONOCHROME1 inverted, YCbCr converted, palettes applied — and applies neither the
/// modality LUT (rescale) nor the VOI window, which stay available as properties.
/// </para>
/// </remarks>
[FormatMagicBytes([0x44, 0x49, 0x43, 0x4D], offset: 128)]
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView)]
public readonly record struct DicomFile : IImageFormatReader<DicomFile>, IImageToRawImage<DicomFile>, IImageFromRawImage<DicomFile>, IImageFormatWriter<DicomFile>, IMultiImageFileFormat<DicomFile> {

  static string IImageFormatMetadata<DicomFile>.PrimaryExtension => ".dcm";
  static string[] IImageFormatMetadata<DicomFile>.FileExtensions => [".dcm", ".dicom", ".acr", ".dic", ".dc3"];
  static DicomFile IImageFormatReader<DicomFile>.FromSpan(ReadOnlySpan<byte> data) => DicomReader.FromSpan(data);
  static byte[] IImageFormatWriter<DicomFile>.ToBytes(DicomFile file) => DicomWriter.ToBytes(file);

  /// <summary>Image width in pixels (Columns).</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels (Rows).</summary>
  public int Height { get; init; }

  /// <summary>Bits allocated per sample: 1, 8, 16 or 32.</summary>
  public int BitsAllocated { get; init; }

  /// <summary>Bits stored per sample (may be less than BitsAllocated).</summary>
  public int BitsStored { get; init; }

  /// <summary>Number of samples per pixel (1 for grey and palette, 3 for colour).</summary>
  public int SamplesPerPixel { get; init; }

  /// <summary>Photometric interpretation of <see cref="PixelData"/>.</summary>
  public DicomPhotometricInterpretation PhotometricInterpretation { get; init; }

  /// <summary>Every frame, native: little-endian, colour-by-pixel, frame after frame.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Window center for display mapping (first value of (0028,1050)); 0 when absent.</summary>
  public double WindowCenter { get; init; }

  /// <summary>Window width for display mapping (first value of (0028,1051)); 0 when absent.</summary>
  public double WindowWidth { get; init; }

  /// <summary>Number of frames; 0 is read as 1.</summary>
  public int NumberOfFrames { get; init; }

  /// <summary>0 for unsigned samples, 1 for two's complement.</summary>
  public int PixelRepresentation { get; init; }

  /// <summary>The transfer syntax the file was read in; the writer uses it where it can encode it, Explicit VR Little Endian otherwise.</summary>
  public DicomTransferSyntax TransferSyntax { get; init; }

  /// <summary>Rescale Slope (0028,1053), or <c>null</c> when absent.</summary>
  public double? RescaleSlope { get; init; }

  /// <summary>Rescale Intercept (0028,1052), or <c>null</c> when absent.</summary>
  public double? RescaleIntercept { get; init; }

  /// <summary>Red Palette Color LUT entries, segmented tables expanded; <c>null</c> without a palette.</summary>
  public ushort[]? RedPalette { get; init; }

  /// <summary>Green Palette Color LUT entries.</summary>
  public ushort[]? GreenPalette { get; init; }

  /// <summary>Blue Palette Color LUT entries.</summary>
  public ushort[]? BluePalette { get; init; }

  /// <summary>The first stored value the palettes map (second value of the LUT descriptor).</summary>
  public int PaletteFirstMapped { get; init; }

  /// <summary>Bits a palette entry holds: 8 or 16.</summary>
  public int PaletteBits { get; init; }

  /// <summary>The frame count, never below 1.</summary>
  public int FrameCount => Math.Max(1, NumberOfFrames);

  /// <inheritdoc />
  public static int ImageCount(DicomFile file) => file.FrameCount;

  /// <summary>The first frame.</summary>
  public static RawImage ToRawImage(DicomFile file) => ToRawImage(file, 0);

  /// <summary>
  /// The stored values of one frame as numbers, colour-by-pixel: masked to <see cref="BitsStored"/>
  /// and sign-extended when <see cref="PixelRepresentation"/> is 1. One-bit data gives 0 and 1.
  /// </summary>
  public static long[] GetFrameSamples(DicomFile file, int frame) {
    _CheckFrame(file, frame);
    var samples = file.SamplesPerPixel < 1 ? 1 : file.SamplesPerPixel;
    var count = file.Width * file.Height * samples;
    var result = new long[count];

    if (file.BitsAllocated == 1) {
      var bitBase = (long)frame * count;
      for (var i = 0; i < count; ++i) {
        var bit = bitBase + i;
        result[i] = file.PixelData[bit >> 3] >> (int)(bit & 7) & 1;
      }

      return result;
    }

    var bytesPerSample = file.BitsAllocated / 8;
    var offset = (long)frame * count * bytesPerSample;
    var bits = Math.Clamp(file.BitsStored, 1, file.BitsAllocated);
    var mask = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
    var signBit = 1u << (bits - 1);
    var signed = file.PixelRepresentation == 1;
    for (var i = 0; i < count; ++i) {
      var at = (int)(offset + (long)i * bytesPerSample);
      var raw = bytesPerSample switch {
        1 => file.PixelData[at],
        2 => BinaryPrimitives.ReadUInt16LittleEndian(file.PixelData.AsSpan(at)),
        _ => BinaryPrimitives.ReadUInt32LittleEndian(file.PixelData.AsSpan(at)),
      };
      var value = raw & mask;
      result[i] = signed && (value & signBit) != 0 ? (long)value - (1L << bits) : value;
    }

    return result;
  }

  /// <summary>One frame as a picture: grey, RGB, or indexed for a palette of up to 256 entries.</summary>
  public static RawImage ToRawImage(DicomFile file, int index) {
    _CheckFrame(file, index);
    var samples = GetFrameSamples(file, index);
    var pixels = file.Width * file.Height;

    if (file.BitsAllocated == 1) {
      var gray = new byte[pixels];
      var one = file.PhotometricInterpretation == DicomPhotometricInterpretation.Monochrome1 ? (byte)0 : (byte)255;
      for (var i = 0; i < pixels; ++i)
        gray[i] = samples[i] != 0 ? one : (byte)(255 - one);

      return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Gray8, PixelData = gray };
    }

    // Signed values are offset into the unsigned range; more than sixteen bits are cut to sixteen.
    var stored = Math.Clamp(file.BitsStored, 1, file.BitsAllocated);
    var offset = file.PixelRepresentation == 1 ? 1L << (stored - 1) : 0;
    var reduce = Math.Max(0, stored - 16);
    var bits = stored - reduce;
    var maximum = (1L << bits) - 1;
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = Math.Clamp(samples[i] + offset, 0, (1L << stored) - 1) >> reduce;

    switch (file.PhotometricInterpretation) {
      case DicomPhotometricInterpretation.PaletteColor:
        return _ApplyPalette(file, DicomFile.GetFrameSamples(file, index));

      case DicomPhotometricInterpretation.Monochrome1 or DicomPhotometricInterpretation.Monochrome2: {
        if (file.SamplesPerPixel != 1)
          throw new NotSupportedException($"A monochrome DICOM image has one sample a pixel, not {file.SamplesPerPixel}.");

        var invert = file.PhotometricInterpretation == DicomPhotometricInterpretation.Monochrome1;
        var values = new long[pixels];
        for (var i = 0; i < pixels; ++i) {
          var u = samples[i];
          values[i] = invert ? maximum - u : u;
        }

        return _Pack(file, values, bits <= 8 ? PixelFormat.Gray8 : PixelFormat.Gray16, maximum);
      }

      default: {
        if (file.SamplesPerPixel != 3)
          throw new NotSupportedException($"A colour DICOM image has three samples a pixel, not {file.SamplesPerPixel}.");

        var values = new long[pixels * 3];
        var precision = bits;
        for (var i = 0; i < pixels; ++i) {
          var (a, b, c) = ((int)samples[i * 3], (int)samples[i * 3 + 1], (int)samples[i * 3 + 2]);
          (a, b, c) = file.PhotometricInterpretation switch {
            DicomPhotometricInterpretation.YbrFull or DicomPhotometricInterpretation.YbrFull422 => DicomColor.YbrFullToRgb(a, b, c, precision),
            DicomPhotometricInterpretation.YbrPartial422 or DicomPhotometricInterpretation.YbrPartial420 => DicomColor.YbrPartialToRgb(a, b, c, precision),
            _ => (a, b, c),
          };
          values[i * 3] = a;
          values[i * 3 + 1] = b;
          values[i * 3 + 2] = c;
        }

        return _Pack(file, values, bits <= 8 ? PixelFormat.Rgb24 : PixelFormat.Rgb48, maximum);
      }
    }
  }

  /// <summary>Values 0..maximum as eight bits, or as sixteen bits big-endian scaled to the full range.</summary>
  private static RawImage _Pack(DicomFile file, long[] values, PixelFormat format, long maximum) {
    byte[] data;
    if (format is PixelFormat.Gray8 or PixelFormat.Rgb24) {
      data = new byte[values.Length];
      for (var i = 0; i < values.Length; ++i)
        data[i] = maximum == 255 ? (byte)values[i] : (byte)((values[i] * 255 + maximum / 2) / maximum);
    } else {
      data = new byte[values.Length * 2];
      for (var i = 0; i < values.Length; ++i) {
        var v = maximum == 65535 ? values[i] : (values[i] * 65535 + maximum / 2) / maximum;
        data[i * 2] = (byte)(v >> 8);
        data[i * 2 + 1] = (byte)v;
      }
    }

    return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = data };
  }

  private static RawImage _ApplyPalette(DicomFile file, long[] samples) {
    var (red, green, blue) = (file.RedPalette, file.GreenPalette, file.BluePalette);
    if (red is not { Length: > 0 } || green is not { Length: > 0 } || blue is not { Length: > 0 })
      throw new InvalidDataException("A PALETTE COLOR image has no Palette Color Lookup Tables.");

    var pixels = file.Width * file.Height;
    var first = file.PaletteFirstMapped;
    var wide = file.PaletteBits > 8;

    // A palette of up to 256 entries starting at 0 stays a palette.
    if (first == 0 && red.Length <= 256 && green.Length == red.Length && blue.Length == red.Length) {
      var palette = new byte[red.Length * 3];
      for (var i = 0; i < red.Length; ++i) {
        palette[i * 3] = wide ? (byte)(red[i] >> 8) : (byte)red[i];
        palette[i * 3 + 1] = wide ? (byte)(green[i] >> 8) : (byte)green[i];
        palette[i * 3 + 2] = wide ? (byte)(blue[i] >> 8) : (byte)blue[i];
      }

      var indices = new byte[pixels];
      for (var i = 0; i < pixels; ++i)
        indices[i] = (byte)Math.Clamp(samples[i], 0, red.Length - 1);

      return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = red.Length };
    }

    var data = new byte[pixels * (wide ? 6 : 3)];
    for (var i = 0; i < pixels; ++i) {
      var r = red[(int)Math.Clamp(samples[i] - first, 0, red.Length - 1)];
      var g = green[(int)Math.Clamp(samples[i] - first, 0, green.Length - 1)];
      var b = blue[(int)Math.Clamp(samples[i] - first, 0, blue.Length - 1)];
      if (wide) {
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 6), r);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 6 + 2), g);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 6 + 4), b);
      } else {
        data[i * 3] = (byte)r;
        data[i * 3 + 1] = (byte)g;
        data[i * 3 + 2] = (byte)b;
      }
    }

    return new() { Width = file.Width, Height = file.Height, Format = wide ? PixelFormat.Rgb48 : PixelFormat.Rgb24, PixelData = data };
  }

  private static void _CheckFrame(DicomFile file, int frame) {
    if ((uint)frame >= (uint)file.FrameCount)
      throw new ArgumentOutOfRangeException(nameof(frame), frame, $"The DICOM image has {file.FrameCount} frames.");
    if (file.Width <= 0 || file.Height <= 0 || file.PixelData == null)
      throw new ArgumentException("The DICOM image has no pixels.", nameof(file));

    var samples = Math.Max(1, file.SamplesPerPixel);
    var needed = file.BitsAllocated == 1
      ? ((long)file.Width * file.Height * samples * (frame + 1) + 7) / 8
      : (long)file.Width * file.Height * samples * (file.BitsAllocated / 8) * (frame + 1);
    if (file.BitsAllocated is not (1 or 8 or 16 or 32))
      throw new ArgumentException($"Unsupported DICOM pixel layout: BitsAllocated={file.BitsAllocated}, SamplesPerPixel={file.SamplesPerPixel}.", nameof(file));
    if (file.PixelData.Length < needed)
      throw new ArgumentException($"The pixel data holds {file.PixelData.Length} bytes; frame {frame} needs {needed}.", nameof(file));
  }

  public static DicomFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Format == PixelFormat.Indexed8 && image.Palette != null && image.PaletteCount > 0)
      return _FromIndexed(image);

    image = image.EnsureAnyFormat(PixelFormat.Rgb24, PixelFormat.Rgb48, PixelFormat.Gray16, PixelFormat.Gray8);
    var wide = image.Format is PixelFormat.Gray16 or PixelFormat.Rgb48;
    var color = image.Format is PixelFormat.Rgb24 or PixelFormat.Rgb48;
    var pixels = image.PixelData[..];

    // RawImage keeps sixteen-bit samples big-endian; DICOM native data here is little-endian.
    if (wide)
      for (var i = 0; i + 1 < pixels.Length; i += 2)
        (pixels[i], pixels[i + 1]) = (pixels[i + 1], pixels[i]);

    return new() {
      Width = image.Width,
      Height = image.Height,
      BitsAllocated = wide ? 16 : 8,
      BitsStored = wide ? 16 : 8,
      SamplesPerPixel = color ? 3 : 1,
      PhotometricInterpretation = color ? DicomPhotometricInterpretation.Rgb : DicomPhotometricInterpretation.Monochrome2,
      PixelData = pixels,
      NumberOfFrames = 1,
    };
  }

  /// <summary>An indexed picture as PALETTE COLOR with 16-bit lookup table entries (each 8-bit level times 257).</summary>
  private static DicomFile _FromIndexed(RawImage image) {
    var count = Math.Min(image.PaletteCount, 256);
    var (red, green, blue) = (new ushort[count], new ushort[count], new ushort[count]);
    for (var i = 0; i < count; ++i) {
      red[i] = (ushort)(image.Palette![i * 3] * 257);
      green[i] = (ushort)(image.Palette[i * 3 + 1] * 257);
      blue[i] = (ushort)(image.Palette[i * 3 + 2] * 257);
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      BitsAllocated = 8,
      BitsStored = 8,
      SamplesPerPixel = 1,
      PhotometricInterpretation = DicomPhotometricInterpretation.PaletteColor,
      PixelData = image.PixelData[..],
      NumberOfFrames = 1,
      RedPalette = red,
      GreenPalette = green,
      BluePalette = blue,
      PaletteBits = 16,
    };
  }
}
