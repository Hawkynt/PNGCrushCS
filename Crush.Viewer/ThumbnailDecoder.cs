using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jpeg;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer;

/// <summary>A thumbnail at its own size, upright, as 0xAARRGGBB pixels.</summary>
internal sealed record Thumbnail(int Width, int Height, int[] Argb) {

  /// <summary>Centres the thumbnail on a transparent square of <paramref name="edge"/> pixels, the cell the list draws.</summary>
  internal int[] ToSquare(int edge) {
    var square = new int[edge * edge];
    var width = Math.Min(edge, this.Width);
    var height = Math.Min(edge, this.Height);
    var left = (edge - width) / 2;
    var top = (edge - height) / 2;
    for (var y = 0; y < height; ++y)
      Array.Copy(this.Argb, y * this.Width, square, (top + y) * edge + left, width);

    return square;
  }
}

/// <summary>Turns a file into a thumbnail as cheaply as its format allows.</summary>
/// <remarks>
/// <para>
/// A thumbnail cell is 96 pixels; a camera picture is six thousand. Decoding the whole picture to
/// throw away 99.97% of it is what made a folder of photographs slow, so the order here is the
/// cheapest source of an adequate picture first:
/// </para>
/// <list type="number">
/// <item>The preview a camera embeds in the EXIF block, when it is at least as large as the cell.
/// It sits in the first 64 KiB of the file, so only that much is read.</item>
/// <item>For any other JPEG, a decode at an eighth, a quarter or half the size, picked as the
/// smallest that still covers the cell. The DCT gives these for a fraction of a full decode.</item>
/// <item>For everything else, the registry's ordinary decode, then a box filter down to the cell.</item>
/// </list>
/// <para>
/// The JPEG's EXIF orientation is applied to the result, so a portrait photograph's thumbnail
/// stands up the way the full view shows it.
/// </para>
/// </remarks>
internal static class ThumbnailDecoder {

  /// <summary>The most a camera writes in front of the picture: one APP1 segment is at most 64 KiB.</summary>
  private const int _PREFIX_BYTES = 64 * 1024 + 4;

  /// <summary>How far a preview's shape may differ from the picture's before its bars are cropped off.</summary>
  private const double _ASPECT_TOLERANCE = 0.02;

  /// <summary>Decodes <paramref name="file"/> to a thumbnail fitted into <paramref name="edge"/> pixels square.</summary>
  /// <returns>The thumbnail, or <c>null</c> when no reader could make anything of the file.</returns>
  internal static Thumbnail? Decode(FileInfo file, int edge) {
    if (_IsJpegName(file) || _StartsLikeJpeg(file)) {
      var jpeg = _Jpeg(file, edge);
      if (jpeg != null)
        return jpeg;
    }

    if (TooLarge(file))
      return null;

    var raw = FormatRegistry.Read(file) ?? VideoService.FirstFrame(file);
    return raw == null ? null : Fit(raw, edge);
  }

  /// <summary>The most pixels a picture may have for its thumbnail to be made by decoding it whole.</summary>
  /// <remarks>
  /// Half a gigapixel, or less when memory is short: a decode holds the picture at four bytes a
  /// pixel, often twice over while it converts. A file that claims more is either a picture too large
  /// to decode for a 96-pixel cell or a broken one whose header lies, and either way allocating for
  /// it would take the memory the rest of the viewer runs in.
  /// </remarks>
  internal static long MaxPixels => Math.Min(1L << 29, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 16);

  /// <summary>Bytes of a file handed to a format's header reader.</summary>
  private const int _HEADER_BYTES = 1 << 20;

