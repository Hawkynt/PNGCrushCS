using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Nd2;

/// <summary>A Nikon NIS-Elements ND2 file (version 3): chunks located through a chunk map, one chunk per frame.</summary>
/// <remarks>
/// <para>
/// A frame holds every channel of one acquisition point (time, stage position, Z, ...), its samples
/// interleaved as height × width × components. Each frame is one page per channel; a channel of
/// three components (a colour camera) is one RGB page. Frames are taken in sequence-index order;
/// the experiment loops that give them meaning are left in the metadata.
/// </para>
/// <para>
/// 8-bit samples come out as Gray8/Rgb24, 16-bit ones as Gray16/Rgb48 with the stored value kept (a
/// 12-bit camera's 4095 stays 4095), 32-bit float as GrayF32. Lossless (zlib) frames are inflated.
/// </para>
/// </remarks>
[FormatMagicBytes([0xDA, 0xCE, 0xBE, 0x0A])]
[FormatMimeType("image/x-nd2")]
public sealed class Nd2File :
  IImageFormatReader<Nd2File>, IImageToRawImage<Nd2File>,
  IImageFromRawImage<Nd2File>, IImageFormatWriter<Nd2File>,
  IImageInfoReader<Nd2File>, IMultiImageFileFormat<Nd2File> {

  static string IImageFormatMetadata<Nd2File>.PrimaryExtension => ".nd2";
  static string[] IImageFormatMetadata<Nd2File>.FileExtensions => [".nd2"];
  static FormatCapability IImageFormatMetadata<Nd2File>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<Nd2File>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 112 ? null : Nd2Reader.HasSignature(header);

  static Nd2File IImageFormatReader<Nd2File>.FromSpan(ReadOnlySpan<byte> data) => Nd2Reader.FromSpan(data);
  static byte[] IImageFormatWriter<Nd2File>.ToBytes(Nd2File file) => Nd2Writer.ToBytes(file);

  /// <summary>The signature chunk's version text, e.g. <c>Ver3.0</c>.</summary>
  public string Version { get; init; } = "Ver3.0";

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Samples per pixel across all channels (<c>uiComp</c>).</summary>
  public int Components { get; init; } = 1;

  /// <summary>Channels (<c>sPicturePlanes.uiCount</c>); each has <see cref="Components"/> / <see cref="Channels"/> samples.</summary>
  public int Channels { get; init; } = 1;

  /// <summary>Bits per sample in memory: 8, 16 or 32 (float).</summary>
  public int BitsPerComponent { get; init; } = 16;

  /// <summary>Significant bits per sample, e.g. 12 for a 12-bit camera.</summary>
  public int SignificantBits { get; init; } = 16;

  /// <summary>Bytes per stored row (<c>uiWidthBytes</c>), at least width × components × sample size.</summary>
  public int RowBytes { get; init; }

  /// <summary>Whether the frames are zlib-compressed ("lossless").</summary>
  public bool IsCompressed { get; init; }

  /// <summary>Each frame's pixels as stored (after the 8-byte timestamp; zlib if <see cref="IsCompressed"/>).</summary>
  public IReadOnlyList<byte[]> Frames { get; init; } = [];

  private int _ComponentsPerChannel => this.Components / Math.Max(1, this.Channels);
  private int _PagesPerFrame => this._ComponentsPerChannel == 3 ? this.Channels : this.Components;

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = Nd2Reader.FromSpan(header);
      var perPage = file._ComponentsPerChannel == 3 ? 3 : 1;
      return new(file.Width, file.Height, file.BitsPerComponent * perPage, perPage == 3 ? "RGB" : "Gray",
        file.IsCompressed ? "zlib" : "none", ImageCount(file));
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(Nd2File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Frames.Count * file._PagesPerFrame;
  }

  public static RawImage ToRawImage(Nd2File file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(Nd2File file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var perFrame = file._PagesPerFrame;
    if (index < 0 || index >= file.Frames.Count * perFrame)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"ND2 file has {ImageCount(file)} pages.");

    var frame = file.Frame(index / perFrame);
    var page = index % perFrame;
    var rgb = file._ComponentsPerChannel == 3;
    var first = rgb ? page * 3 : page;
    var count = rgb ? 3 : 1;
    var size = file.BitsPerComponent / 8;
    var width = file.Width;
    var height = file.Height;
    var stride = file.Components * size;

    if (file.BitsPerComponent == 32) {
      var values = new byte[checked(width * height * 4)];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          frame.AsSpan(y * file.RowBytes + x * stride + first * 4, 4).CopyTo(values.AsSpan((y * width + x) * 4));
      return new() { Width = width, Height = height, Format = PixelFormat.GrayF32, PixelData = values };
    }

    var output = new byte[checked(width * height * count * size)];
    var at = 0;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var source = y * file.RowBytes + x * stride + first * size;
        for (var c = 0; c < count; ++c, source += size)
          if (size == 1)
            output[at++] = frame[source];
          else {
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(at), BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(source)));
            at += 2;
          }
      }

    var format = (rgb, size) switch {
      (true, 1) => PixelFormat.Rgb24,
      (true, _) => PixelFormat.Rgb48,
      (false, 1) => PixelFormat.Gray8,
      _ => PixelFormat.Gray16,
    };
    return new() { Width = width, Height = height, Format = format, PixelData = output };
  }

  /// <summary>One frame's pixels, inflated if compressed: <see cref="RowBytes"/> × height bytes.</summary>
  public byte[] Frame(int index) {
    var stored = this.Frames[index];
    var length = checked(this.RowBytes * this.Height);
    if (!this.IsCompressed)
      return stored.Length == length ? stored : stored.AsSpan(0, length).ToArray();

    var output = new byte[length];
    try {
      using var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress);
      zlib.ReadExactly(output);
    } catch (Exception exception) when (exception is EndOfStreamException or InvalidDataException or IOException) {
      throw new InvalidDataException($"ND2 frame {index} does not inflate to {length} bytes.", exception);
    }

    return output;
  }

  /// <summary>Writes a picture as a one-frame, uncompressed ND2.</summary>
  /// <remarks>Gray8, Gray16 and GrayF32 are one channel; Rgb24 and Rgb48 one channel of three components; others become the nearest of these (alpha is not stored).</remarks>
  public static Nd2File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var format = image.Format switch {
      PixelFormat.Gray8 => PixelFormat.Gray8,
      PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha32 => PixelFormat.Gray16,
      PixelFormat.GrayF32 or PixelFormat.GrayF16 or PixelFormat.GrayAlphaF32 or PixelFormat.GrayAlphaF16 => PixelFormat.GrayF32,
      PixelFormat.Rgb48 or PixelFormat.Rgba64 => PixelFormat.Rgb48,
      _ => PixelFormat.Rgb24,
    };
    var source = image.EnsureFormat(format);
    var (bits, components) = format switch {
      PixelFormat.Gray8 => (8, 1),
      PixelFormat.Gray16 => (16, 1),
      PixelFormat.GrayF32 => (32, 1),
      PixelFormat.Rgb48 => (16, 3),
      _ => (8, 3),
    };
    // Rows are padded to four bytes, as in every NIS-Elements file seen; Bio-Formats assumes that
    // padding and ignores uiWidthBytes.
    var packed = checked(image.Width * components * bits / 8);
    var rowBytes = checked((packed + 3) & ~3);
    var pixels = new byte[checked(rowBytes * image.Height)];
    for (var y = 0; y < image.Height; ++y) {
      var row = pixels.AsSpan(y * rowBytes, packed);
      source.PixelData.AsSpan(y * packed, packed).CopyTo(row);
      if (bits == 16)
        for (var i = 0; i < packed; i += 2)
          (row[i], row[i + 1]) = (row[i + 1], row[i]);
    }

    return new() {
      Width = image.Width,
      Height = image.Height,
      Components = components,
      Channels = 1,
      BitsPerComponent = bits,
      SignificantBits = bits,
      RowBytes = rowBytes,
      Frames = [pixels],
    };
  }
}
