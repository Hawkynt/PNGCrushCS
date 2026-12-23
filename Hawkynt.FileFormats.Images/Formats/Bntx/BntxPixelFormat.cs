using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Basis;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Bntx;

/// <summary>The <c>nn::gfx::ImageFormat</c> values a BNTX texture uses, their element shapes, and their decoding to RGBA.</summary>
/// <remarks>
/// An image format is <c>(channel format &lt;&lt; 8) | type format</c>. Packed 16-bit formats keep the
/// first-named channel in the lowest bits. Float formats are clamped to [0, 1]; sRGB data is kept
/// as stored. Components a format lacks read as nought, alpha as one, before the channel mapping
/// picks each output channel.
/// </remarks>
public static class BntxPixelFormat {

  /// <summary>Type format: unsigned normalised.</summary>
  public const int Unorm = 1;

  /// <summary>Type format: signed normalised.</summary>
  public const int Snorm = 2;

  /// <summary>Type format: float.</summary>
  public const int Float = 5;

  /// <summary>Type format: sRGB.</summary>
  public const int Srgb = 6;

  /// <summary>Type format: unsigned float.</summary>
  public const int UFloat = 10;

  /// <summary>R8G8B8A8_UNORM, what <see cref="BntxFile.FromRawImage"/> writes.</summary>
  public const uint R8G8B8A8Unorm = 0x0B01;

  /// <summary>Block width, block height and bytes per block (or per texel) of a format, or a reason it is not decoded.</summary>
  public static bool TryDescribe(uint format, out int blockWidth, out int blockHeight, out int bytes, out string? refusal) {
    blockWidth = blockHeight = 1;
    bytes = 0;
    refusal = null;
    var channel = (int)(format >> 8);
    var type = (int)(format & 0xFF);
    switch (channel) {
      case 0x01 or 0x02:
        bytes = 1;
        break;
      case 0x03 or 0x05 or 0x07 or 0x08 or 0x09 or 0x0A or 0x3B:
        bytes = 2;
        break;
      case 0x0B or 0x0C or 0x0D or 0x0E or 0x0F or 0x12 or 0x14:
        bytes = 4;
        break;
      case 0x15 or 0x17:
        bytes = 8;
        break;
      case 0x19:
        bytes = 16;
        break;
      case 0x1A or 0x1D:
        (blockWidth, blockHeight, bytes) = (4, 4, 8);
        break;
      case 0x1B or 0x1C or 0x1E or 0x1F or 0x20:
        (blockWidth, blockHeight, bytes) = (4, 4, 16);
        break;
      case >= 0x2D and <= 0x3A:
        (blockWidth, blockHeight) = _AstcFootprint(channel);
        bytes = 16;
        break;
      case 0x04 or 0x06:
        refusal = $"BNTX image format 0x{format:X4} (A4B4G4R4 / A1B5G5R5) is not decoded: the sources disagree on its bit order.";
        return false;
      case 0x13 or 0x16:
        refusal = $"BNTX image format 0x{format:X4} is a depth-stencil format, which holds no picture.";
        return false;
      case 0x18:
        refusal = $"BNTX image format 0x{format:X4} (R32G32B32) is not decoded: its 12-byte texels do not tile a GOB evenly.";
        return false;
      default:
        refusal = $"BNTX image format 0x{format:X4} is not a known format.";
        return false;
    }

    if (channel is 0x1D or 0x1E && type == Snorm) {
      refusal = $"BNTX image format 0x{format:X4} (signed BC4/BC5) is not decoded: the shared decoders read unsigned blocks only.";
      return false;
    }

    return true;
  }

  private static (int Width, int Height) _AstcFootprint(int channel) => channel switch {
    0x2D => (4, 4),
    0x2E => (5, 4),
    0x2F => (5, 5),
    0x30 => (6, 5),
    0x31 => (6, 6),
    0x32 => (8, 5),
    0x33 => (8, 6),
    0x34 => (8, 8),
    0x35 => (10, 5),
    0x36 => (10, 6),
    0x37 => (10, 8),
    0x38 => (10, 10),
    0x39 => (12, 10),
    _ => (12, 12),
  };

