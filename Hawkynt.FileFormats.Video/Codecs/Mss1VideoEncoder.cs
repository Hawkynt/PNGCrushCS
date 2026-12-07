using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Microsoft Screen 1 / Windows Media Video V7 Screen (<c>MSS1</c>) using MSS1's adaptive
/// arithmetic coder, four-neighbour pixel context models, move-to-front colour cache, and persistent
/// interframe rectangle reuse.
/// </summary>
/// <remarks>
/// Adaptive probability models, cache updates, and arithmetic range normalisation mirror
/// <see cref="Mss1VideoDecoder"/> and FFmpeg's LGPL-2.1-or-later <c>libavcodec/mss1.c</c> and
/// <c>libavcodec/mss12.c</c>. Lossless for 8-bit palettised inputs; truecolour inputs are quantised to
/// a 256-colour palette.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Mss1VideoEncoder : IVideoCodecEncoder<Mss1VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MSS1");
  private static readonly int[] _SecondaryOrderSizes = [1, 7, 6, 1];
  private const int _AdaptiveThreshold = -1;
  private const int _LowThreshold = 15;
  private const int _HighThreshold = 50;
  private const int _FreeColours = 256;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _palette = new byte[256 * 3];
  private readonly byte[] _picture;
  private readonly _SliceContext _slice = new(256);
  private bool _hasKeyframe;
  private MediaStreamInfo? _stream;

  private Mss1VideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    this._picture = new byte[checked(stream.Width * stream.Height)];
    _BuildUniformPalette(this._palette);
  }

  public static string CodecName => Mss1VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static Mss1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MSS1 can only encode a video stream.");
    if (stream.Width is <= 0 or > 4096 || stream.Height is <= 0 or > 4096)
      throw new NotSupportedException($"MSS1 supports 1..4096 dimensions; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"MSS1 geometry is {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var framePalette = new byte[256 * 3];
    byte[] topDownIndices;
    if (frame.Format == PixelFormat.Indexed8 && frame.Palette is { Length: >= 3 }) {
      var copyLen = Math.Min(framePalette.Length, frame.Palette.Length);
      frame.Palette.AsSpan(0, copyLen).CopyTo(framePalette);
      topDownIndices = new byte[this._picture.Length];
      frame.PixelData.AsSpan(0, topDownIndices.Length).CopyTo(topDownIndices);
    } else {
      _BuildUniformPalette(framePalette);
      topDownIndices = _QuantizeToUniformPalette(frame.ToRgb24(), this._width, this._height);
    }

    // MSS1 addresses its internal palette surface bottom-up.
    var bottomUp = new byte[this._picture.Length];
    for (var displayY = 0; displayY < this._height; ++displayY) {
      var codedY = this._height - 1 - displayY;
      topDownIndices.AsSpan(displayY * this._width, this._width)
        .CopyTo(bottomUp.AsSpan(codedY * this._width, this._width));
    }

    var paletteChanged = !this._hasKeyframe || !framePalette.AsSpan().SequenceEqual(this._palette);
    var isKeyFrame = !this._hasKeyframe || paletteChanged;

    var coder = new _ArithmeticEncoder();
    if (isKeyFrame) {
      coder.PutBit(0); // keyframe
      this._slice.Reset();
      framePalette.CopyTo(this._palette, 0);
      if (!this._hasKeyframe)
        this._stream = null;

      // Write all 256 palette entries into the free-colour slots (indices 0..255).
      coder.PutNumber(256, _FreeColours + 1);
      for (var i = 0; i < 256 * 3; ++i)
        coder.PutBits(framePalette[i], 8);

      this._EncodeIntraRect(coder, bottomUp, 0, 0, this._width, this._height);
    } else {
      coder.PutBit(1); // interframe
      this._EncodeInterRect(coder, bottomUp, 0, 0, this._width, this._height);
    }

    bottomUp.CopyTo(this._picture, 0);
    this._hasKeyframe = true;

    packet = new(
      StreamIndex: this._requested.Index,
      Data: coder.Finish(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._stream != null)
      return this._stream;

    const int extraSize = 52 + 256 * 3;
    var format = new byte[BitmapInfoHeader.StructSize + extraSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: this._width,
      Height: this._height,
      Planes: 1,
      BitsPerPixel: 8,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: checked(this._width * this._height),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(format);

    var extra = format.AsSpan(BitmapInfoHeader.StructSize);
    BinaryPrimitives.WriteUInt32BigEndian(extra[0..4], extraSize);
    BinaryPrimitives.WriteUInt32BigEndian(extra[4..8], 0); // MSS1 header version 0
    BinaryPrimitives.WriteUInt32BigEndian(extra[12..16], checked((uint)this._width));
    BinaryPrimitives.WriteUInt32BigEndian(extra[16..20], checked((uint)this._height));
    BinaryPrimitives.WriteUInt32BigEndian(extra[20..24], checked((uint)this._width));
    BinaryPrimitives.WriteUInt32BigEndian(extra[24..28], checked((uint)this._height));
    BinaryPrimitives.WriteUInt32BigEndian(extra[48..52], _FreeColours);
    this._palette.CopyTo(extra[52..]);

    return this._stream = new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      CodecPrivateData = format,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private void _EncodeIntraRect(_ArithmeticEncoder coder, byte[] pixels, int x, int y, int width, int height) {
    coder.PutModelSymbol(this._slice.SplitMode, 2); // SPLIT_NONE
    this._EncodeIntraRegion(coder, pixels, x, y, width, height);
  }

  private void _EncodeInterRect(_ArithmeticEncoder coder, byte[] pixels, int x, int y, int width, int height) {
    coder.PutModelSymbol(this._slice.SplitMode, 2); // SPLIT_NONE
    if (this._RectUnchanged(pixels, x, y, width, height)) {
      coder.PutModelSymbol(this._slice.InterRegion, 0);
      _EncodePixel(coder, this._slice.InterPixels, 0x02, ReadOnlySpan<byte>.Empty);
      return;
    }

    coder.PutModelSymbol(this._slice.InterRegion, 0);
    _EncodePixel(coder, this._slice.InterPixels, 0x00, ReadOnlySpan<byte>.Empty);
    this._EncodeIntraRegion(coder, pixels, x, y, width, height);
  }

  private void _EncodeIntraRegion(_ArithmeticEncoder coder, byte[] pixels, int x, int y, int width, int height) {
    var first = pixels[y * this._width + x];
    var solid = true;
    for (var row = y; row < y + height && solid; ++row) {
      var span = pixels.AsSpan(row * this._width + x, width);
      for (var i = 0; i < width; ++i)
        if (span[i] != first) {
          solid = false;
          break;
        }
    }

    if (solid) {
      coder.PutModelSymbol(this._slice.IntraRegion, 0);
      _EncodePixel(coder, this._slice.IntraPixels, first, ReadOnlySpan<byte>.Empty);
      return;
    }

    coder.PutModelSymbol(this._slice.IntraRegion, 1);
    for (var localY = 0; localY < height; ++localY)
      for (var localX = 0; localX < width; ++localX) {
        var pixel = pixels[(y + localY) * this._width + x + localX];
        if (localX == 0 && localY == 0)
          _EncodePixel(coder, this._slice.IntraPixels, pixel, ReadOnlySpan<byte>.Empty);
        else
          this._EncodePixelInContext(
            coder, this._slice.IntraPixels, pixels,
            x + localX, y + localY, localX, localY, localX + 1 < width, pixel);
      }
  }

  private bool _RectUnchanged(byte[] pixels, int x, int y, int width, int height) {
    for (var row = y; row < y + height; ++row) {
      var offset = row * this._width + x;
      if (!pixels.AsSpan(offset, width).SequenceEqual(this._picture.AsSpan(offset, width)))
        return false;
    }

    return true;
  }

  private void _EncodePixelInContext(
    _ArithmeticEncoder coder,
    _PixelContext context,
    byte[] source,
    int absoluteX,
    int absoluteY,
    int localX,
    int localY,
    bool hasRight,
    byte pixel) {
    Span<byte> neighbours = stackalloc byte[4];
    if (localY == 0) {
      neighbours.Fill(source[absoluteY * this._width + absoluteX - 1]);
    } else {
      var top = source[(absoluteY - 1) * this._width + absoluteX];
      neighbours[1] = top;
      if (localX == 0) {
        neighbours[0] = top;
        neighbours[3] = top;
      } else {
        neighbours[0] = source[(absoluteY - 1) * this._width + absoluteX - 1];
        neighbours[3] = source[absoluteY * this._width + absoluteX - 1];
      }

      neighbours[2] = hasRight
        ? source[(absoluteY - 1) * this._width + absoluteX + 1]
        : top;
    }

    var sub = 0;
    if (localX >= 2 && source[absoluteY * this._width + absoluteX - 2] == neighbours[3])
      sub = 1;
    if (localY >= 2 && source[(absoluteY - 2) * this._width + absoluteX] == neighbours[1])
      sub |= 2;

    Span<byte> references = stackalloc byte[4];
    var referenceCount = 1;
    references[0] = neighbours[0];
    for (var i = 1; i < 4; ++i) {
      var seen = false;
      for (var j = 0; j < referenceCount; ++j)
        if (references[j] == neighbours[i]) {
          seen = true;
          break;
        }
      if (!seen)
        references[referenceCount++] = neighbours[i];
    }

    var layer = referenceCount switch {
      1 => 0,
      2 => _TwoNeighbourLayer(neighbours),
      3 => _ThreeNeighbourLayer(neighbours),
      _ => 14,
    };

    var match = -1;
    for (var i = 0; i < referenceCount; ++i)
      if (references[i] == pixel) {
        match = i;
        break;
      }

    if (match >= 0) {
      coder.PutModelSymbol(context.Secondary[layer, sub], match);
    } else {
      coder.PutModelSymbol(context.Secondary[layer, sub], referenceCount);
      _EncodePixel(coder, context, pixel, references[..referenceCount]);
    }
  }

  private static void _EncodePixel(
    _ArithmeticEncoder coder,
    _PixelContext context,
    byte pixel,
    ReadOnlySpan<byte> excludedNeighbours) {
    // Check if pixel is reachable within the first context.SymbolCount non-excluded cache entries.
    var cacheIndex = -1;
    var nonExcludedPos = 0;
    for (var i = 0; i < context.CacheSize; ++i) {
      var excluded = false;
      foreach (var n in excludedNeighbours)
        if (context.Cache[i] == n) {
          excluded = true;
          break;
        }

      if (excluded)
        continue;

      if (nonExcludedPos >= context.SymbolCount)
        break;

      if (context.Cache[i] == pixel) {
        cacheIndex = i;
        break;
      }

      ++nonExcludedPos;
    }

    if (cacheIndex >= 0) {
      coder.PutModelSymbol(context.CacheModel, nonExcludedPos);
    } else {
      coder.PutModelSymbol(context.CacheModel, context.SymbolCount);
      coder.PutModelSymbol(context.FullModel, pixel);
      cacheIndex = 0;
      while (cacheIndex < context.CacheSize - 1 && context.Cache[cacheIndex] != pixel)
        ++cacheIndex;
    }

    if (cacheIndex != 0) {
      for (var i = cacheIndex; i > 0; --i)
        context.Cache[i] = context.Cache[i - 1];
      context.Cache[0] = pixel;
    }
  }

  private static int _TwoNeighbourLayer(ReadOnlySpan<byte> neighbours) {
    if (neighbours[1] == neighbours[0]) {
      if (neighbours[2] == neighbours[0])
        return 1;
      return neighbours[3] == neighbours[0] ? 2 : 3;
    }
    if (neighbours[2] == neighbours[0])
      return neighbours[3] == neighbours[0] ? 4 : 5;
    return neighbours[3] == neighbours[0] ? 6 : 7;
  }

  private static int _ThreeNeighbourLayer(ReadOnlySpan<byte> neighbours) {
    if (neighbours[1] == neighbours[0])
      return 8;
    if (neighbours[2] == neighbours[0])
      return 9;
    if (neighbours[3] == neighbours[0])
      return 10;
    if (neighbours[2] == neighbours[1])
      return 11;
    return neighbours[1] == neighbours[3] ? 12 : 13;
  }

  private static void _BuildUniformPalette(byte[] palette) {
    var idx = 0;
    for (var r = 0; r < 6; ++r)
      for (var g = 0; g < 6; ++g)
        for (var b = 0; b < 6; ++b) {
          palette[idx * 3] = (byte)(r * 51);
          palette[idx * 3 + 1] = (byte)(g * 51);
          palette[idx * 3 + 2] = (byte)(b * 51);
          ++idx;
        }

    for (var i = 0; i < 40; ++i) {
      var g = (byte)(i * 255 / 39);
      palette[idx * 3] = g;
      palette[idx * 3 + 1] = g;
      palette[idx * 3 + 2] = g;
      ++idx;
    }
  }

  private static byte[] _QuantizeToUniformPalette(byte[] rgb24, int width, int height) {
    var count = checked(width * height);
    var indices = new byte[count];
    for (var i = 0; i < count; ++i) {
      var r = (rgb24[i * 3] * 5 + 127) / 255;
      var g = (rgb24[i * 3 + 1] * 5 + 127) / 255;
      var b = (rgb24[i * 3 + 2] * 5 + 127) / 255;
      indices[i] = (byte)(r * 36 + g * 6 + b);
    }

    return indices;
  }

  private sealed class _SliceContext {
    internal readonly _Model IntraRegion = new(2, _AdaptiveThreshold);
    internal readonly _Model InterRegion = new(2, _AdaptiveThreshold);
    internal readonly _Model Pivot = new(3, _LowThreshold);
    internal readonly _Model EdgeMode = new(2, _HighThreshold);
    internal readonly _Model SplitMode = new(3, _HighThreshold);
    internal readonly _PixelContext IntraPixels;
    internal readonly _PixelContext InterPixels;

    internal _SliceContext(int fullModelSymbols) {
      this.IntraPixels = new(8, fullModelSymbols);
      this.InterPixels = new(2, fullModelSymbols);
      this.Reset();
    }

    internal void Reset() {
      this.IntraRegion.Reset();
      this.InterRegion.Reset();
      this.Pivot.Reset();
      this.EdgeMode.Reset();
      this.SplitMode.Reset();
      this.IntraPixels.Reset();
      this.InterPixels.Reset();
    }
  }

  private sealed class _PixelContext {
    internal readonly int CacheSize;
    internal readonly int SymbolCount;
    internal readonly byte[] Cache = new byte[12];
    internal readonly _Model CacheModel;
    internal readonly _Model FullModel;
    internal readonly _Model[,] Secondary = new _Model[15, 4];

    internal _PixelContext(int symbolCount, int fullModelSymbols) {
      this.CacheSize = symbolCount + 4;
      this.SymbolCount = symbolCount;
      this.CacheModel = new(symbolCount + 1, _LowThreshold);
      this.FullModel = new(fullModelSymbols, _HighThreshold);

      var index = 0;
      for (var order = 0; order < 4; ++order)
        for (var j = 0; j < _SecondaryOrderSizes[order]; ++j, ++index)
          for (var sub = 0; sub < 4; ++sub)
            this.Secondary[index, sub] = new(2 + order, order == 0 ? _AdaptiveThreshold : _LowThreshold);
    }

    internal void Reset() {
      for (var i = 0; i < this.CacheSize; ++i)
        this.Cache[i] = checked((byte)i);
      this.CacheModel.Reset();
      this.FullModel.Reset();
      for (var layer = 0; layer < 15; ++layer)
        for (var sub = 0; sub < 4; ++sub)
          this.Secondary[layer, sub].Reset();
    }
  }

  private sealed class _Model {
    internal readonly int[] Cumulative = new int[257];
    internal readonly int[] Weights = new int[257];
    internal readonly byte[] IndexToSymbol = new byte[257];
    internal readonly int[] SymbolToIndex = new int[256];
    internal readonly int SymbolCount;
    private readonly int _thresholdWeight;
    private int _threshold;

    internal _Model(int symbolCount, int thresholdWeight) {
      this.SymbolCount = symbolCount;
      this._thresholdWeight = thresholdWeight;
      this._threshold = symbolCount * thresholdWeight;
    }

    internal void Reset() {
      for (var i = 0; i <= this.SymbolCount; ++i) {
        this.Weights[i] = 1;
        this.Cumulative[i] = this.SymbolCount - i;
      }
      this.Weights[0] = 0;
      for (var i = 0; i < this.SymbolCount; ++i) {
        this.IndexToSymbol[i + 1] = checked((byte)i);
        this.SymbolToIndex[i] = i + 1;
      }
    }

    internal void Update(int value) {
      if (this.Weights[value] == this.Weights[value - 1]) {
        var first = value;
        while (this.Weights[first - 1] == this.Weights[value])
          --first;
        if (first != value) {
          var symVal = this.IndexToSymbol[value];
          var symFirst = this.IndexToSymbol[first];
          this.IndexToSymbol[value] = symFirst;
          this.IndexToSymbol[first] = symVal;
          this.SymbolToIndex[symVal] = first;
          this.SymbolToIndex[symFirst] = value;
          value = first;
        }
      }

      ++this.Weights[value];
      for (var i = value - 1; i >= 0; --i)
        ++this.Cumulative[i];
      this._Rescale();
    }

    private void _Rescale() {
      if (this._thresholdWeight == _AdaptiveThreshold) {
        var denominator = 2 * this.Weights[this.SymbolCount] - 1;
        var threshold = ((denominator >> 1) + 4 * this.Cumulative[0]) / denominator;
        this._threshold = Math.Min(threshold, 0x3FFF);
      }

      while (this.Cumulative[0] > this._threshold) {
        var cumulative = 0;
        for (var i = this.SymbolCount; i >= 0; --i) {
          this.Cumulative[i] = cumulative;
          this.Weights[i] = (this.Weights[i] + 1) >> 1;
          cumulative += this.Weights[i];
        }
      }
    }
  }

  /// <summary>Exact MSB-first 16-bit arithmetic encoder paired with <see cref="Mss1VideoDecoder"/>.</summary>
  private sealed class _ArithmeticEncoder {
    private readonly List<byte> _bytes = [];
    private byte _curByte;
    private int _bitCount;
    private int _low;
    private int _high = 0xFFFF;
    private int _pending;

    internal void PutBit(int bit) {
      var range = this._high - this._low + 1;
      if (bit != 0)
        this._low += range >> 1;
      else
        this._high = this._low + (range >> 1) - 1;
      this._Normalise();
    }

    internal void PutBits(int value, int count) {
      var range = this._high - this._low + 1;
      var probability = range * value;
      this._high = ((probability + range) >> count) + this._low - 1;
      this._low += probability >> count;
      this._Normalise();
    }

    internal void PutNumber(int value, int modulus) {
      var range = this._high - this._low + 1;
      var probability = range * value;
      this._high = (probability + range) / modulus + this._low - 1;
      this._low += probability / modulus;
      this._Normalise();
    }

    internal void PutModelSymbol(_Model model, int symbol) {
      var index = model.SymbolToIndex[symbol];
      var range = this._high - this._low + 1;
      var total = model.Cumulative[0];
      this._high = range * model.Cumulative[index - 1] / total + this._low - 1;
      this._low += range * model.Cumulative[index] / total;
      model.Update(index);
      this._Normalise();
    }

    internal byte[] Finish() {
      // Emit a point strictly inside [low, high] and pad with 2 trailing zero bytes so the decoder
      // never hits its 16-bit overread limit.
      ++this._pending;
      this._EmitBitWithPending(this._low < 0x4000 ? 0 : 1);
      if (this._bitCount > 0) {
        this._bytes.Add((byte)(this._curByte << (8 - this._bitCount)));
        this._curByte = 0;
        this._bitCount = 0;
      }

      this._bytes.Add(0);
      this._bytes.Add(0);
      return [.. this._bytes];
    }

    private void _Normalise() {
      while (true) {
        if (this._high < 0x8000) {
          this._EmitBitWithPending(0);
        } else if (this._low >= 0x8000) {
          this._EmitBitWithPending(1);
          this._low -= 0x8000;
          this._high -= 0x8000;
        } else if (this._low >= 0x4000 && this._high < 0xC000) {
          ++this._pending;
          this._low -= 0x4000;
          this._high -= 0x4000;
        } else {
          return;
        }

        this._low <<= 1;
        this._high = (this._high << 1) | 1;
      }
    }

    private void _EmitBitWithPending(int bit) {
      this._WriteBit(bit);
      while (this._pending > 0) {
        this._WriteBit(bit ^ 1);
        --this._pending;
      }
    }

    private void _WriteBit(int bit) {
      this._curByte = (byte)((this._curByte << 1) | (bit & 1));
      if (++this._bitCount == 8) {
        this._bytes.Add(this._curByte);
        this._curByte = 0;
        this._bitCount = 0;
      }
    }
  }
}