  /// <summary>Whether the file's header states more pixels than <see cref="MaxPixels"/>.</summary>
  /// <remarks>
  /// PNG, GIF and JPEG headers are read here; any other format is asked through its registered header
  /// reader where it has one. The rest are decoded, and a failure to allocate is a broken cell.
  /// </remarks>
  internal static bool TooLarge(FileInfo file) {
    try {
      byte[] header;
      using (var stream = file.OpenRead()) {
        header = new byte[(int)Math.Min(stream.Length, _HEADER_BYTES)];
        header = header.AsSpan(0, stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)).ToArray();
      }

      var size = StatedSize(header);
      if (size == null && _HeaderReader(file, header) is { } readInfo && readInfo(header) is { } info)
        size = (info.Width, info.Height);

      return size is var (width, height) && (width < 0 || height < 0 || (long)width * height > MaxPixels);
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // The decode will find the same problem and report it.
      return false;
    }
  }

  /// <summary>The header reader of the format the file's bytes name, when its name does not say it is something else.</summary>
  /// <remarks>
  /// Formats share magic numbers: a VDC bitmap starts like a BMP. Trusting the BMP reader with it
  /// reads a size out of the wrong fields, so the bytes' format has to be one the extension allows.
  /// </remarks>
  private static Func<byte[], ImageInfo?>? _HeaderReader(FileInfo file, byte[] header) {
    var format = FormatRegistry.DetectFromBytes(header);
    var named = FormatRegistry.DetectCandidatesFromExtension(file.Extension);
    return named.Count == 0 || named.Contains(format) ? FormatRegistry.GetEntry(format)?.ReadImageInfo : null;
  }

  /// <summary>The size a PNG, GIF or JPEG header states, read straight from it; <c>null</c> for anything else.</summary>
  internal static (long Width, long Height)? StatedSize(ReadOnlySpan<byte> header) {
    // PNG: the signature, then IHDR with width and height as big-endian 32-bit values.
    if (header.Length >= 24 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) && header[12..16].SequenceEqual("IHDR"u8))
      return (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..]), System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..]));

    // GIF: the logical screen, little-endian 16-bit values after the six-byte signature.
    if (header.Length >= 10 && header[..3].SequenceEqual("GIF"u8))
      return (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[6..]), System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header[8..]));

    if (header.Length >= 4 && header[0] == 0xFF && header[1] == 0xD8 && JpegFrameSize.Read(header) is var (jpegWidth, jpegHeight))
      return (jpegWidth, jpegHeight);

    return null;
  }


  /// <summary>Box-filters a picture down to fit <paramref name="edge"/> pixels square, keeping its shape.</summary>
  internal static Thumbnail Fit(RawImage source, int edge, int orientation = 1) {
    // A sensor mosaic has no direct display conversion; develop it as the viewer does.
    source = ImageBridge.DevelopForDisplay(source);
    var scale = Math.Min(1.0, Math.Min(edge / (double)source.Width, edge / (double)source.Height));
    var width = Math.Max(1, Math.Min(edge, (int)Math.Round(source.Width * scale)));
    var height = Math.Max(1, Math.Min(edge, (int)Math.Round(source.Height * scale)));
    var argb = PixelScaler.BoxArgb(source, width, height);
    return Upright.Apply(new Thumbnail(width, height, argb), orientation);
  }

  private static Thumbnail? _Jpeg(FileInfo file, int edge) {
    byte[] prefix;
    using (var stream = file.OpenRead()) {
      prefix = new byte[(int)Math.Min(_PREFIX_BYTES, stream.Length)];
      prefix = prefix.AsSpan(0, stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false)).ToArray();
    }

    if (prefix.Length < 4 || prefix[0] != 0xFF || prefix[1] != 0xD8)
      return null;

    var exif = ExifPeek.Read(prefix);
    if (exif.HasPreview && _FromPreview(prefix, exif, edge) is { } preview)
      return preview;

    var bytes = prefix.Length == file.Length ? prefix : File.ReadAllBytes(file.FullName);
    return _Reduced(bytes, edge, exif.Orientation);
  }

  /// <summary>The embedded preview, when it is large enough and its shape can be trusted.</summary>
  private static Thumbnail? _FromPreview(byte[] prefix, ExifPeek exif, int edge) {
    RawImage preview;
    try {
      preview = JpegFile.ToRawImage(JpegReader.FromSpan(exif.Preview(prefix)));
    } catch (Exception) {
      // A broken preview in a good picture: the picture itself is decoded instead.
      return null;
    }

    // The preview has to cover the cell along the edge that limits the fit, or the thumbnail would
    // be an enlargement of something smaller.
    if (Math.Max(preview.Width, preview.Height) < edge)
      return null;

    // Some cameras store a 4:3 preview of a 3:2 picture with black bars above and below. Cropping
    // to the picture's own shape takes the bars off; without the picture's size at hand the preview
    // is used as it stands.
    if (JpegFrameSize.Read(prefix) is { } frame) {
      var pictureAspect = frame.Width / (double)frame.Height;
      var previewAspect = preview.Width / (double)preview.Height;
      if (Math.Abs(pictureAspect - previewAspect) / pictureAspect > _ASPECT_TOLERANCE)
        preview = PixelScaler.CropToAspect(preview, pictureAspect);
    }

    return Fit(preview, edge, exif.Orientation);
  }

  /// <summary>A JPEG decoded at the smallest DCT scale that still covers the cell.</summary>
  private static Thumbnail? _Reduced(byte[] bytes, int edge, int orientation) {
    try {
      var scale = 1;
      if (JpegFrameSize.Read(bytes) is { } frame)
        while (scale < 8 && Math.Max(frame.Width, frame.Height) / (scale * 2) >= edge)
          scale *= 2;

      var decoded = JpegReader.FromSpan(bytes, scale);
      return Fit(JpegFile.ToRawImage(decoded), edge, orientation);
    } catch (Exception) {
      // Left to the registry, which knows every other way a file starting like this can be read.
      return null;
    }
  }

  private static bool _IsJpegName(FileInfo file)
    => file.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
       || file.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
       || file.Extension.Equals(".jpe", StringComparison.OrdinalIgnoreCase)
       || file.Extension.Equals(".jfif", StringComparison.OrdinalIgnoreCase);

  private static bool _StartsLikeJpeg(FileInfo file) {
    try {
      using var stream = file.OpenRead();
      Span<byte> head = stackalloc byte[3];
      return stream.ReadAtLeast(head, 3, throwOnEndOfStream: false) == 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF;
    } catch (IOException) {
      return false;
    } catch (UnauthorizedAccessException) {
      return false;
    }
  }
}
