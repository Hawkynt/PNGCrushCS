using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Idcin;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes id Cinematic (<c>IDCV</c> / Quake II CIN) order-1 Huffman paletted video frames,
/// matching <see cref="IdcinVideoDecoder"/> and FFmpeg's LGPL-2.1-or-later
/// <c>libavcodec/idcinvideo.c</c>.
/// </summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class IdcinVideoEncoder : IVideoCodecEncoder<IdcinVideoEncoder> {

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("IDCV");
  private const int _TOKENS = 256;
  private const int _HUFFMAN_TABLE_LENGTH = _TOKENS * _TOKENS;
  private const int _PALETTE_LENGTH = 768;
  private const uint _COMMAND_FRAME_ONLY = 0;
  private const uint _COMMAND_PALETTE = 1;

  // Shared canonical order-1 histogram (favours pixel runs while assigning valid codes to every symbol)
  // and its precomputed LSB-first bit codes derived directly from IdcinHuffmanTree.Build.
  private static readonly byte[] _CANONICAL_HISTOGRAM = _BuildCanonicalHistogram();
  private static readonly (uint Bits, int Length)[,] _CANONICAL_CODES = _BuildCodeTable(_CANONICAL_HISTOGRAM);

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _lastPalette;
  private MediaStreamInfo? _stream;

  private IdcinVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => IdcinVideoDecoder.CodecName;
  public static CodecTag Codec => _TAG;

  public static IdcinVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("id Cinematic can only encode a video stream.");
    if (stream.Width is <= 0 or > 1024 || stream.Height is <= 0 or > 1024)
      throw new NotSupportedException(
        $"id Cinematic requires frame dimensions in 1..1024; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"id Cinematic geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var (palette, indices) = _QuantiseFrame(frame);
    var emitPalette = this._lastPalette == null || !palette.AsSpan().SequenceEqual(this._lastPalette);
    if (emitPalette)
      this._lastPalette = (byte[])palette.Clone();

    var coded = _HuffmanEncode(indices);
    var headerBytes = 4 + (emitPalette ? _PALETTE_LENGTH : 0) + 8;
    var result = new byte[headerBytes + coded.Length];
    var pos = 0;

    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos), emitPalette ? _COMMAND_PALETTE : _COMMAND_FRAME_ONLY);
    pos += 4;

    if (emitPalette) {
      palette.CopyTo(result.AsSpan(pos));
      pos += _PALETTE_LENGTH;
    }

    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos), (uint)(coded.Length + 4));
    pos += 4;
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(pos), (uint)indices.Length);
    pos += 4;

    coded.CopyTo(result.AsSpan(pos));

    packet = new(
      StreamIndex: this._requested.Index,
      Data: result,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: emitPalette);
    return true;
  }

  public MediaStreamInfo DescribeStream()
    => this._stream ??= new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _TAG,
      Handler = _TAG,
      TimeBase = this._requested.TimeBase.IsKnown ? this._requested.TimeBase : new Rational(1, 14),
      FrameRate = this._requested.FrameRate.IsKnown ? this._requested.FrameRate : new Rational(14, 1),
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      CodecPrivateData = _CANONICAL_HISTOGRAM,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };

  private static byte[] _BuildCanonicalHistogram() {
    var table = new byte[_HUFFMAN_TABLE_LENGTH];
    for (var prev = 0; prev < _TOKENS; ++prev) {
      var row = prev * _TOKENS;
      for (var sym = 0; sym < _TOKENS; ++sym)
        table[row + sym] = sym == prev ? (byte)200 : (byte)1;
    }

    return table;
  }

  private static (uint Bits, int Length)[,] _BuildCodeTable(byte[] histogram) {
    var codes = new (uint Bits, int Length)[_TOKENS, _TOKENS];
    for (var context = 0; context < _TOKENS; ++context) {
      var tree = IdcinHuffmanTree.Build(histogram.AsSpan(context * _TOKENS, _TOKENS));
      _WalkTree(tree, tree.Root, 0u, 0, context, codes);
    }

    return codes;
  }

  private static void _WalkTree(
    IdcinHuffmanTree tree,
    int node,
    uint bits,
    int depth,
    int context,
    (uint Bits, int Length)[,] codes) {
    if (node < _TOKENS) {
      codes[context, node] = (bits, depth);
      return;
    }

    // LSB-first order: bit at position `depth` is 0 for Left, 1 for Right.
    _WalkTree(tree, tree.Left(node), bits, depth + 1, context, codes);
    _WalkTree(tree, tree.Right(node), bits | (1u << depth), depth + 1, context, codes);
  }

  private static byte[] _HuffmanEncode(ReadOnlySpan<byte> pixels) {
    using var ms = new MemoryStream(pixels.Length + 8);
    ulong bitBuffer = 0;
    var bitCount = 0;
    var prev = 0;

    for (var i = 0; i < pixels.Length; ++i) {
      var sym = pixels[i];
      var (bits, length) = _CANONICAL_CODES[prev, sym];
      bitBuffer |= (ulong)bits << bitCount;
      bitCount += length;

      while (bitCount >= 8) {
        ms.WriteByte((byte)(bitBuffer & 0xFF));
        bitBuffer >>= 8;
        bitCount -= 8;
      }

      prev = sym;
    }

    if (bitCount > 0)
      ms.WriteByte((byte)(bitBuffer & 0xFF));

    return ms.ToArray();
  }

  private static (byte[] Palette, byte[] Indices) _QuantiseFrame(RawImage frame) {
    var pixelCount = frame.Width * frame.Height;
    if (frame.Format == PixelFormat.Indexed8 && frame.Palette is { Length: >= 3 } && frame.PixelData.Length >= pixelCount) {
      var pal = new byte[_PALETTE_LENGTH];
      frame.Palette.AsSpan(0, Math.Min(_PALETTE_LENGTH, frame.Palette.Length)).CopyTo(pal);
      _EnsureEightBitPaletteDisambiguation(pal);
      var idxCopy = new byte[pixelCount];
      frame.PixelData.AsSpan(0, pixelCount).CopyTo(idxCopy);
      return (pal, idxCopy);
    }

    var rgb = frame.ToRgb24();
    var unique = new Dictionary<int, byte>(256);
    var customPal = new byte[_PALETTE_LENGTH];
    var indices = new byte[pixelCount];
    var overflow = false;

    for (var p = 0; p < pixelCount; ++p) {
      var r = rgb[p * 3];
      var g = rgb[p * 3 + 1];
      var b = rgb[p * 3 + 2];
      var key = (r << 16) | (g << 8) | b;
      if (!unique.TryGetValue(key, out var slot)) {
        // Reserve slot 255 as sentinel if needed to prevent all-dark palettes (max <= 63) from being mistaken for 6-bit VGA.
        if (unique.Count >= 255) {
          overflow = true;
          break;
        }
        slot = (byte)unique.Count;
        unique[key] = slot;
        customPal[slot * 3] = r;
        customPal[slot * 3 + 1] = g;
        customPal[slot * 3 + 2] = b;
      }

      indices[p] = slot;
    }

    if (!overflow) {
      _EnsureEightBitPaletteDisambiguation(customPal);
      return (customPal, indices);
    }

    // Uniform 6x7x6 RGB cube + 4 grayscale entries (256 entries, 8-bit RGB).
    var cubePal = new byte[_PALETTE_LENGTH];
    var s = 0;
    for (var r = 0; r < 6; ++r)
      for (var g = 0; g < 7; ++g)
        for (var b = 0; b < 6; ++b) {
          cubePal[s * 3] = (byte)(r * 255 / 5);
          cubePal[s * 3 + 1] = (byte)(g * 255 / 6);
          cubePal[s * 3 + 2] = (byte)(b * 255 / 5);
          ++s;
        }
    for (var i = 0; i < 4; ++i) {
      var gray = (byte)(i * 255 / 3);
      cubePal[s * 3] = gray;
      cubePal[s * 3 + 1] = gray;
      cubePal[s * 3 + 2] = gray;
      ++s;
    }

    var cache = new Dictionary<int, byte>(256);
    for (var p = 0; p < pixelCount; ++p) {
      var r = rgb[p * 3];
      var g = rgb[p * 3 + 1];
      var b = rgb[p * 3 + 2];
      var key = (r << 16) | (g << 8) | b;
      if (!cache.TryGetValue(key, out var best)) {
        var bestDist = int.MaxValue;
        best = 0;
        for (var i = 0; i < 256; ++i) {
          var dr = r - cubePal[i * 3];
          var dg = g - cubePal[i * 3 + 1];
          var db = b - cubePal[i * 3 + 2];
          var dist = dr * dr + dg * dg + db * db;
          if (dist < bestDist) {
            bestDist = dist;
            best = (byte)i;
            if (dist == 0)
              break;
          }
        }
        cache[key] = best;
      }

      indices[p] = best;
    }

    return (cubePal, indices);
  }

  /// <summary>
  /// Both <see cref="IdcinVideoDecoder"/> and FFmpeg treat a 768-byte palette whose every byte is &lt;= 63
  /// as 6-bit VGA and scale it up by 4x. Setting unused entry 255 to 255 when all entries are dark keeps
  /// 8-bit palettes unambiguously 8-bit.
  /// </summary>
  private static void _EnsureEightBitPaletteDisambiguation(byte[] palette) {
    for (var i = 0; i < _PALETTE_LENGTH; ++i)
      if (palette[i] > 63)
        return;

    palette[255 * 3] = 255;
    palette[255 * 3 + 1] = 255;
    palette[255 * 3 + 2] = 255;
  }
}
