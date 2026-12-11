using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Basis;
using FileFormat.Core;

namespace FileFormat.Ktx;

/// <summary>
/// Addresses and decodes the individual images of a KTX2 file: every mip level holds layers x faces x
/// depth slices, stored in that order with no padding between them. Images are numbered level-major in
/// storage order, so index 0 is the full-size first layer and face.
/// </summary>
internal static class Ktx2Images {

  /// <summary>VK_FORMAT_ASTC_4x4_SFLOAT_BLOCK; the SFLOAT ASTC formats run on to 12x12 at +13.</summary>
  public const int VkAstc4x4Sfloat = 1000066000;

  public const int VkUndefined = 0;

  private const string _ORIENTATION_KEY = "KTXorientation";
  private const string _SWIZZLE_KEY = "KTXswizzle";
  private const string _ANIM_KEY = "KTXanimData";

  public static int Layers(KtxFile file) => Math.Max(1, file.ArrayElements);
  public static int Faces(KtxFile file) => Math.Max(1, file.Faces);
  public static int Depth(KtxFile file, int level) => Math.Max(1, file.Depth >> level);

  public static int ImagesInLevel(KtxFile file, int level) => Layers(file) * Faces(file) * Depth(file, level);

  public static int ImageCount(KtxFile file) {
    var total = 0;
    for (var level = 0; level < file.MipLevels.Count; ++level)
      total += ImagesInLevel(file, level);
    return total;
  }

  public static bool IsVideo(KtxFile file) => file.KeyValues?.Any(static kv => kv.Key == _ANIM_KEY) == true;

  /// <summary>Decodes image <paramref name="index"/> (level-major, then layer, face, depth slice).</summary>
  public static RawImage Decode(KtxFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    var level = 0;
    while (level < file.MipLevels.Count && index >= ImagesInLevel(file, level)) {
      index -= ImagesInLevel(file, level);
      ++level;
    }

    if (level >= file.MipLevels.Count)
      throw new ArgumentOutOfRangeException(nameof(index), "The KTX2 file holds fewer images than that.");

    var mip = file.MipLevels[level];
    var width = Math.Max(1, file.Width >> level);
    var height = Math.Max(1, file.Height >> level);
    var dfd = file.DataFormatDescriptor is { Length: > 0 } raw ? _TryParse(raw) : null;

    RawImage image;
    if (file.SupercompressionScheme == Ktx2SupercompressionScheme.BasisLz) {
      if (file.VkFormat != VkUndefined || dfd?.ColorModel is not Ktx2DataFormatDescriptor.ModelEtc1s)
        throw new InvalidDataException("KTX2 BasisLZ supercompression is only defined for ETC1S data (VK_FORMAT_UNDEFINED with the ETC1S colour model).");

      var global = Ktx2BasisLz.Parse(file.SupercompressionGlobalData ?? [], ImageCount(file));
      var first = 0;
      for (var l = 0; l < level; ++l)
        first += ImagesInLevel(file, l);
      var images = global.DecodeLevel(mip.Data, first, ImagesInLevel(file, level), width, height, dfd.HasAlpha, IsVideo(file), stopAfter: index);
      image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = images[index] };
    } else {
      var count = ImagesInLevel(file, level);
      if (mip.Data.Length % count != 0)
        throw new InvalidDataException($"KTX2 level {level} holds {mip.Data.Length} bytes, which do not split into {count} images.");
      var size = mip.Data.Length / count;
      image = _DecodeSingle(file, dfd, mip.Data.AsSpan(index * size, size), width, height);
    }

