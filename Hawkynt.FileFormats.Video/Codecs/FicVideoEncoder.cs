using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Mirillis FIC (<c>FICV</c>): the picture as slices of 8x8 DCT-coded blocks through the
/// high-quality matrix, with skip blocks where the picture before it already holds a block at least
/// as well, and skip frames where nothing changed.
/// </summary>
/// <remarks>
/// <b>What it writes.</b> The simplest legal variant of the packet <see cref="FicVideoDecoder"/> reads:
/// the twenty-seven-byte header, no cursor region, a big-endian table of the slices' start offsets and
/// the slices' coded data. Every block is a skip bit, or a seven-bit coefficient count and that many
/// signed Exp-Golomb levels in zigzag order. The levels come from a conventional floating-point forward
/// DCT at the scale the format's inverse expects — its DC is eight times the block's mean, there is no
/// level shift — divided by the high-quality matrix and rounded. No exact inverse of the format's
/// fixed-point transform is needed: the encoder runs that transform itself, the very one the decoder
/// runs, so the picture it keeps as the reference is the one every decoder rebuilds.
/// <para/>
/// <b>Skips.</b> A block is skipped when the picture before it is no farther from the source block
/// than the coded block would be; a picture where every block skips goes out as a skip frame, the
/// thirty-one-byte packet that hands back the picture before it. The first picture, and one every
/// sixty after it, codes every block, so a reader can start there: a packet without skip blocks is a
/// key frame, as FFmpeg marks it.
/// <para/>
/// <b>Header fields no decoder reads.</b> Besides the magic, the slice count, the skip-frame flag, the
/// matrix selector and the cursor-region size the decoder uses, the header carries fields that both
/// public films fill the same way and that FFmpeg ignores: the packet's own length as a big-endian
/// word at offset seven, the count of 8x8 luma blocks on the aligned grid as a big-endian 24-bit value
/// at fourteen, the picture's width and height as big-endian 16-bit values at eighteen and twenty, and
/// the frame rate in whole frames per second at twenty-two. They are written the same way here, read
/// off the FATE <c>fic-partial-2MB.avi</c> and <c>samples.ffmpeg.org</c>'s <c>ficv.avi</c> films.
/// <para/>
/// <b>Slices.</b> One slice per 256 aligned rows, at least one; the bands follow the decoder's own
/// geometry, so the last slice takes what the others leave. The slice count the vendor's encoder picks
/// is unknown — the two public films use four for 768 rows and two for 512 — and any count is legal.
/// Every slice ends in one byte of padding, because a decoder refuses to start a block with fewer than
/// eight bits left.
/// <para/>
/// <b>Not written.</b> The cursor sprite (a writer has no cursor to record) and the low-quality matrix.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class FicVideoEncoder : IVideoCodecEncoder<FicVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FICV");

  private const int _HeaderSize = 27;
  private const int _KeyFrameInterval = 60;
  private const int _MaxLevel = 2048;

  /// <summary>cos((2x + 1)uπ/16) scaled by the DCT's C(u)/2, indexed [u * 8 + x].</summary>
  private static readonly double[] _Basis = _BuildBasis();

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _alignedWidth;
  private readonly int _alignedHeight;
  private readonly int _sliceCount;
  private readonly int _sliceHeight;
  private readonly byte _frameRate;

  private readonly byte[][] _source;
  private readonly byte[][] _reference;
  private readonly int[] _strides;

  private readonly double[] _transform = new double[64];
  private readonly int[] _levels = new int[64];
  private readonly int[] _block = new int[64];
  private readonly byte[] _coded = new byte[64];

  private bool _hasPicture;
  private int _sinceKey;

  private FicVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._alignedWidth = (stream.Width + 15) & ~15;
    this._alignedHeight = (stream.Height + 15) & ~15;

    var bands = this._alignedHeight >> 4;
    this._sliceCount = Math.Clamp(bands / 16, 1, 255);
    var sliceHeight = 16 * bands / this._sliceCount;
    if (sliceHeight % 16 != 0)
      sliceHeight = (sliceHeight - 1) & ~15;
    this._sliceHeight = sliceHeight;

    var rate = stream.FrameRate;
    this._frameRate = rate.IsKnown ? (byte)Math.Clamp(Math.Round(rate.ToDouble()), 0, 255) : (byte)0;

    var chromaWidth = this._alignedWidth / 2;
    var chromaHeight = this._alignedHeight / 2;
    this._strides = [this._alignedWidth, chromaWidth, chromaWidth];
    this._source = [new byte[this._alignedWidth * this._alignedHeight], new byte[chromaWidth * chromaHeight], new byte[chromaWidth * chromaHeight]];
    this._reference = [new byte[this._alignedWidth * this._alignedHeight], new byte[chromaWidth * chromaHeight], new byte[chromaWidth * chromaHeight]];

    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "fic",
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 32, // what both public films state in their BITMAPINFOHEADER
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => FicVideoDecoder.CodecName;

  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) => FicVideoDecoder.Accepts(stream);

  public static FicVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Mirillis FIC can only encode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame can be coded from.");

    // The header states the width and the height as 16-bit words and the luma block count in 24 bits.
    if (stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException(
        $"Mirillis FIC states the picture size in 16-bit words; {stream.Width}x{stream.Height} does not fit.");

    var alignedWidth = (stream.Width + 15L) & ~15L;
    var alignedHeight = (stream.Height + 15L) & ~15L;
    if (alignedWidth / 8 * (alignedHeight / 8) > 0xFFFFFF || alignedWidth * alignedHeight * 3 > int.MaxValue)
      throw new NotSupportedException(
        $"A {stream.Width}x{stream.Height} picture has more 8x8 blocks than a Mirillis FIC header can count.");

    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException(
        $"A Mirillis FIC encoder for {this._width}x{this._height} pictures was handed a {frame.Width}x{frame.Height} "
        + "one, or one without all of its pixel data.");

    var yuv = frame.Format == PixelFormat.Yuv420P8
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, RawImageColorInfo.Bt601Limited);
    this._LoadSource(yuv);

    var key = !this._hasPicture || this._sinceKey >= _KeyFrameInterval - 1;
    var slices = new byte[this._sliceCount][];
    var anyCoded = false;
    var anySkipped = false;
    for (var s = 0; s < this._sliceCount; ++s) {
      var sliceHeight = s == this._sliceCount - 1
        ? (this._height - this._sliceHeight * (this._sliceCount - 1) + 15) & ~15
        : this._sliceHeight;
      slices[s] = this._EncodeSlice(this._sliceHeight * s, sliceHeight, key, ref anyCoded, ref anySkipped);
    }

    this._hasPicture = true;
    if (!anyCoded) {
      // Nothing changed: the skip frame hands the picture before it back whole.
      ++this._sinceKey;
      packet = new(this._stream.Index, this._SkipFramePacket(), PresentationTimestamp: presentationTimestamp,
        DecodeTimestamp: presentationTimestamp, IsKeyFrame: false);
      return true;
    }

    var isKey = !anySkipped;
    this._sinceKey = isKey ? 0 : this._sinceKey + 1;
    packet = new(this._stream.Index, this._Packet(slices), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: isKey);
    return true;
  }

  /// <summary>Copies the picture into the block-aligned planes, repeating its last column and row into the padding.</summary>
  private void _LoadSource(RawImage yuv) {
    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    _Pad(yuv.GetPlaneData(0), this._width, this._height, this._source[0], this._alignedWidth, this._alignedHeight);
    _Pad(yuv.GetPlaneData(1), chromaWidth, chromaHeight, this._source[1], this._alignedWidth / 2, this._alignedHeight / 2);
    _Pad(yuv.GetPlaneData(2), chromaWidth, chromaHeight, this._source[2], this._alignedWidth / 2, this._alignedHeight / 2);
  }

  private static void _Pad(ReadOnlySpan<byte> plane, int width, int height, byte[] target, int alignedWidth, int alignedHeight) {
    for (var y = 0; y < alignedHeight; ++y) {
      var source = plane.Slice(Math.Min(y, height - 1) * width, width);
      var row = target.AsSpan(y * alignedWidth, alignedWidth);
      source.CopyTo(row);
      row[width..].Fill(source[width - 1]);
    }
  }

  /// <summary>One band: all the luma blocks, then all the U, then all the V, and a byte of padding.</summary>
  private byte[] _EncodeSlice(int top, int sliceHeight, bool key, ref bool anyCoded, ref bool anySkipped) {
    var writer = new BitWriter();
    for (var p = 0; p < 3; ++p) {
      var shift = p == 0 ? 0 : 1;
      var stride = this._strides[p];
      var rows = sliceHeight >> shift;
      var columns = this._alignedWidth >> shift;
      var first = top >> shift;
      for (var y = 0; y < rows; y += 8)
      for (var x = 0; x < columns; x += 8) {
        if (this._EncodeBlock(writer, p, (first + y) * stride + x, stride, key))
          anyCoded = true;
        else
          anySkipped = true;
      }
    }

    writer.WriteBits(0, 8);
    return writer.ToArray();
  }

  /// <summary>Codes one block or skips it; answers whether it was coded.</summary>
  private bool _EncodeBlock(BitWriter writer, int plane, int at, int stride, bool key) {
    var source = this._source[plane];
    var reference = this._reference[plane];

    this._ForwardDct(source, at, stride);

    var count = 0;
    var matrix = FicVideoDecoder.HighQualityMatrix;
    for (var i = 0; i < 64; ++i) {
      var natural = FicVideoDecoder.Zigzag[i];
      var level = (int)Math.Round(this._transform[natural] / matrix[natural], MidpointRounding.AwayFromZero);
      level = Math.Clamp(level, -_MaxLevel, _MaxLevel);
      this._levels[i] = level;
      if (level != 0)
        count = i + 1;
    }

    // The block as every decoder rebuilds it: the format's own fixed-point inverse transform.
    Array.Clear(this._block);
    for (var i = 0; i < count; ++i) {
      var natural = FicVideoDecoder.Zigzag[i];
      this._block[natural] = unchecked((short)(this._levels[i] * matrix[natural]));
    }

    FicVideoDecoder.IdctPut(this._coded, 0, 8, this._block);

    if (!key) {
      long codedError = 0, standingError = 0;
      for (var j = 0; j < 8; ++j)
      for (var i = 0; i < 8; ++i) {
        var s = source[at + j * stride + i];
        var c = s - this._coded[j * 8 + i];
        var r = s - reference[at + j * stride + i];
        codedError += c * c;
        standingError += r * r;
      }

      if (standingError <= codedError) {
        writer.WriteBits(1, 1);
        return false;
      }
    }

    writer.WriteBits(0, 1);
    writer.WriteBits(count, 7);
    for (var i = 0; i < count; ++i)
      writer.WriteSignedExpGolomb(this._levels[i]);

    for (var j = 0; j < 8; ++j)
      this._coded.AsSpan(j * 8, 8).CopyTo(reference.AsSpan(at + j * stride, 8));

    return true;
  }

  /// <summary>F(u,v) = C(u)C(v)/4 · Σ f(x,y) cos((2x+1)uπ/16) cos((2y+1)vπ/16), with no level shift.</summary>
  private void _ForwardDct(byte[] plane, int at, int stride) {
    Span<double> rows = stackalloc double[64];
    for (var y = 0; y < 8; ++y) {
      var line = at + y * stride;
      for (var u = 0; u < 8; ++u) {
        var sum = 0.0;
        for (var x = 0; x < 8; ++x)
          sum += _Basis[u * 8 + x] * plane[line + x];
        rows[y * 8 + u] = sum;
      }
    }

    for (var u = 0; u < 8; ++u)
    for (var v = 0; v < 8; ++v) {
      var sum = 0.0;
      for (var y = 0; y < 8; ++y)
        sum += _Basis[v * 8 + y] * rows[y * 8 + u];
      this._transform[v * 8 + u] = sum;
    }
  }

  private static double[] _BuildBasis() {
    var basis = new double[64];
    for (var u = 0; u < 8; ++u)
    for (var x = 0; x < 8; ++x)
      basis[u * 8 + x] = (u == 0 ? Math.Sqrt(0.5) : 1.0) / 2.0 * Math.Cos((2 * x + 1) * u * Math.PI / 16.0);
    return basis;
  }

  private byte[] _Packet(byte[][] slices) {
    var tableSize = 4 * this._sliceCount;
    var length = _HeaderSize + tableSize;
    foreach (var slice in slices)
      length += slice.Length;

    var packet = new byte[length];
    this._WriteHeader(packet, skipFrame: false);
    var offset = 0;
    var at = _HeaderSize + tableSize;
    for (var s = 0; s < this._sliceCount; ++s) {
      BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(_HeaderSize + 4 * s), (uint)offset);
      slices[s].CopyTo(packet, at + offset);
      offset += slices[s].Length;
    }

    return packet;
  }

  /// <summary>The header and a slice table of noughts: the floor every decoder checks before the skip flag.</summary>
  private byte[] _SkipFramePacket() {
    var packet = new byte[_HeaderSize + 4 * this._sliceCount];
    this._WriteHeader(packet, skipFrame: true);
    return packet;
  }

  private void _WriteHeader(byte[] packet, bool skipFrame) {
    packet[2] = 1;
    "FICV"u8.CopyTo(packet.AsSpan(3));
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(7), (uint)packet.Length);
    packet[13] = (byte)this._sliceCount;
    var blocks = this._alignedWidth / 8 * (this._alignedHeight / 8);
    packet[14] = (byte)(blocks >> 16);
    packet[15] = (byte)(blocks >> 8);
    packet[16] = (byte)blocks;
    packet[17] = skipFrame ? (byte)1 : (byte)0;
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(18), (ushort)this._width);
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(20), (ushort)this._height);
    packet[22] = this._frameRate;
    packet[23] = 1; // the high-quality matrix
    // Bytes twenty-four to twenty-six, the cursor region's size, stay nought: no cursor is written.
  }

  /// <summary>Bits most-significant-first, the order the decoder reads them.</summary>
  private sealed class BitWriter {
    private readonly MemoryStream _output = new();
    private int _accumulator;
    private int _count;

    internal void WriteBits(int value, int bits) {
      for (var i = bits - 1; i >= 0; --i) {
        this._accumulator = (this._accumulator << 1) | ((value >> i) & 1);
        if (++this._count != 8)
          continue;

        this._output.WriteByte((byte)this._accumulator);
        this._accumulator = 0;
        this._count = 0;
      }
    }

    /// <summary>Signed Exp-Golomb, ITU-T H.264 §9.1.1: k noughts, then k + 1 bits of the code number plus one.</summary>
    internal void WriteSignedExpGolomb(int value) {
      var code = value > 0 ? 2 * value : -2 * value + 1; // the code number plus one
      var k = 31 - int.LeadingZeroCount(code);
      this.WriteBits(0, k);
      this.WriteBits(code, k + 1);
    }

    internal byte[] ToArray() {
      if (this._count > 0)
        this.WriteBits(0, 8 - this._count);
      return this._output.ToArray();
    }
  }
}