  /// <summary>Decodes a level whose blocks (or texels) are in row order to RGBA, then applies the channel mapping.</summary>
  /// <param name="format">The image format.</param>
  /// <param name="data">The level, untiled: <c>ceil(w / bw) × ceil(h / bh)</c> elements.</param>
  /// <param name="width">Width in pixels.</param>
  /// <param name="height">Height in pixels.</param>
  /// <param name="mapping">Sources of red, green, blue and alpha.</param>
  /// <param name="rgba">Four bytes a pixel.</param>
  public static void Decode(uint format, ReadOnlySpan<byte> data, int width, int height, ReadOnlySpan<byte> mapping, Span<byte> rgba) {
    if (!TryDescribe(format, out var bw, out var bh, out var bytes, out var refusal))
      throw new InvalidDataException(refusal);

    var channel = (int)(format >> 8);
    var type = (int)(format & 0xFF);
    switch (channel) {
      case 0x1A: Bc1Decoder.DecodeImage(data, width, height, rgba); break;
      case 0x1B: Bc2Decoder.DecodeImage(data, width, height, rgba); break;
      case 0x1C: Bc3Decoder.DecodeImage(data, width, height, rgba); break;
      case 0x1D: Bc4Decoder.DecodeImage(data, width, height, rgba); break;
      case 0x1E: Bc5Decoder.DecodeImage(data, width, height, rgba); break;
      case 0x1F: Bc6HDecoder.DecodeImage(data, width, height, rgba, type == Float); break;
      case 0x20: Bc7Decoder.DecodeImage(data, width, height, rgba); break;
      case >= 0x2D and <= 0x3A: BasisAstcDecoder.DecodeImageLdr(data, width, height, bw, bh, rgba, type == Srgb); break;
      default:
        for (var i = 0; i < width * height; ++i)
          _Texel(channel, type, data.Slice(i * bytes, bytes), rgba.Slice(i * 4, 4));
        break;
    }

    if (mapping.Length >= 4 && !(mapping[0] == 2 && mapping[1] == 3 && mapping[2] == 4 && mapping[3] == 5))
      _Map(rgba, mapping);
  }

  private static void _Map(Span<byte> rgba, ReadOnlySpan<byte> mapping) {
    Span<byte> source = stackalloc byte[6];
    source[0] = 0;
    source[1] = 0xFF;
    for (var i = 0; i < rgba.Length; i += 4) {
      rgba.Slice(i, 4).CopyTo(source[2..]);
      for (var c = 0; c < 4; ++c)
        rgba[i + c] = mapping[c] <= 5 ? source[mapping[c]] : (byte)0;
    }
  }