    return _ApplyOrientation(file, _ApplySwizzle(file, image));
  }

  private static RawImage _DecodeSingle(KtxFile file, Ktx2DataFormatDescriptor? dfd, ReadOnlySpan<byte> data, int width, int height) {
    if (file.VkFormat == VkUndefined) {
      switch (dfd?.ColorModel) {
        case Ktx2DataFormatDescriptor.ModelUastc: {
          var rgba = new byte[width * height * 4];
          _EnsureLength(data, ((width + 3) / 4) * ((height + 3) / 4) * 16, "UASTC");
          BasisUastcDecoder.DecodeImage(data, width, height, rgba);
          return new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
        }
        case Ktx2DataFormatDescriptor.ModelEtc1s:
          throw new InvalidDataException("KTX2 ETC1S data must use BasisLZ supercompression.");
        case Ktx2DataFormatDescriptor.ModelUastcHdr6x6:
          throw new NotSupportedException("KTX2 UASTC HDR 6x6 intermediate data (colour model 168) is not supported: it is basisu's entropy-coded intermediate stream, not ASTC blocks.");
        case null:
          throw new InvalidDataException("KTX2 file with VK_FORMAT_UNDEFINED has no readable data format descriptor.");
        default:
          throw new NotSupportedException($"KTX2 VK_FORMAT_UNDEFINED data of colour model {dfd.ColorModel} is not supported.");
      }
    }

    if (file.VkFormat is >= VkAstc4x4Sfloat and <= VkAstc4x4Sfloat + 13) {
      var (bw, bh) = _AstcSfloatBlock(file.VkFormat);
      _EnsureLength(data, ((width + bw - 1) / bw) * ((height + bh - 1) / bh) * 16, "ASTC HDR");
      var halves = new Half[width * height * 4];
      BasisAstcDecoder.DecodeImageHdr(data, width, height, bw, bh, halves);
      var bytes = new byte[halves.Length * 2];
      for (var i = 0; i < halves.Length; ++i)
        BitConverter.TryWriteBytes(bytes.AsSpan(i * 2), halves[i]);
      return new RawImage { Width = width, Height = height, Format = PixelFormat.RgbaF16, PixelData = bytes };
    }

    return KtxFile.DecodeKtx2Payload(file.VkFormat, data.ToArray(), width, height);
  }

  private static void _EnsureLength(ReadOnlySpan<byte> data, int expected, string what) {
    if (data.Length != expected)
      throw new InvalidDataException($"KTX2 {what} image holds {data.Length} bytes where its size calls for {expected}.");
  }

  private static (int, int) _AstcSfloatBlock(int vkFormat) => (vkFormat - VkAstc4x4Sfloat) switch {
    0 => (4, 4), 1 => (5, 4), 2 => (5, 5), 3 => (6, 5), 4 => (6, 6), 5 => (8, 5), 6 => (8, 6),
    7 => (8, 8), 8 => (10, 5), 9 => (10, 6), 10 => (10, 8), 11 => (10, 10), 12 => (12, 10), _ => (12, 12),
  };

  private static Ktx2DataFormatDescriptor? _TryParse(byte[] raw) {
    try {
      return Ktx2DataFormatDescriptor.Parse(raw);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static string? _StringValue(KtxFile file, string key) {
    var entry = file.KeyValues?.FirstOrDefault(kv => kv.Key == key);
    if (entry == null)
      return null;
    var value = entry.Value.AsSpan();
    var nul = value.IndexOf((byte)0);
    return Encoding.UTF8.GetString(nul >= 0 ? value[..nul] : value);
  }

  // KTXswizzle: four of r, g, b, a, 0, 1 naming where each output channel comes from.
  private static RawImage _ApplySwizzle(KtxFile file, RawImage image) {
    var swizzle = _StringValue(file, _SWIZZLE_KEY);
    if (swizzle is not { Length: 4 } || swizzle == "rgba" || swizzle.Any(static c => "rgba01".IndexOf(c) < 0))
      return image;

    var rgba = image.Format == PixelFormat.Rgba32 ? image.PixelData : image.Format == PixelFormat.RgbaF16 ? image.PixelData : image.ToRgba32();
    var size = image.Format == PixelFormat.RgbaF16 ? 2 : 1;
    var one = size == 2 ? BitConverter.GetBytes(Half.One) : [0xFF];
    var output = new byte[rgba.Length];
    var pixel = 4 * size;
    for (var p = 0; p < rgba.Length; p += pixel)
      for (var c = 0; c < 4; ++c) {
        var target = output.AsSpan(p + c * size, size);
        switch (swizzle[c]) {
          case '0':
            target.Clear();
            break;
          case '1':
            one.CopyTo(target);
            break;
          default:
            rgba.AsSpan(p + "rgba".IndexOf(swizzle[c]) * size, size).CopyTo(target);
            break;
        }
      }

    return new RawImage { Width = image.Width, Height = image.Height, Format = size == 2 ? PixelFormat.RgbaF16 : PixelFormat.Rgba32, PixelData = output };
  }

  // KTXorientation: a second letter 'u' means the rows run bottom-up; turn them so the first row is the top.
  private static RawImage _ApplyOrientation(KtxFile file, RawImage image) {
    var orientation = _StringValue(file, _ORIENTATION_KEY);
    if (orientation is not { Length: >= 2 } || orientation[1] != 'u')
      return image;

    var stride = image.PixelData.Length / image.Height;
    var flipped = new byte[image.PixelData.Length];
    for (var y = 0; y < image.Height; ++y)
      image.PixelData.AsSpan(y * stride, stride).CopyTo(flipped.AsSpan((image.Height - 1 - y) * stride));
    return new RawImage { Width = image.Width, Height = image.Height, Format = image.Format, PixelData = flipped };
  }
}
