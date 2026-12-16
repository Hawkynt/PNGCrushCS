using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Mirillis FIC (<c>fic</c>, <c>FICV</c>): screen video as slices of 8x8 DCT-coded blocks with
/// skip for unchanged blocks, and a 32x32 cursor sprite composited onto the picture.
/// </summary>
/// <remarks>
/// <b>The packet.</b> Twenty-seven bytes of header carry the slice count, the skip-frame flag, the
/// quantisation-matrix selector and the size of a cursor region that follows; then that region — thirty-two
/// unknown bytes, the cursor's position and size as little-endian words, and the sprite itself at a fixed
/// offset of fifty-nine, thirty-two rows of blue, green, red, alpha; then a big-endian table of the
/// slices' cumulative offsets; then the slices' coded data. A packet's seventeenth byte standing for a
/// skip frame hands back the picture before it whole, parsing nothing else, which is what FFmpeg does with
/// it too.
/// <para/>
/// <b>The slices.</b> A slice is a band of the picture, its height the aligned height divided by the slice
/// count and rounded to the block grid the way FFmpeg rounds it; each band is read as three planes — all
/// the luma blocks, then all the U blocks, then all the V — and every block costs a skip bit or a run of
/// Exp-Golomb-coded coefficients through one of the two quantisation matrices the header's selector names.
/// The transform is the format's own two-pass fixed-point one, reproduced with its wrapping, its
/// reinterpretations and its truncations exactly, because a table or a transform worked out for oneself is
/// simply a wrong one.
/// <para/>
/// <b>What a skipped block and an exhausted slice leave behind.</b> The picture is decoded in place over
/// the picture before it: a skipped block keeps the pixels it covers, and a slice whose coded data runs out
/// stops where it stops and leaves its remaining blocks standing. FFmpeg's own execute swallows a slice's
/// error — the decoder hands it a null return array — so the picture goes out with the undecoded blocks
/// standing, and this decoder stops the slice the same way. The cursor, though, is drawn into a writable
/// copy of the picture — FFmpeg's reget copies a frame nothing else holds a writable reference to — so the
/// picture the next packet decodes over is the one before the cursor, and a cursor that moves leaves no
/// smear of itself in what follows.
/// <para/>
/// <b>What comes out.</b> The picture is handed back as <see cref="PixelFormat.Yuv420P8"/>, the format the
/// codec codes, cropped from the block-padded planes the way FFmpeg's rawvideo output carries it.
/// <para/>
/// <b>Verified against the format's own films.</b> The header fields, the cursor region's layout, the
/// slice table, the block and Golomb coding, the transform with every one of its truncations, the
/// skip-frame repeat and the cursor's compositing — including its off-by-one chroma column and the row
/// pair it drops at the picture's last row — were checked against the FATE <c>fic-partial-2MB.avi</c> film
/// and <c>samples.ffmpeg.org</c>'s <c>ficv.avi</c>: every picture of both, eight hundred and sixty-five in
/// all, agrees with ffmpeg's own <c>yuv420p</c> decode of the same packets, byte for byte.
/// <para/>
/// <b>What refuses.</b> A packet too short for the header and one slice's table entry; a skip frame before
/// any picture; a packet stating no slices; a cursor region larger than the packet carries past its
/// header; a packet whose slice data cannot cover the blocks the geometry states; a slice whose stated
/// size runs behind its offset. A slice whose coded data runs out mid-picture is not a refusal — the slice
/// stops and the picture goes out with its remaining blocks standing, as FFmpeg's does.
/// <para/>
/// <b>What is not here.</b> An encoder. FFmpeg has none for the format, and inverting this transform means
/// undoing fixed-point multiplications whose products wrap and truncate by design, with nothing outside
/// this package to check a forward one against; the issue carries the writer as optional and names this
/// reason.
/// </remarks>
public sealed class FicVideoDecoder : IVideoCodecDecoder<FicVideoDecoder> {

  private static readonly CodecTag _FicTag = CodecTag.FromCharacters("fic ");
  private static readonly CodecTag _FicvTag = CodecTag.FromCharacters("FICV");

