using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Codecs.EngineTextures;

/// <summary>The block-compressed GPU encodings the engine texture containers store.</summary>
internal enum BlockCodec {
  Bc1,
  Bc2,
  Bc3,
  Bc4,
  Bc5,
  Bc6HUnsigned,
  Bc6HSigned,
  Bc7,
  Etc1,
  Etc2Rgb,
  Etc2RgbA1,
  Etc2Rgba,
  EacR11,
  EacRg11,
  Pvrtc2Bpp,
  Pvrtc4Bpp,
  Astc,
}

/// <summary>
/// One level of a block-compressed texture: the size it occupies and its decode through the shared
/// block decoders in <c>FileFormat.Core.BlockDecoders</c>.
/// </summary>
/// <remarks>
/// Engine containers (Godot, Source 2, XNA, RenderWare, Unreal) store bare levels of the same few
/// GPU encodings with no header of their own. This helper keeps the size arithmetic in one place so
/// that every container validates the stored length before a decoder slices into it, and returns the
/// picture as RGBA32 (or RgbF16 for BC6H, whose values are not bounded to 0..1).
/// </remarks>
internal static class BlockTexture {

  /// <summary>Bytes in one block of <paramref name="codec"/>.</summary>
  public static int BlockBytes(BlockCodec codec) => codec switch {
    BlockCodec.Bc1 or BlockCodec.Bc4 or BlockCodec.Etc1 or BlockCodec.Etc2Rgb or BlockCodec.Etc2RgbA1 or BlockCodec.EacR11
      or BlockCodec.Pvrtc2Bpp or BlockCodec.Pvrtc4Bpp => 8,
    _ => 16,
  };

  /// <summary>The block footprint of <paramref name="codec"/>; ASTC takes the footprint the container states.</summary>
  public static (int Width, int Height) Footprint(BlockCodec codec, int astcWidth = 4, int astcHeight = 4) => codec switch {
    BlockCodec.Pvrtc2Bpp => (8, 4),
    BlockCodec.Astc => (astcWidth, astcHeight),
    _ => (4, 4),
  };

  /// <summary>Bytes one level of <paramref name="width"/> × <paramref name="height"/> texels occupies.</summary>
  public static long ByteCount(BlockCodec codec, int width, int height, int astcWidth = 4, int astcHeight = 4) {
    var (bw, bh) = Footprint(codec, astcWidth, astcHeight);
    long blocksX = (Math.Max(width, 1) + bw - 1) / bw;
    long blocksY = (Math.Max(height, 1) + bh - 1) / bh;
    return blocksX * blocksY * BlockBytes(codec);
  }

  /// <summary>Decodes one level to RGBA32, or to RgbF16 for BC6H.</summary>
  /// <exception cref="InvalidDataException"><paramref name="data"/> holds fewer bytes than the level needs.</exception>
  public static RawImage Decode(BlockCodec codec, ReadOnlySpan<byte> data, int width, int height, int astcWidth = 4, int astcHeight = 4) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"A {codec} level has no area ({width}×{height}).");

    var needed = ByteCount(codec, width, height, astcWidth, astcHeight);
    if (needed > data.Length)
      throw new InvalidDataException($"A {width}×{height} {codec} level needs {needed} bytes but only {data.Length} are stored.");

    data = data[..(int)needed];
    if (codec is BlockCodec.Bc6HUnsigned or BlockCodec.Bc6HSigned) {
      var half = new byte[(long)width * height * 6];
      Bc6HFloatDecoder.DecodeImage(data, width, height, half, codec == BlockCodec.Bc6HSigned);
      return new() { Width = width, Height = height, Format = PixelFormat.RgbF16, PixelData = half };
    }

    var rgba = new byte[(long)width * height * 4];
    switch (codec) {
      case BlockCodec.Bc1: Bc1Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Bc2: Bc2Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Bc3: Bc3Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Bc4: Bc4Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Bc5: Bc5Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Bc7: Bc7Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Etc1: Etc1Decoder.DecodeImage(data, width, height, rgba); break;
      case BlockCodec.Etc2Rgb: Etc2Decoder.DecodeEtc2RgbImage(data, width, height, rgba); break;
      case BlockCodec.Etc2RgbA1: Etc2Decoder.DecodeEtc2RgbA1Image(data, width, height, rgba); break;
      case BlockCodec.Etc2Rgba: Etc2Decoder.DecodeEtc2RgbaImage(data, width, height, rgba); break;
      case BlockCodec.EacR11: Etc2Decoder.DecodeEacR11Image(data, width, height, rgba); break;
      case BlockCodec.EacRg11: Etc2Decoder.DecodeEacRg11Image(data, width, height, rgba); break;
      case BlockCodec.Pvrtc2Bpp: PvrtcDecoder.Decode2Bpp(data, width, height, rgba); break;
      case BlockCodec.Pvrtc4Bpp: PvrtcDecoder.Decode4Bpp(data, width, height, rgba); break;
      case BlockCodec.Astc:
        if (AstcBlockDecoder.DecodeImage(data, width, height, astcWidth, astcHeight, rgba) != 0)
          throw new InvalidDataException($"The ASTC {astcWidth}×{astcHeight} level holds blocks the decoder cannot read (HDR or reserved modes).");
        break;
      default: throw new ArgumentOutOfRangeException(nameof(codec), codec, null);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Moves alpha into green and sets blue to zero and alpha to one: undoes an "RG stored as RA" normal map.</summary>
  public static void RaToRg(byte[] rgba) {
    for (var i = 0; i + 3 < rgba.Length; i += 4) {
      rgba[i + 1] = rgba[i + 3];
      rgba[i + 2] = 0;
      rgba[i + 3] = 255;
    }
  }
}