  private static byte _Unit(float value) => float.IsNaN(value) ? (byte)0 : (byte)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);

  private static byte _Scale(int value, int bits) => (byte)((value * 255 + ((1 << bits) - 1) / 2) / ((1 << bits) - 1));

  private static byte _Signed8(byte value) => _Unit(Math.Max((sbyte)value / 127f, -1f) * 0.5f + 0.5f);

  private static byte _Channel8(byte value, int type) => type == Snorm ? _Signed8(value) : value;

  private static byte _Channel16(ReadOnlySpan<byte> s, int type) {
    var raw = BinaryPrimitives.ReadUInt16LittleEndian(s);
    return type switch {
      Float => _Unit((float)BitConverter.UInt16BitsToHalf(raw)),
      Snorm => _Unit(Math.Max((short)raw / 32767f, -1f) * 0.5f + 0.5f),
      _ => (byte)(raw >> 8),
    };
  }

  private static byte _Channel32(ReadOnlySpan<byte> s, int type) => type == Float
    ? _Unit(BinaryPrimitives.ReadSingleLittleEndian(s))
    : (byte)(BinaryPrimitives.ReadUInt32LittleEndian(s) >> 24);

  private static void _Texel(int channel, int type, ReadOnlySpan<byte> s, Span<byte> o) {
    o[0] = o[1] = o[2] = 0;
    o[3] = 0xFF;
    switch (channel) {
      case 0x01:
        o[0] = (byte)((s[0] & 0xF) * 0x11);
        o[1] = (byte)((s[0] >> 4) * 0x11);
        break;
      case 0x02:
        o[0] = _Channel8(s[0], type);
        break;
      case 0x03: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(s);
        o[0] = (byte)((v & 0xF) * 0x11);
        o[1] = (byte)((v >> 4 & 0xF) * 0x11);
        o[2] = (byte)((v >> 8 & 0xF) * 0x11);
        o[3] = (byte)((v >> 12) * 0x11);
        break;
      }
      case 0x05: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(s);
        o[0] = _Scale(v & 0x1F, 5);
        o[1] = _Scale(v >> 5 & 0x1F, 5);
        o[2] = _Scale(v >> 10 & 0x1F, 5);
        o[3] = (byte)((v >> 15) * 0xFF);
        break;
      }
      case 0x3B: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(s);
        o[2] = _Scale(v & 0x1F, 5);
        o[1] = _Scale(v >> 5 & 0x1F, 5);
        o[0] = _Scale(v >> 10 & 0x1F, 5);
        o[3] = (byte)((v >> 15) * 0xFF);
        break;
      }
      case 0x07: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(s);
        o[0] = _Scale(v & 0x1F, 5);
        o[1] = _Scale(v >> 5 & 0x3F, 6);
        o[2] = _Scale(v >> 11, 5);
        break;
      }
      case 0x08: {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(s);
        o[2] = _Scale(v & 0x1F, 5);
        o[1] = _Scale(v >> 5 & 0x3F, 6);
        o[0] = _Scale(v >> 11, 5);
        break;
      }
      case 0x09:
        o[0] = _Channel8(s[0], type);
        o[1] = _Channel8(s[1], type);
        break;
      case 0x0A:
        o[0] = _Channel16(s, type);
        break;
      case 0x0B:
        for (var c = 0; c < 4; ++c)
          o[c] = _Channel8(s[c], type);
        break;
      case 0x0C:
        o[0] = s[2];
        o[1] = s[1];
        o[2] = s[0];
        o[3] = s[3];
        break;
      case 0x0D: {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(s);
        var scale = MathF.Pow(2f, (int)(v >> 27) - 15 - 9);
        o[0] = _Unit((v & 0x1FF) * scale);
        o[1] = _Unit((v >> 9 & 0x1FF) * scale);
        o[2] = _Unit((v >> 18 & 0x1FF) * scale);
        break;
      }
      case 0x0E: {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(s);
        o[0] = _Scale((int)(v & 0x3FF), 10);
        o[1] = _Scale((int)(v >> 10 & 0x3FF), 10);
        o[2] = _Scale((int)(v >> 20 & 0x3FF), 10);
        o[3] = _Scale((int)(v >> 30), 2);
        break;
      }
      case 0x0F: {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(s);
        o[0] = _Unit(_SmallFloat(v & 0x7FF, 6));
        o[1] = _Unit(_SmallFloat(v >> 11 & 0x7FF, 6));
        o[2] = _Unit(_SmallFloat(v >> 22, 5));
        break;
      }
      case 0x12:
        o[0] = _Channel16(s, type);
        o[1] = _Channel16(s[2..], type);
        break;
      case 0x14:
        o[0] = _Channel32(s, type);
        break;
      case 0x15:
        for (var c = 0; c < 4; ++c)
          o[c] = _Channel16(s[(c * 2)..], type);
        break;
      case 0x17:
        o[0] = _Channel32(s, type);
        o[1] = _Channel32(s[4..], type);
        break;
      case 0x19:
        for (var c = 0; c < 4; ++c)
          o[c] = _Channel32(s[(c * 4)..], type);
        break;
    }
  }

  /// <summary>An unsigned float with a 5-bit exponent (bias 15) and <paramref name="mantissaBits"/> bits of mantissa.</summary>
  private static float _SmallFloat(uint bits, int mantissaBits) {
    var exponent = (int)(bits >> mantissaBits);
    var mantissa = bits & ((1u << mantissaBits) - 1);
    if (exponent == 31)
      return mantissa == 0 ? float.PositiveInfinity : float.NaN;

    return exponent == 0
      ? mantissa / (float)(1 << mantissaBits) * MathF.Pow(2, -14)
      : (1 + mantissa / (float)(1 << mantissaBits)) * MathF.Pow(2, exponent - 15);
  }
}