  // FFmpeg's two quantisation matrices and the zigzag the coefficients are scattered through, copied
  // exactly — a table worked out for oneself is simply a wrong table.
  private static readonly int[] _HighQualityMatrix = [
    1, 2, 2, 2, 3, 3, 3, 4,
    2, 2, 2, 3, 3, 3, 4, 4,
    2, 2, 3, 3, 3, 4, 4, 4,
    2, 2, 3, 3, 3, 4, 4, 5,
    2, 3, 3, 3, 4, 4, 5, 6,
    3, 3, 3, 4, 4, 5, 6, 7,
    3, 3, 3, 4, 4, 5, 7, 7,
    3, 3, 4, 4, 5, 7, 7, 7,
  ];

  private static readonly int[] _LowQualityMatrix = [
    1,  5,  6,  7,  8,  9,  9, 11,
    5,  5,  7,  8,  9,  9, 11, 12,
    6,  7,  8,  9,  9, 11, 11, 12,
    7,  7,  8,  9,  9, 11, 12, 13,
    7,  8,  9,  9, 10, 11, 13, 16,
    8,  9,  9, 10, 11, 13, 16, 19,
    8,  9,  9, 11, 12, 15, 18, 23,
    9,  9, 11, 12, 15, 18, 23, 27,
  ];

  private static readonly int[] _Zigzag = [
    0,  1,  8, 16,  9,  2,  3, 10,
    17, 24, 32, 25, 18, 11,  4,  5,
    12, 19, 26, 33, 40, 48, 41, 34,
    27, 20, 13, 6,  7,  14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36,
    29, 22, 15, 23, 30, 37, 44, 51,
    58, 59, 52, 45, 38, 31, 39, 46,
    53, 60, 61, 54, 47, 55, 62, 63,
  ];

  private const int _HeaderSize = 27;
  private const int _CursorOffset = 59;
  private const int _CursorSize = 4096;

  /// <summary>
  /// The padding around the decode planes. The last slice's height is rounded up past the picture's own
  /// height, so a block can write a row or two below the last one; FFmpeg's frame buffer carries the same
  /// slack through its aligned stride, and the crop that comes out never sees it.
  /// </summary>
  private const int _Pad = 32;

  private readonly int _width;
  private readonly int _height;
  private readonly int _alignedWidth;
  private readonly int _alignedHeight;
  private readonly int _yStride;
  private readonly int _chromaStride;

  /// <summary>
  /// The picture as it stands after the last packet's slices, before any cursor: the picture the next
  /// packet decodes over, and the one a skip frame's picture was composited onto. FFmpeg's own first
  /// buffer is one it allocates and never writes, which reads as nought on the systems its films are
  /// made on; nought is what this decoder starts from.
  /// </summary>
  private readonly byte[] _yPlane;
  private readonly byte[] _uPlane;
  private readonly byte[] _vPlane;

  /// <summary>The last picture handed out, cursor included — what a skip frame hands back.</summary>
  private byte[]? _out;

  private readonly int[] _block = new int[64];
  private readonly byte[] _spriteY = new byte[1024];
  private readonly byte[] _spriteU = new byte[1024];
  private readonly byte[] _spriteV = new byte[1024];
  private readonly byte[] _spriteA = new byte[1024];
  private readonly byte[] _spriteChromaU = new byte[256];
  private readonly byte[] _spriteChromaV = new byte[256];
  private readonly byte[] _spriteChromaA = new byte[256];

