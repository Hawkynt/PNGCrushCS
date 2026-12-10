using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Selects the entropy payload mode written by <see cref="MvhaVideoEncoder"/>.</summary>
public enum MvhaCompressionMode {

  /// <summary>Tries both <c>LZYV</c> (zlib) and <c>HUFY</c> (Huffman) and emits whichever is smaller.</summary>
  Auto = 0,

  /// <summary>Writes zlib-compressed median-predicted residual planes (<c>LZYV</c>).</summary>
  Zlib = 1,

  /// <summary>Writes Huffman-coded median-predicted residual planes (<c>HUFY</c>).</summary>
  Huffman = 2,
}

/// <summary>Encodes the MidiVid Archive Codec (<c>MVHA</c>) in both its zlib (<c>LZYV</c>) and Huffman (<c>HUFY</c>) modes.</summary>
/// <remarks>
/// Inverse of <see cref="MvhaVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/mvha.c</c> decoder.
/// <para/>
/// Planes are stored bottom-up as YUV 4:2:2, left-predicted on the first coded row and median-predicted
/// on subsequent rows. The resulting residual planes are compressed either as a zlib stream
/// (<c>LZYV</c>) or with an explicit per-frame canonical Huffman tree rebuilt from symbol counts
/// (<c>HUFY</c>). Every frame is intra-coded.
/// <para/>
/// <see cref="PixelFormat.Yuv422P8"/> input is preserved sample for sample. Other formats are
/// converted through the package's shared YUV 4:2:2 path. Odd widths are refused by name.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MvhaVideoEncoder : IVideoCodecEncoder<MvhaVideoEncoder> {

  private const uint _LZYV = (uint)'L' | ((uint)'Z' << 8) | ((uint)'Y' << 16) | ((uint)'V' << 24);
  private const uint _HUFY = (uint)'H' | ((uint)'U' << 8) | ((uint)'F' << 16) | ((uint)'Y' << 24);
  private const int _MAX_HUFFMAN_CODE_BITS = 31;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MVHA");

  private readonly MediaStreamInfo _stream;
  private readonly PackedYuv422Packing _packing;
  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;
  private readonly int _planeBytes;
  private readonly MvhaCompressionMode _mode;

  private MvhaVideoEncoder(MediaStreamInfo stream, PackedYuv422Packing packing, MvhaCompressionMode mode) {
    this._packing = packing;
    this._width = stream.Width;
    this._height = stream.Height;
    this._chromaWidth = stream.Width / 2;
    this._planeBytes = checked(stream.Width * stream.Height + 2 * this._chromaWidth * stream.Height);
    this._mode = mode;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 16,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "MidiVid Archive Codec";

  public static CodecTag Codec => _Tag;

  public static MvhaVideoEncoder Create(MediaStreamInfo stream) => Create(stream, MvhaCompressionMode.Auto);

  /// <summary>Creates an MVHA encoder configured for a specific payload mode (<see cref="MvhaCompressionMode"/>).</summary>
  public static MvhaVideoEncoder Create(MediaStreamInfo stream, MvhaCompressionMode mode) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MVHA can only encode a video stream.");
    if (!Enum.IsDefined(mode))
      throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown MVHA compression mode.");

    var packing = PackedYuv422Packing.For(stream, PackedYuv422Order.LumaCbLumaCr, "MVHA");
    if ((long)stream.Width * stream.Height * 2 > int.MaxValue)
      throw new InvalidDataException($"MVHA stream {stream.Index} is too large to hold in one managed frame.");

    return new(stream, packing, mode);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"MVHA geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException(
        "The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var planes = this._packing.PlanesOf(frame);
    var yLength = this._width * this._height;
    var chromaLength = this._chromaWidth * this._height;

    var residuals = new byte[this._planeBytes];
    _FlipAndPredictPlane(planes.AsSpan(0, yLength), this._width, this._height, residuals.AsSpan(0, yLength));
    _FlipAndPredictPlane(planes.AsSpan(yLength, chromaLength), this._chromaWidth, this._height, residuals.AsSpan(yLength, chromaLength));
    _FlipAndPredictPlane(planes.AsSpan(yLength + chromaLength, chromaLength), this._chromaWidth, this._height, residuals.AsSpan(yLength + chromaLength, chromaLength));

    uint type;
    byte[] payload;
    switch (this._mode) {
      case MvhaCompressionMode.Zlib:
        type = _LZYV;
        payload = _CompressZlib(residuals);
        break;
      case MvhaCompressionMode.Huffman:
        if (!_TryCompressHuffman(residuals, out payload!))
          throw new NotSupportedException(
            "MVHA Huffman tree depth exceeded the 31-bit code limit for this frame; use Zlib or Auto mode.");
        type = _HUFY;
        break;
      default: {
        var zlibPayload = _CompressZlib(residuals);
        if (_TryCompressHuffman(residuals, out var huffmanPayload) && huffmanPayload.Length < zlibPayload.Length) {
          type = _HUFY;
          payload = huffmanPayload;
        } else {
          type = _LZYV;
          payload = zlibPayload;
        }
        break;
      }
    }

    var packetBytes = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt32BigEndian(packetBytes, type);
    BinaryPrimitives.WriteUInt32LittleEndian(packetBytes.AsSpan(4), checked((uint)payload.Length));
    payload.CopyTo(packetBytes.AsSpan(8));

    packet = new(
      this._stream.Index,
      packetBytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private static void _FlipAndPredictPlane(ReadOnlySpan<byte> topDown, int width, int height, Span<byte> residuals) {
    if (width == 0 || height == 0)
      return;

    var bottomUp = new byte[width * height];
    for (var codedRow = 0; codedRow < height; ++codedRow)
      topDown.Slice((height - 1 - codedRow) * width, width).CopyTo(bottomUp.AsSpan(codedRow * width, width));

    residuals[0] = bottomUp[0];
    for (var x = 1; x < width; ++x)
      residuals[x] = unchecked((byte)(bottomUp[x] - bottomUp[x - 1]));

    for (var row = 1; row < height; ++row) {
      var rowAt = row * width;
      var aboveAt = rowAt - width;
      residuals[rowAt] = unchecked((byte)(bottomUp[rowAt] - bottomUp[aboveAt]));
      for (var x = 1; x < width; ++x) {
        var left = bottomUp[rowAt + x - 1];
        var above = bottomUp[aboveAt + x];
        var aboveLeft = bottomUp[aboveAt + x - 1];
        var gradient = (left + above - aboveLeft) & 0xFF;
        var prediction = _Median(left, above, gradient);
        residuals[rowAt + x] = unchecked((byte)(bottomUp[rowAt + x] - prediction));
      }
    }
  }

  private static byte[] _CompressZlib(ReadOnlySpan<byte> data) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(data);
    return output.ToArray();
  }

  private static bool _TryCompressHuffman(ReadOnlySpan<byte> residuals, out byte[] payload) {
    var counts = new int[256];
    var maxCount = 0;
    for (var i = 0; i < residuals.Length; ++i) {
      var c = ++counts[residuals[i]];
      if (c > maxCount)
        maxCount = c;
    }

    var firstSymbol = -1;
    var lastSymbol = -1;
    var symbolCount = 0;
    for (var s = 0; s < 256; ++s) {
      if (counts[s] == 0)
        continue;
      if (firstSymbol < 0)
        firstSymbol = s;
      lastSymbol = s;
      ++symbolCount;
    }

    var bits = new MsbBitWriter(residuals.Length);
    bits.WriteBits(0, 24);

    if (symbolCount == 1) {
      // Single-symbol MVHA tree adds 1 (mod 256) to the stored symbol and encodes every sample as a single 1-bit.
      bits.WriteBits(unchecked((byte)(firstSymbol - 1)), 8);
      bits.WriteBits(0, 8);
      bits.WriteBit(0);
      bits.WriteBits(1, 3);
      for (var i = 0; i < residuals.Length; ++i)
        bits.WriteBit(1);
      payload = bits.ToArray();
      return true;
    }

    var scaled = new uint[256];
    var symbols = new byte[symbolCount];
    var probabilities = new uint[symbolCount];
    var idx = 0;
    for (var s = firstSymbol; s <= lastSymbol; ++s) {
      if (counts[s] == 0)
        continue;
      var prob = maxCount <= 4095
        ? (uint)counts[s]
        : Math.Max(1u, (uint)((long)counts[s] * 4095 / maxCount));
      scaled[s] = prob;
      symbols[idx] = (byte)s;
      probabilities[idx] = prob;
      ++idx;
    }

    if (!_TryBuildCodes(symbols, probabilities, out var codes, out var lengths)) {
      payload = [];
      return false;
    }

    bits.WriteBits((uint)firstSymbol, 8);
    bits.WriteBits((uint)(symbolCount - 1), 8);
    for (var s = firstSymbol; s <= lastSymbol; ++s) {
      var prob = scaled[s];
      if (prob == 0) {
        bits.WriteBit(0);
        bits.WriteBits(0, 3);
      } else if (prob <= 7) {
        bits.WriteBit(0);
        bits.WriteBits(prob, 3);
      } else {
        bits.WriteBit(1);
        bits.WriteBits(prob, 12);
      }
    }

    for (var i = 0; i < residuals.Length; ++i) {
      var sym = residuals[i];
      bits.WriteBits(codes[sym], lengths[sym]);
    }

    payload = bits.ToArray();
    return true;
  }

  private static bool _TryBuildCodes(
    ReadOnlySpan<byte> symbols,
    ReadOnlySpan<uint> probabilities,
    out uint[] codes,
    out int[] lengths
  ) {
    codes = new uint[256];
    lengths = new int[256];

    var nodes = new Node[symbols.Length * 2];
    for (var i = 0; i < symbols.Length; ++i)
      nodes[i] = new(probabilities[i], symbols[i], -1, -1);

    var current = symbols.Length;
    while (true) {
      nodes[current] = new(uint.MaxValue, -1, -1, -1);
      var first = current;
      var second = current;
      for (var candidate = 0; candidate < current; ++candidate) {
        var value = nodes[candidate].Count;
        if (value == 0 || value >= nodes[first].Count)
          continue;

        if (value >= nodes[second].Count) {
          first = candidate;
        } else {
          first = second;
          second = candidate;
        }
      }

      if (first == current)
        break;

      var a = nodes[second].Count;
      var b = nodes[first].Count;
      nodes[second].Count = 0;
      nodes[first].Count = 0;
      nodes[current] = new(a + b, -1, first, second);
      ++current;
    }

    var root = current - 1;
    var stack = new Stack<(int Node, uint Code, int Depth)>();
    stack.Push((root, 0u, 0));
    while (stack.Count > 0) {
      var (nodeIndex, code, depth) = stack.Pop();
      ref readonly var node = ref nodes[nodeIndex];
      if (node.Symbol >= 0) {
        if (depth > _MAX_HUFFMAN_CODE_BITS)
          return false;
        codes[node.Symbol] = code;
        lengths[node.Symbol] = depth;
        continue;
      }

      // Decoder selects Left on coded 1 and Right on coded 0.
      stack.Push((node.Left, (code << 1) | 1u, depth + 1));
      stack.Push((node.Right, code << 1, depth + 1));
    }

    return true;
  }

  private static int _Median(int a, int b, int c) {
    if (a > b)
      (a, b) = (b, a);
    if (c < a)
      return a;
    if (c > b)
      return b;
    return c;
  }

  private struct Node(uint count, int symbol, int left, int right) {
    internal uint Count = count;
    internal readonly int Symbol = symbol;
    internal readonly int Left = left;
    internal readonly int Right = right;
  }

  private sealed class MsbBitWriter {
    private readonly List<byte> _bytes;
    private int _position;

    internal MsbBitWriter(int initialCapacity) => this._bytes = new(Math.Max(16, initialCapacity));

    internal void WriteBit(int bit) => this.WriteBits((uint)bit, 1);

    internal void WriteBits(uint value, int count) {
      for (var bit = count - 1; bit >= 0; --bit) {
        var byteIndex = this._position >> 3;
        if (byteIndex == this._bytes.Count)
          this._bytes.Add(0);
        if (((value >> bit) & 1) != 0)
          this._bytes[byteIndex] |= (byte)(1 << (7 - (this._position & 7)));
        ++this._position;
      }
    }

    internal byte[] ToArray() => [.. this._bytes];
  }
}
