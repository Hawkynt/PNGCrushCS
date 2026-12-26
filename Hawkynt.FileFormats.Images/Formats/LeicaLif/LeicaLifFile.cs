using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.LeicaLif;

/// <summary>A Leica LAS X image file: LIF (an XML tree of elements plus their memory blocks) or LOF (one element).</summary>
/// <remarks>
/// <para>
/// Every image element is a stack of planes, one per combination of the axes other than X and Y
/// (Z, T, wavelength, mosaic tile, ...), the first listed axis varying fastest; a line scan without Y
/// takes its rows from the first axis after X. A plane is one page
/// per channel, unless the channels are exactly a red, a green and a blue one, which make one colour
/// page. Samples are addressed through the channels' and dimensions' byte increments, so planar,
/// interleaved and padded layouts all read alike.
/// </para>
/// <para>
/// 8-bit samples come out as Gray8, 9 to 16-bit ones as Gray16 with the stored value kept (a 12-bit
/// camera's 4095 stays 4095), wider integers and floats as GrayF32 with their values kept; RGB
/// triples as Rgb24 or Rgb48.
/// </para>
/// </remarks>
[FormatMimeType("image/x-leica-lif")]
public sealed class LeicaLifFile :
  IImageFormatReader<LeicaLifFile>, IImageToRawImage<LeicaLifFile>,
  IImageFromRawImage<LeicaLifFile>, IImageFormatWriter<LeicaLifFile>,
  IImageInfoReader<LeicaLifFile>, IMultiImageFileFormat<LeicaLifFile> {

  static string IImageFormatMetadata<LeicaLifFile>.PrimaryExtension => ".lif";
  static string[] IImageFormatMetadata<LeicaLifFile>.FileExtensions => [".lif", ".lof"];
  static FormatCapability IImageFormatMetadata<LeicaLifFile>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<LeicaLifFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => LeicaLifReader.HasSignature(header) ? true : null;

  static LeicaLifFile IImageFormatReader<LeicaLifFile>.FromSpan(ReadOnlySpan<byte> data) => LeicaLifReader.FromSpan(data);
  static byte[] IImageFormatWriter<LeicaLifFile>.ToBytes(LeicaLifFile file) => LeicaLifWriter.ToBytes(file);

  /// <summary>The XML header's version: 1 (32-bit memory block sizes) or 2 (64-bit).</summary>
  public int Version { get; init; } = 2;

  /// <summary>Whether this is a LOF single-object file rather than a LIF container.</summary>
  public bool IsObjectFile { get; init; }

  /// <summary>The XML header as read, kept for its metadata.</summary>
  public string Header { get; init; } = string.Empty;

  /// <summary>The image elements in document order.</summary>
  public IReadOnlyList<LeicaLifImage> Images { get; init; } = [];

  public int Width => this.Images.Count > 0 ? this.Images[0].Width : 0;
  public int Height => this.Images.Count > 0 ? this.Images[0].Height : 0;

  /// <summary>Reads header-level facts; the XML header comes first, but its memory blocks are checked too, so this needs the whole file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = LeicaLifReader.FromSpan(header);
      var first = file.Images[0];
      var bits = 0;
      foreach (var channel in first.Channels)
        bits += channel.SampleSize * 8;
      return new(first.Width, first.Height, bits, first.IsRgb ? "RGB" : $"{first.Channels.Count} channel(s)", "none", ImageCount(file));
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(LeicaLifFile file) {
    ArgumentNullException.ThrowIfNull(file);
    long count = 0;
    foreach (var image in file.Images)
      count += image.Pages;
    return (int)Math.Min(count, int.MaxValue);
  }

  public static RawImage ToRawImage(LeicaLifFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(LeicaLifFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    long remaining = index;
    foreach (var image in file.Images) {
      if (remaining >= 0 && remaining < image.Pages) {
        if (image.IsRgb)
          return ToRawImage(image, remaining, -1);
        var channels = image.Channels.Count;
        return ToRawImage(image, remaining / channels, (int)(remaining % channels));
      }

      remaining -= image.Pages;
    }

    throw new ArgumentOutOfRangeException(nameof(index), index, $"Leica LIF file has {ImageCount(file)} pages.");
  }

  /// <summary>Converts one plane of one image; <paramref name="channel"/> picks a channel, or -1 for the RGB triple.</summary>
  public static RawImage ToRawImage(LeicaLifImage image, long plane, int channel) {
    ArgumentNullException.ThrowIfNull(image);
    if (plane < 0 || plane >= image.Planes)
      throw new ArgumentOutOfRangeException(nameof(plane), plane, $"Leica LIF image has {image.Planes} planes.");
    if (channel < -1 || channel >= image.Channels.Count || channel == -1 && !image.IsRgb)
      throw new ArgumentOutOfRangeException(nameof(channel), channel, "Leica LIF channel out of range.");

    // The plane's byte offset: its index spelled out in the outer axes, first axis fastest.
    long origin = 0, rest = plane;
    foreach (var dimension in image.OuterDimensions) {
      origin += rest % dimension.Count * dimension.BytesInc;
      rest /= dimension.Count;
    }

    var width = image.Width;
    var height = image.Height;
    var xStep = image.Dimension(1)?.BytesInc ?? 0;
    var yStep = image.RowDimension?.BytesInc ?? 0;
    var memory = image.Memory.AsSpan();

    if (channel == -1) {
      var offsets = new long[3];
      foreach (var c in image.Channels)
        offsets[c.ChannelTag - 1] = c.BytesInc;
      var wide = image.Channels[0].SampleSize > 1;
      if (image.Channels[0].DataType != 0 || image.Channels[0].SampleSize > 2)
        throw new NotSupportedException("Leica LIF RGB images wider than 16 bits per sample are not supported.");

      var output = new byte[checked(width * height * (wide ? 6 : 3))];
      var at = 0;
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var pixel = origin + y * yStep + x * xStep;
          for (var c = 0; c < 3; ++c) {
            var source = (int)(pixel + offsets[c]);
            if (wide) {
              BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(at), BinaryPrimitives.ReadUInt16LittleEndian(memory[source..]));
              at += 2;
            } else
              output[at++] = memory[source];
          }
        }

      return new() { Width = width, Height = height, Format = wide ? PixelFormat.Rgb48 : PixelFormat.Rgb24, PixelData = output };
    }

    var description = image.Channels[channel];
    var start = origin + description.BytesInc;
    var size = description.SampleSize;
    if (description.DataType == 0 && size <= 2) {
      var output = new byte[checked(width * height * size)];
      var at = 0;
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var source = (int)(start + y * yStep + x * xStep);
          if (size == 1)
            output[at++] = memory[source];
          else {
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(at), BinaryPrimitives.ReadUInt16LittleEndian(memory[source..]));
            at += 2;
          }
        }

      return new() { Width = width, Height = height, Format = size == 1 ? PixelFormat.Gray8 : PixelFormat.Gray16, PixelData = output };
    }

    var values = new byte[checked(width * height * 4)];
    var index = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var sample = memory.Slice((int)(start + y * yStep + x * xStep), size);
        var value = (description.DataType, size) switch {
          (1, 4) => BinaryPrimitives.ReadSingleLittleEndian(sample),
          (1, _) => (float)BinaryPrimitives.ReadDoubleLittleEndian(sample),
          (_, 4) => BinaryPrimitives.ReadUInt32LittleEndian(sample),
          _ => (float)BinaryPrimitives.ReadUInt64LittleEndian(sample),
        };
        BinaryPrimitives.WriteSingleLittleEndian(values.AsSpan(index), value);
        index += 4;
      }

    return new() { Width = width, Height = height, Format = PixelFormat.GrayF32, PixelData = values };
  }

  /// <summary>Writes a picture as a LIF with one image element.</summary>
  /// <remarks>
  /// Gray8, Gray16 and GrayF32 become one channel, Rgb24 and Rgb48 a red, green and blue channel
  /// stored interleaved; every other format is converted to the nearest of these (alpha is not stored).
  /// </remarks>
  public static LeicaLifFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var format = image.Format switch {
      PixelFormat.Gray8 => PixelFormat.Gray8,
      PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha32 => PixelFormat.Gray16,
      PixelFormat.GrayF32 or PixelFormat.GrayF16 or PixelFormat.GrayAlphaF32 or PixelFormat.GrayAlphaF16 => PixelFormat.GrayF32,
      PixelFormat.Rgb48 or PixelFormat.Rgba64 => PixelFormat.Rgb48,
      _ => PixelFormat.Rgb24,
    };
    var source = image.EnsureFormat(format);
    var pixels = checked(image.Width * image.Height);

    var (resolution, type, size, count) = format switch {
      PixelFormat.Gray8 => (8, 0, 1, 1),
      PixelFormat.Gray16 => (16, 0, 2, 1),
      PixelFormat.GrayF32 => (32, 1, 4, 1),
      PixelFormat.Rgb48 => (16, 0, 2, 3),
      _ => (8, 0, 1, 3),
    };

    var memory = source.PixelData.AsSpan(0, pixels * size * count).ToArray();
    if (size == 2)
      for (var i = 0; i < memory.Length; i += 2)
        (memory[i], memory[i + 1]) = (memory[i + 1], memory[i]);

    // Colour is stored blue, green, red with the channels listed in that order (tags 3, 2, 1), the
    // order of LAS X's RGB images that liffile undoes and Bio-Formats assumes.
    if (count == 3)
      for (var i = 0; i < memory.Length; i += 3 * size)
        for (var b = 0; b < size; ++b)
          (memory[i + b], memory[i + 2 * size + b]) = (memory[i + 2 * size + b], memory[i + b]);

    var channels = new List<LeicaLifChannel>();
    for (var c = 0; c < count; ++c)
      channels.Add(new(type, resolution, c * size, count == 1 ? 0 : 3 - c, count == 1 ? "Gray" : c switch { 0 => "Blue", 1 => "Green", _ => "Red" }));

    var pixel = (long)size * count;
    LeicaLifDimension[] dimensions = [
      new(1, image.Width, pixel, 0, 0, "m"),
      new(2, image.Height, pixel * image.Width, 0, 0, "m"),
    ];

    return new() {
      Images = [new() { Name = "Image", Path = "Image", Channels = channels, Dimensions = dimensions, MemoryBlockId = "MemBlock_1", Memory = memory }],
    };
  }
}
