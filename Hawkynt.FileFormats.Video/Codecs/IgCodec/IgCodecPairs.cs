using System;
using System.IO;
using System.IO.Compression;

namespace FileFormat.Codecs.IgCodec;

/// <summary>The four IgCodec handlers and what each selects.</summary>
internal readonly record struct IgCodecVariant(int Number, bool Zlib, bool PeriodicKeyFrames) {

  /// <summary>Maps a handler to its variant (<c>IGC1</c>…<c>IGC4</c>, either case), or <c>null</c>.</summary>
  public static IgCodecVariant? Of(string fourCC) => fourCC.ToUpperInvariant() switch {
    "IGC1" => new(1, false, true),
    "IGC2" => new(2, false, false),
    "IGC3" => new(3, true, true),
    "IGC4" => new(4, true, false),
    _ => null,
  };
}

/// <summary>
/// The IgCodec coded picture: pair records behind a FastLZ or zlib back end. See <c>SPEC.md</c> beside
/// this file for the derivation.
/// </summary>
internal static class IgCodecPairs {

  /// <summary>One record's samples in coded order: chroma Cb, luma of the first pixel, chroma Cr, luma of the second.</summary>
  public const int RECORD_BYTES = 4;

  // RGB to YUV, as the vendor encoder computes it (16.16 fixed point, full-range BT.601).
  private const int _YR = 0x4C8A, _YG = 0x9645, _YB = 0x1D2E;
  private const int _UR = -0x2B43, _UG = -0x54BC, _UB = 0x7FFF;
  private const int _VR = 0x7FFF, _VG = -0x6B43, _VB = -0x14BC;

  // YUV to RGB, as the vendor decoder computes it.
  private const int _RV = 0x166E8, _GU = 0x5810, _GV = 0xB6C7, _BU = 0x1C5A0;

  /// <summary>The most pixels a picture may have: 64 Mi, so the decoder's two 2-byte-a-pixel buffers stay at 256 MiB.</summary>
  public const long MAX_PIXELS = 1L << 26;

  /// <summary>The picture's pixel count, refused before anything is allocated when it is empty or absurd.</summary>
  public static int CheckedPixels(FileFormat.Core.MediaStreamInfo stream) {
    var pixels = (long)stream.Width * stream.Height;
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException($"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}.");
    if (pixels > MAX_PIXELS)
      throw new NotSupportedException($"Video stream {stream.Index} states a {stream.Width}x{stream.Height} IgCodec picture, more than the {MAX_PIXELS} pixels this decoder buffers.");
    return (int)pixels;
  }

  private static byte _ClampEncode(int value) => value < 0 ? (byte)1 : value >= 255 ? (byte)255 : (byte)value;

  private static byte _ClampDecode(int value) => value <= 0 ? (byte)1 : value >= 255 ? (byte)255 : (byte)value;

  /// <summary>The record of one pair of little-endian B,G,R,X pixels, or <c>false</c> when the first blue is zero (the "unchanged" mark).</summary>
  public static bool TryPack(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, Span<byte> record) {
    int b0 = first[0], g0 = first[1], r0 = first[2];
    if (b0 == 0)
      return false;

    int b1 = second[0], g1 = second[1], r1 = second[2];
    record[0] = _ClampEncode(((_UR * r0 + _UG * g0 + _UB * b0) >> 16) + 128 | 1);
    record[1] = _ClampEncode((_YR * r0 + _YG * g0 + _YB * b0) >> 16);
    record[2] = _ClampEncode(((_VR * r0 + _VG * g0 + _VB * b0) >> 16) + 128 | 1);
    record[3] = _ClampEncode((_YR * r1 + _YG * g1 + _YB * b1) >> 16);
    return true;
  }

  /// <summary>The vendor decoder's RGB for one record: two B,G,R,0 pixels.</summary>
  public static void ToBgr(ReadOnlySpan<byte> record, Span<byte> pixels) {
    int u = record[0] - 128, v = record[2] - 128;
    for (var i = 0; i < 2; ++i) {
      var y = record[i == 0 ? 1 : 3] << 16;
      var pixel = pixels.Slice(i * 4, 4);
      pixel[0] = _ClampDecode((y + u * _BU) >> 16);
      pixel[1] = _ClampDecode((y - u * _GU - v * _GV) >> 16);
      pixel[2] = _ClampDecode((y + v * _RV) >> 16);
      pixel[3] = 0;
    }
  }

  /// <summary>
  /// Decompresses one packet into <paramref name="scratch"/>, which persists between packets: a zlib
  /// stream the vendor encoder cut short leaves the previous packet's bytes behind its end.
  /// </summary>
  /// <exception cref="InvalidDataException">The back end is corrupt or expands past <paramref name="scratch"/>.</exception>
  public static void Decompress(ReadOnlySpan<byte> packet, bool zlib, byte[] scratch) {
    if (!zlib) {
      if (FastLz.LevelOf(packet) is not (1 or 2))
        throw new InvalidDataException($"IgCodec packet states FastLZ level {FastLz.LevelOf(packet)}; only levels 1 and 2 exist.");
      FastLz.Decompress(packet, scratch);
      return;
    }

    _Inflate(packet, scratch);
  }

  private static void _Inflate(ReadOnlySpan<byte> packet, byte[] scratch) {
    if (packet.Length < 2 || (packet[0] & 0x0F) != 8 || (packet[0] << 8 | packet[1]) % 31 != 0 || (packet[1] & 0x20) != 0)
      throw new InvalidDataException("IgCodec packet does not start with a zlib header (deflate, no preset dictionary).");

    using var source = new MemoryStream(packet[2..].ToArray(), writable: false);
    using var deflate = new DeflateStream(source, CompressionMode.Decompress);
    var filled = 0;
    try {
      while (filled < scratch.Length) {
        var read = deflate.Read(scratch, filled, scratch.Length - filled);
        if (read == 0)
          return;
        filled += read;
      }
    } catch (InvalidDataException) when (filled > 0 || source.Position == source.Length) {
      // A stream cut off by the vendor encoder simply ends; what was inflated stands.
      return;
    }

    // Everything the picture can use has been produced; more would be a corrupt or foreign stream.
    Span<byte> probe = stackalloc byte[1];
    int extra;
    try {
      extra = deflate.Read(probe);
    } catch (InvalidDataException) {
      extra = 0;
    }
    if (extra != 0)
      throw new InvalidDataException("IgCodec zlib stream expands past one picture's records.");
  }
}
