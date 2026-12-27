using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.NasaRasterMetafile;

/// <summary>A NASA raster metafile (.rm): run-length coded images in 512-byte records of 16-bit opcodes.</summary>
/// <remarks>
/// Defined by NASA Langley's Raster Metafile Translator (NASA-TM-102588, 1989) and later written by Tecplot for
/// animation frames. Each image opens with a header record; its pixels are colour numbers into a table or intensities,
/// one channel after the other. Several images make several frames. See SPEC.md for the layout and for the points the
/// document leaves open, which are read here as hypotheses.
/// </remarks>
public sealed class NasaRasterMetafileFile :
  IImageFormatReader<NasaRasterMetafileFile>, IImageToRawImage<NasaRasterMetafileFile>, IImageFromRawImage<NasaRasterMetafileFile>,
  IImageFormatWriter<NasaRasterMetafileFile>, IMultiImageFileFormat<NasaRasterMetafileFile> {

  static string IImageFormatMetadata<NasaRasterMetafileFile>.PrimaryExtension => ".rm";
  static string[] IImageFormatMetadata<NasaRasterMetafileFile>.FileExtensions => [".rm"];
  static FormatCapability IImageFormatMetadata<NasaRasterMetafileFile>.Capabilities => FormatCapability.MultiImage;
  static NasaRasterMetafileFile IImageFormatReader<NasaRasterMetafileFile>.FromSpan(ReadOnlySpan<byte> data) => NasaRasterMetafileReader.FromSpan(data);
  static byte[] IImageFormatWriter<NasaRasterMetafileFile>.ToBytes(NasaRasterMetafileFile file) => NasaRasterMetafileWriter.ToBytes(file);

  /// <summary>Claims bytes that open with the header opcode and a header whose words make sense.</summary>
  static bool? IImageFormatMetadata<NasaRasterMetafileFile>.MatchesSignature(ReadOnlySpan<byte> header) => NasaRasterMetafileReader.Claims(header);

  /// <summary>The images, in the order of the file.</summary>
  public IReadOnlyList<NasaRasterImage> Images { get; init; } = [];

  /// <summary>Whether the file is big-endian rather than in the VAX's little-endian order.</summary>
  public bool IsBigEndian { get; init; }

  public static int ImageCount(NasaRasterMetafileFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Images.Count;
  }

  /// <summary>Draws the first image.</summary>
  public static RawImage ToRawImage(NasaRasterMetafileFile file) => ToRawImage(file, 0);

  /// <summary>Draws an image: through its colour table, or its intensities as grey or RGB.</summary>
  public static RawImage ToRawImage(NasaRasterMetafileFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Images.Count);

    var image = file.Images[index];
    var count = NasaRasterImage.CheckedArea(image.Width, image.Height);
    int[][] planes;
    int bits;
    if (image.IsColorTable) {
      var length = Math.Max(1, image.ColorTableLength);
      var table = image.ColorTable;
      var tables = image.IsColor ? 3 : 1;
      var numbers = image.Channels[0];
      planes = Enumerable.Range(0, tables).Select(t => numbers.Select(n => n >= 0 && n < length && t * length + n < table.Count ? table[t * length + n] : 0).ToArray()).ToArray();
      bits = image.BitsPerEntry is >= 1 and <= 16 ? image.BitsPerEntry : 8;
    } else {
      planes = image.Channels.Count >= 3 && image.IsColor ? [.. image.Channels.Take(3)] : [image.Channels[0]];
      bits = image.DataBits is >= 1 and <= 16 ? image.DataBits : 8;
    }

    var isDeep = bits > 8;
    var top = (1 << bits) - 1;
    var target = isDeep ? 65535 : 255;
    var samples = planes.Length;
    var pixels = new byte[count * samples * (isDeep ? 2 : 1)];
    for (var i = 0; i < count; ++i)
      for (var s = 0; s < samples; ++s) {
        var value = Math.Clamp(planes[s][i], 0, top);
        var scaled = bits is 8 or 16 ? value : (int)Math.Round(value * (double)target / top);
        if (isDeep)
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan((i * samples + s) * 2), (ushort)scaled);
        else
          pixels[i * samples + s] = (byte)scaled;
      }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = (samples, isDeep) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.Gray16,
        (_, false) => PixelFormat.Rgb24,
        _ => PixelFormat.Rgb48,
      },
      PixelData = pixels,
    };
  }

  /// <summary>Makes a file of one image from a picture.</summary>
  /// <remarks>
  /// An indexed picture of up to 256 colours becomes a colour table image with an 8-bit table; grey becomes one channel
  /// of 8-bit intensities, anything else three. Transparency is dropped.
  /// </remarks>
  public static NasaRasterMetafileFile FromRawImage(RawImage image) => new() { Images = [ImageOf(image)] };

  /// <summary>Makes an image of a raster metafile from a picture; see <see cref="FromRawImage"/>.</summary>
  public static NasaRasterImage ImageOf(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var count = NasaRasterImage.CheckedArea(image.Width, image.Height);

    if (image.IsIndexed && image.Palette is { } palette && image.PaletteCount is >= 1 and <= 256) {
      var indices = image.EnsureFormat(PixelFormat.Indexed8).PixelData;
      var bits = Math.Max(1, (int)Math.Ceiling(Math.Log2(image.PaletteCount)));
      var length = 1 << bits;
      var table = new int[length * 3];
      for (var i = 0; i < image.PaletteCount; ++i)
        for (var c = 0; c < 3; ++c)
          table[c * length + i] = palette[i * 3 + c];

      return new() {
        Width = image.Width, Height = image.Height, IsColorTable = true, IsColor = true, BitsPerEntry = 8, DataBits = bits,
        ColorTable = table, Channels = [indices[..count].Select(static b => (int)b).ToArray()],
      };
    }

    var isGrey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32 or PixelFormat.Gray10;
    var samples = isGrey ? 1 : 3;
    var data = image.EnsureFormat(isGrey ? PixelFormat.Gray8 : PixelFormat.Rgb24).PixelData;
    return new() {
      Width = image.Width, Height = image.Height, IsColor = !isGrey, DataBits = 8, Background = new int[samples],
      Channels = Enumerable.Range(0, samples).Select(s => Enumerable.Range(0, count).Select(i => (int)data[i * samples + s]).ToArray()).ToArray(),
    };
  }
}
