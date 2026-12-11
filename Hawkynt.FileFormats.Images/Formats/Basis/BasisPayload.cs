using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FileFormat.Basis;

/// <summary>The block layouts .basis and KTX2 share, and the decoders that turn them into pixels.</summary>
internal static class BasisPayload {

  /// <summary>The most pixels one file may decode to in all (256 MiB of RGBA8); more is refused rather than allocated.</summary>
  public const long MaxTotalPixels = 1L << 26;

  /// <summary><c>get_basis_tex_format_block_size</c>.</summary>
  public static (int Width, int Height) BlockSize(BasisTextureFormat format) => format switch {
    BasisTextureFormat.Etc1s or BasisTextureFormat.UastcLdr4x4 or BasisTextureFormat.UastcHdr4x4 or BasisTextureFormat.Xubc7 => (4, 4),
    BasisTextureFormat.AstcHdr6x6 or BasisTextureFormat.UastcHdr6x6Intermediate => (6, 6),
    >= BasisTextureFormat.XuastcLdr4x4 and <= BasisTextureFormat.XuastcLdr12x12 => _AstcFootprint((int)format - (int)BasisTextureFormat.XuastcLdr4x4),
    >= BasisTextureFormat.AstcLdr4x4 and <= BasisTextureFormat.AstcLdr12x12 => _AstcFootprint((int)format - (int)BasisTextureFormat.AstcLdr4x4),
    _ => throw new InvalidDataException($"Unknown Basis Universal texture format {(int)format}."),
  };

  // The XUASTC and ASTC LDR variants are sequenced by sample count, as basisu_file_headers.h lists them.
  private static (int, int) _AstcFootprint(int index) => index switch {
    0 => (4, 4), 1 => (5, 4), 2 => (5, 5), 3 => (6, 5),
    4 => (6, 6), 5 => (8, 5), 6 => (8, 6), 7 => (10, 5),
    8 => (10, 6), 9 => (8, 8), 10 => (10, 8), 11 => (10, 10),
    12 => (12, 10), _ => (12, 12),
  };

  /// <summary>Whether the format's slices are raw 16-byte blocks this package can decode.</summary>
  public static bool IsRawBlockFormat(BasisTextureFormat format) => format is BasisTextureFormat.UastcLdr4x4
    or BasisTextureFormat.UastcHdr4x4 or BasisTextureFormat.AstcHdr6x6
    or (>= BasisTextureFormat.AstcLdr4x4 and <= BasisTextureFormat.AstcLdr12x12);

  /// <summary>Whether the format decodes to half floats.</summary>
  public static bool IsHdr(BasisTextureFormat format)
    => format is BasisTextureFormat.UastcHdr4x4 or BasisTextureFormat.AstcHdr6x6 or BasisTextureFormat.UastcHdr6x6Intermediate;

  /// <summary>Refuses, by name and with the reason, the formats this package does not decode.</summary>
  /// <exception cref="NotSupportedException">The format is one of the supercompressed basisu 2.x variants.</exception>
  public static void EnsureSupported(BasisTextureFormat format) {
    switch (format) {
      case BasisTextureFormat.UastcHdr6x6Intermediate:
        throw new NotSupportedException("UASTC HDR 6x6 intermediate (.basis texture format 4) is not supported: its slices are an entropy-coded intermediate stream, not ASTC blocks, and no decoder for it is implemented here.");
      case >= BasisTextureFormat.XuastcLdr4x4 and <= BasisTextureFormat.XuastcLdr12x12:
        throw new NotSupportedException($"XUASTC LDR ({format}, .basis texture format {(int)format}) is not supported: it is basisu 2.x's arithmetic/DCT supercompressed ASTC stream, and no decoder for it is implemented here.");
      case BasisTextureFormat.Xubc7:
        throw new NotSupportedException("XUBC7 (.basis texture format 33) is not supported: it is basisu 2.x's supercompressed BC7 stream, and no decoder for it is implemented here.");
      case BasisTextureFormat.Etc1s:
      case BasisTextureFormat.UastcLdr4x4:
      case BasisTextureFormat.UastcHdr4x4:
      case BasisTextureFormat.AstcHdr6x6:
      case >= BasisTextureFormat.AstcLdr4x4 and <= BasisTextureFormat.AstcLdr12x12:
        return;
      default:
        throw new InvalidDataException($"Unknown Basis Universal texture format {(int)format}.");
    }
  }

  /// <summary>Decodes one slice of raw blocks (UASTC LDR/HDR 4x4, ASTC HDR 6x6, ASTC LDR) to a level.</summary>
  /// <exception cref="InvalidDataException">The slice is the wrong size or holds an invalid block.</exception>
  public static BasisLevel DecodeRawBlocks(BasisTextureFormat format, ReadOnlySpan<byte> data, int width, int height, bool srgb) {
    var (bw, bh) = BlockSize(format);
    var expected = (long)((width + bw - 1) / bw) * ((height + bh - 1) / bh) * 16;
    if (data.Length != expected)
      throw new InvalidDataException($"A {width}x{height} {format} slice holds {expected} bytes of blocks, not {data.Length}.");

    switch (format) {
      case BasisTextureFormat.UastcLdr4x4: {
        var rgba = new byte[width * height * 4];
        BasisUastcDecoder.DecodeImage(data, width, height, rgba);
        return new BasisLevel { Width = width, Height = height, Rgba = rgba };
      }
      case BasisTextureFormat.UastcHdr4x4 or BasisTextureFormat.AstcHdr6x6: {
        var halves = new Half[width * height * 4];
        BasisAstcDecoder.DecodeImageHdr(data, width, height, bw, bh, halves);
        return new BasisLevel { Width = width, Height = height, RgbaHalf = MemoryMarshal.AsBytes(halves.AsSpan()).ToArray() };
      }
      default: {
        var rgba = new byte[width * height * 4];
        BasisAstcDecoder.DecodeImageLdr(data, width, height, bw, bh, rgba, srgb);
        return new BasisLevel { Width = width, Height = height, Rgba = rgba };
      }
    }
  }

  /// <summary>Copies the top-left <paramref name="width"/> x <paramref name="height"/> of a block-padded RGBA buffer.</summary>
  public static byte[] Crop(byte[] padded, int paddedWidth, int width, int height) {
    if (paddedWidth == width && padded.Length == width * height * 4)
      return padded;

    var result = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      padded.AsSpan(y * paddedWidth * 4, width * 4).CopyTo(result.AsSpan(y * width * 4));
    return result;
  }
}