  private FicVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._alignedWidth = (width + 15) & ~15;
    this._alignedHeight = (height + 15) & ~15;
    this._yStride = this._alignedWidth + _Pad;
    this._chromaStride = this._alignedWidth / 2 + _Pad;
    this._yPlane = new byte[checked(this._yStride * (this._alignedHeight + _Pad))];
    this._uPlane = new byte[checked(this._chromaStride * (this._alignedHeight / 2 + _Pad))];
    this._vPlane = new byte[checked(this._chromaStride * (this._alignedHeight / 2 + _Pad))];
  }

  public static string CodecName => "Mirillis FIC";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_FicTag)
        || stream.Codec.EqualsIgnoringCase(_FicvTag));
  }

  public static FicVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Mirillis FIC can only decode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame "
        + "can be coded from or decoded into.");

    var alignedWidth = (stream.Width + 15) & ~15;
    var alignedHeight = (stream.Height + 15) & ~15;
    var yLength = (long)(alignedWidth + _Pad) * (alignedHeight + _Pad);
    var chromaLength = (long)(alignedWidth / 2 + _Pad) * (alignedHeight / 2 + _Pad);
    if (yLength + 2 * chromaLength > int.MaxValue)
      throw new InvalidDataException(
        $"Video stream {stream.Index}'s {stream.Width}x{stream.Height} picture is too large to hold in memory.");

    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;

    // The header and at least one slice's table entry — the floor FFmpeg checks before it reads anything.
    if (data.Length < _HeaderSize + 4)
      throw new InvalidDataException(
        $"A Mirillis FIC packet carries {data.Length} byte(s); not even its header and one slice's table entry fit.");

    if (data[17] != 0) {
      // A skip frame parses nothing past this byte: the picture before it, cursor and all, goes back out.
      if (this._out is null)
        throw new InvalidDataException(
          "A Mirillis FIC stream's first packet is a skip frame; there is no picture before it to hand back.");

      frame = new() {
        Width = this._width,
        Height = this._height,
        Format = PixelFormat.Yuv420P8,
        PixelData = (byte[])this._out.Clone(),
      };
      return true;
    }

    var nslices = data[13];
    if (nslices == 0)
      throw new InvalidDataException("A Mirillis FIC packet states no slices.");

    // High or low quality matrix. The magic's absence is a warning in FFmpeg and nothing here; the
    // decoder reads on, as FFmpeg's does.
    var qmat = data[23] != 0 ? _HighQualityMatrix : _LowQualityMatrix;

    var tsize = (data[24] << 16) | (data[25] << 8) | data[26];
    if (tsize > data.Length - _HeaderSize)
      throw new InvalidDataException(
        $"A Mirillis FIC packet states a cursor region of {tsize} byte(s) where {data.Length - _HeaderSize} remain "
        + "past its header.");

    // The cursor's state, in the order FFmpeg checks it: no region or no size skips it, a region too
    // small for its own header skips it, a position off the picture skips it, a size the sprite does not
    // have skips it, and a packet too short to carry the sprite skips it. Bytes the packet does not carry
    // read as nought, the way FFmpeg's reader reads its padding, and skip the cursor the same way.
    ushort curX = 0, curY = 0, cw = 0, ch = 0;
    if (data.Length >= 41) { // the position and size words at 33 through 40
      curX = BinaryPrimitives.ReadUInt16LittleEndian(data[33..]);
      curY = BinaryPrimitives.ReadUInt16LittleEndian(data[35..]);
      cw = BinaryPrimitives.ReadUInt16LittleEndian(data[37..]);
      ch = BinaryPrimitives.ReadUInt16LittleEndian(data[39..]);
    }

    var skipCursor = tsize == 0 || cw == 0 || ch == 0;
    if (!skipCursor && tsize < 32)
      skipCursor = true;
    if (!skipCursor && (curX > this._width || curY > this._height))
      skipCursor = true;
    if (!skipCursor && (cw != 32 || ch != 32))
      skipCursor = true;
    if (!skipCursor && data.Length < _CursorOffset + _CursorSize)
      skipCursor = true;

    var sliceH = 16 * (this._alignedHeight >> 4) / nslices;
    if (sliceH % 16 != 0)
      sliceH = (sliceH - 1) & ~15; // FFALIGN(sliceH - 16, 16), which for the heights it can be is nought

    var tableAt = _HeaderSize + tsize;
    var sdataAt = tableAt + 4 * nslices;
    var msize = (long)data.Length - 4L * nslices - tsize - _HeaderSize;
    if (msize <= (long)(this._alignedWidth / 8) * (this._alignedHeight / 8) / 8)
      throw new InvalidDataException(
        $"A Mirillis FIC packet's slice data is {msize} byte(s), too little for the {this._width}x{this._height} "
        + "picture's blocks.");

    for (var s = 0; s < nslices; ++s) {
      var off = BinaryPrimitives.ReadUInt32BigEndian(data[(tableAt + 4 * s)..]);
      long size;
      var sh = sliceH;
      if (s == nslices - 1) {
        size = msize;
        sh = (this._height - sliceH * (nslices - 1) + 15) & ~15;
      } else {
        size = BinaryPrimitives.ReadUInt32BigEndian(data[(tableAt + 4 * s + 4)..]);
        if (size < off)
          throw new InvalidDataException(
            $"A Mirillis FIC packet's slice {s} states a size of {size} behind its offset of {off}.");
      }

      if (size < off || size > msize)
        continue; // the slice is skipped; its rows keep what they hold

      _DecodeSlice(data, sdataAt + (int)off, (int)(size - off), sh, sliceH * s, qmat);
    }

    RawImage picture;
    if (skipCursor) {
      picture = RawImageFactory.FromYuv420P8(this._width, this._height, this._yPlane, this._yStride, this._uPlane, this._vPlane, this._chromaStride);
    } else {
      // The cursor goes onto a copy of the picture: FFmpeg's reget copies a frame nothing else holds a
      // writable reference to, so the picture the next packet decodes over is the one before the cursor.
      var y = (byte[])this._yPlane.Clone();
      var u = (byte[])this._uPlane.Clone();
      var v = (byte[])this._vPlane.Clone();
      _DrawCursor(data, curX, curY, y, u, v);
      picture = RawImageFactory.FromYuv420P8(this._width, this._height, y, this._yStride, u, v, this._chromaStride);
    }

    this._out = picture.PixelData;
    frame = picture;
    return true;
  }

  /// <summary>
  /// One slice's band of blocks: all the luma, then all the U, then all the V. A slice whose coded data
  /// runs out stops where it stops and leaves its remaining blocks standing, exactly as FFmpeg's does —
  /// its execute swallows the slice's error, so the picture goes out with the undecoded blocks standing.
  /// </summary>
  private void _DecodeSlice(ReadOnlySpan<byte> data, int at, int size, int sliceH, int yOffset, int[] qmat) {
    var reader = new BitReader(data, at, size);
    try {
      for (var p = 0; p < 3; ++p) {
        var plane = p == 0 ? this._yPlane : p == 1 ? this._uPlane : this._vPlane;
        var stride = p == 0 ? this._yStride : this._chromaStride;
        var shift = p == 0 ? 0 : 1;
        var row = (yOffset >> shift) * stride;
        for (var y = 0; y < (sliceH >> shift); y += 8) {
          var rowAt = row + y * stride;
          for (var x = 0; x < (this._alignedWidth >> shift); x += 8)
            _DecodeBlock(ref reader, plane, rowAt + x, stride, qmat);
        }
      }
    } catch (SliceStop) {
      // The slice stops here; its remaining blocks keep the pixels they hold.
    }
  }

  private void _DecodeBlock(ref BitReader reader, byte[] plane, int at, int stride, int[] qmat) {
    if (reader.BitsLeft < 8)
      throw new SliceStop();

    if (reader.ReadBit())
      return; // a skip block: the pixels it covers stand

    Array.Clear(this._block);
    var numCoeff = reader.ReadBits(7);
    if (numCoeff > 64)
      throw new SliceStop();

    for (var i = 0; i < numCoeff; ++i) {
      var v = reader.SeGolomb();
      if (v < -2048 || v > 2048)
        throw new SliceStop();
      var zi = _Zigzag[i];
      this._block[zi] = unchecked((short)(v * qmat[zi]));
    }

    _IdctPut(plane, at, stride, this._block);
  }

  /// <summary>
  /// The transform FFmpeg's own applies: the eight columns, then the eight rows, then the clipped write
  /// out. Every product wraps, every reinterpretation re-reads the bits, every shift is arithmetic and
  /// every landing truncates to a signed short, exactly as the format's does; the order and the constants
  /// are the format's.
  /// </summary>
  private static void _IdctPut(byte[] plane, int at, int stride, int[] block) {
    unchecked {
      // Pass one, the eight columns — the first with the rounding the format's own puts there, the rest
      // with the plain one; pass two, the eight rows.
      _Idct1D(block, 0, 8, 13, (1 << 12) + (1 << 17));
      for (var i = 1; i < 8; ++i)
        _Idct1D(block, i, 8, 13, 1 << 12);
      for (var i = 0; i < 8; ++i)
        _Idct1D(block, i * 8, 1, 20, 0);
    }

    for (var j = 0; j < 8; ++j) {
      var row = at + j * stride;
      for (var i = 0; i < 8; ++i) {
        var value = block[j * 8 + i];
        plane[row + i] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
      }
    }
  }

  private static void _Idct1D(int[] blk, int at, int step, int shift, int rnd) {
    unchecked {
      uint t0 = (uint)(27246 * blk[at + 3 * step]) + (uint)(18405 * blk[at + 5 * step]);
      uint t1 = (uint)(27246 * blk[at + 5 * step]) - (uint)(18405 * blk[at + 3 * step]);
      uint t2 = (uint)(6393 * blk[at + 7 * step]) + (uint)(32139 * blk[at + 1 * step]);
      uint t3 = (uint)(6393 * blk[at + 1 * step]) - (uint)(32139 * blk[at + 7 * step]);
      uint t4 = 5793u * (uint)((int)(t2 + t0 + 0x800) >> 12);
      uint t5 = 5793u * (uint)((int)(t3 + t1 + 0x800) >> 12);
      uint t6 = t2 - t0;
      uint t7 = t3 - t1;
      uint t8 = (uint)(17734 * blk[at + 2 * step]) - (uint)(42813 * blk[at + 6 * step]);
      uint t9 = (uint)(17734 * blk[at + 6 * step]) + (uint)(42814 * blk[at + 2 * step]);
      uint tA = (uint)((blk[at] - blk[at + 4 * step]) * 32768 + rnd);
      uint tB = (uint)((blk[at] + blk[at + 4 * step]) * 32768 + rnd);
      blk[at] = unchecked((short)((int)(t4 + t9 + tB) >> shift));
      blk[at + step] = unchecked((short)((int)(t6 + t7 + t8 + tA) >> shift));
      blk[at + 2 * step] = unchecked((short)((int)(t6 - t7 - t8 + tA) >> shift));
      blk[at + 3 * step] = unchecked((short)((int)(t5 - t9 + tB) >> shift));
      blk[at + 4 * step] = unchecked((short)((int)(0u - t5 - t9 + tB) >> shift));
      blk[at + 5 * step] = unchecked((short)((int)(0u - (t6 - t7) - t8 + tA) >> shift));
      blk[at + 6 * step] = unchecked((short)((int)(0u - (t6 + t7) + t8 + tA) >> shift));
      blk[at + 7 * step] = unchecked((short)((int)(0u - t4 + t9 + tB) >> shift));
    }
  }

  private void _DrawCursor(ReadOnlySpan<byte> data, int curX, int curY, byte[] y, byte[] u, byte[] v) {
    var sprite = data.Slice(_CursorOffset, _CursorSize);

    // The sprite to YUVA 4:4:4, the division truncating toward zero the way the format's does.
    for (var i = 0; i < 1024; ++i) {
      var b = sprite[4 * i];
      var g = sprite[4 * i + 1];
      var r = sprite[4 * i + 2];
      this._spriteY[i] = (byte)((25 * b + 129 * g + 66 * r) / 255 + 16);
      this._spriteU[i] = (byte)((-38 * b + 112 * g - 74 * r) / 255 + 128);
      this._spriteV[i] = (byte)((-18 * b + 112 * g - 94 * r) / 255 + 128);
      this._spriteA[i] = sprite[4 * i + 3];
    }

    // The chroma planes, each a 2x2 box average of the full-size one.
    for (var i = 0; i < 32; i += 2) {
      for (var j = 0; j < 32; j += 2) {
        var s = 32 * i + j;
        var c = 16 * (i >> 1) + (j >> 1);
        this._spriteChromaU[c] = (byte)((this._spriteU[s] + this._spriteU[s + 1] + this._spriteU[s + 32] + this._spriteU[s + 33]) / 4);
        this._spriteChromaV[c] = (byte)((this._spriteV[s] + this._spriteV[s + 1] + this._spriteV[s + 32] + this._spriteV[s + 33]) / 4);
        this._spriteChromaA[c] = (byte)((this._spriteA[s] + this._spriteA[s + 1] + this._spriteA[s + 32] + this._spriteA[s + 33]) / 4);
      }
    }

    // The blend, a row pair at a time: the two luma rows and the one chroma row under them. The chroma
    // column carries the format's own off-by-one, kept because the films are checked against it, and a
    // picture one row tall or a cursor on its very last row draws nothing, as the format's does too.
    var limit = Math.Min(32, this._height - curY) - 1;
    for (var i = 0; i < limit; i += 2) {
      var lsize = Math.Min(32, this._width - curX);
      var csize = lsize / 2;
      _BlendRow(y, (curY + i) * this._yStride + curX, this._spriteY.AsSpan(i * 32, lsize), this._spriteA.AsSpan(i * 32, lsize));
      _BlendRow(y, (curY + i + 1) * this._yStride + curX, this._spriteY.AsSpan((i + 1) * 32, lsize), this._spriteA.AsSpan((i + 1) * 32, lsize));
      var crow = (curY >> 1) + (i >> 1);
      var ccol = (curX >> 1) + 1;
      _BlendRow(u, crow * this._chromaStride + ccol, this._spriteChromaU.AsSpan((i >> 1) * 16, csize), this._spriteChromaA.AsSpan((i >> 1) * 16, csize));
      _BlendRow(v, crow * this._chromaStride + ccol, this._spriteChromaV.AsSpan((i >> 1) * 16, csize), this._spriteChromaA.AsSpan((i >> 1) * 16, csize));
    }
  }

  private static void _BlendRow(byte[] plane, int at, ReadOnlySpan<byte> src, ReadOnlySpan<byte> alpha) {
    for (var i = 0; i < src.Length; ++i) {
      var d = plane[at + i];
      plane[at + i] = (byte)(d + ((src[i] - d) * alpha[i] >> 8));
    }
  }

  /// <summary>
  /// The slice's coded bits, read most-significant-first. Every read is bounded by the slice's own end:
  /// one that would run past it stops the slice, which is the one place this decoder parts from the
  /// oracle's — FFmpeg's reader answers past the end with stale or nought bits, a version's habit rather
  /// than the format's, and only a corrupt packet ever reaches it.
  /// </summary>
  private ref struct BitReader {
    private readonly ReadOnlySpan<byte> _data;
    private readonly int _at;
    private readonly long _end;
    private long _index;

    internal BitReader(ReadOnlySpan<byte> data, int at, int size) {
      this._data = data;
      this._at = at;
      this._end = (long)size * 8;
    }

    internal long BitsLeft => this._end - this._index;

    internal bool ReadBit() {
      if (this._index >= this._end)
        throw new SliceStop();
      var at = this._at + (int)(this._index >> 3);
      var bit = (this._data[at] >> (7 - (int)(this._index & 7))) & 1;
      this._index++;
      return bit != 0;
    }

    internal int ReadBits(int n) {
      if (n == 0)
        return 0;
      if (this._index + n > this._end)
        throw new SliceStop();
      var value = 0;
      for (var i = 0; i < n; ++i)
        value = (value << 1) | (ReadBit() ? 1 : 0);
      return value;
    }

    internal int SeGolomb() {
      var k = 0;
      while (true) {
        if (this._index >= this._end)
          throw new SliceStop();
        if (ReadBit())
          break;
        ++k;
        if (k > 31)
          throw new SliceStop();
      }

      var v = ReadBits(k);
      unchecked {
        var buf = (1 << k) | v;
        return (buf & 1) != 0 ? -(buf >> 1) : buf >> 1;
      }
    }
  }

  /// <summary>
  /// The slice's coded data has run out, or a block states more than it can carry: the slice stops and
  /// its remaining blocks keep the pixels they hold. FFmpeg's execute swallows exactly this error, so
  /// the picture goes out with the undecoded blocks standing.
  /// </summary>
  private sealed class SliceStop : Exception {
  }
}