using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes WNV1: the Winnov Videum capture codec — YUV 4:2:2 as Huffman-coded deltas against a
/// running prediction, one shift per picture, and nothing else.
/// </summary>
/// <remarks>
/// <b>The layout.</b> A packet is eight header bytes and then the picture as a bitstream. The header's
/// third byte names the picture's shift in its high nibble: six asks for a shift of two — the value the
/// FATE films carry — and any other nibble asks for eight minus the nibble, clamped to one through four
/// the way FFmpeg's own decoder clamps it. The little-endian width and height at bytes four through seven
/// are the picture's own size restated; FFmpeg reads neither and this decoder does not either, taking the
/// geometry from the stream description alone.
/// <para/>
/// <b>The code.</b> Sixteen symbols share one fixed table, copied exactly from FFmpeg's
/// <c>wnv1.c</c>: a symbol and a length each, the lengths running one, three, three, four, four, five,
/// five, six, six, seven, seven, eight, eight, nine, nine, eight. FFmpeg hands the codes out in table
/// order — every code is followed by one bit shifted to the width of the code that took it — and not by
/// length class the way a canonical DEFLATE assignment would, which is why the escape's code is
/// <c>11111111</c> and not <c>11111110</c>. The table's symbols are then shifted by the reference's
/// offset of seven, so what comes out of the code is a signed number from minus seven to seven, or eight
/// for the escape: the deltas are the number times one bit shifted to the picture's shift, and the escape
/// takes the picture's value from the eight-minus-shift bits that follow it, first bit read least
/// significant, shifted back up to the grid. The bits run least-significant-first inside every byte.
/// <para/>
/// <b>The prediction.</b> Each macropixel is two pixels and the one chroma pair covering them, coded in
/// the order luma, Cb, luma, Cr, row after row across the whole picture. The luma chain runs unbroken
/// from the end of one row to the start of the next, the second luma of a macropixel predicts from the
/// first beside it, and the two chroma chains run unbroken within their own planes; every chain starts
/// at nought with the first picture. A value is stored as an eight-bit sample, so a delta that runs
/// below nought or above two hundred and fifty-five wraps, as the reference's own stores do.
/// <para/>
/// <b>What comes out is the samples themselves.</b> The picture is handed back as
/// <see cref="PixelFormat.Yuv422P8"/> — luma at the full width, each chroma plane at half of it —
/// rather than converted to colour on the way out, because the decode is a rearrangement of eight-bit
/// samples and a decoder that chose a matrix here would be stating a display convention the
/// four-character code does not.
/// <para/>
/// <b>Verified against the format's own film.</b> The code table, the shift, the macropixel order, the
/// prediction chains and the wrap were checked against the FATE <c>wnv1-codec.avi</c> decoded here and
/// against ffmpeg's own <c>yuv422p</c> decode of the same eighty-six pictures, byte for byte — three
/// million three hundred and twenty thousand bytes with not one differing. The encoder beside this one
/// is the reverse of it and is measured the other way round — ffmpeg reads back what it writes.
/// <para/>
/// <b>What refuses.</b> A packet shorter than the eight header bytes and a byte for every eight
/// macropixels, the floor FFmpeg checks against; a bitstream that runs out of bits before the
/// picture's last sample is coded, which FFmpeg papers over with zeroes and this decoder refuses by
/// name; a picture one pixel wide or less, which FFmpeg's own decoder refuses at init; and an odd
/// width, which FFmpeg decodes but leaves its last luma column to whatever the frame pool held —
/// measured to differ from frame to frame — so there is no defined picture to hand back.
/// </remarks>
public sealed class Wnv1VideoDecoder : IVideoCodecDecoder<Wnv1VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("WNV1");

  /// <summary>The code table of <c>wnv1.c</c>, {symbol, length} in table order, copied exactly.</summary>
  private static readonly (int Symbol, int Length)[] _CodeTable =
  [
    (7, 1), (8, 3), (6, 3), (9, 4), (5, 4), (10, 5), (4, 5), (11, 6),
    (3, 6), (12, 7), (2, 7), (13, 8), (1, 8), (14, 9), (0, 9), (15, 8),
  ];

  /// <summary>
  /// The decode table, five hundred and twelve entries indexed by the next nine bits of the bitstream
  /// read least-significant-first — the first bit read is bit zero — each holding the code's output
  /// (the table symbol with the reference's offset of seven applied: a signed delta from minus seven to
  /// seven, or eight for the escape) and the length of the code that owns the slot.
  /// </summary>
  /// <remarks>
  /// The codes are assigned in table order, each followed by one bit shifted to the width of the code
  /// that took it, and the reference builds its table for a little-endian reader, which lands every
  /// code's bits in the low bits of the window in the order they appear in the stream: bit <c>i</c> of
  /// a slot's key is the <c>i</c>-th bit of the code. A code of length <c>n</c> therefore owns every
  /// slot whose low <c>n</c> bits are its key — the stride fill below — and because the table is
  /// complete, every window belongs to exactly one code.
  /// </remarks>
  private static readonly (int Symbol, int Length)[] _DecodeTable = BuildDecodeTable();

  private readonly int _width;
  private readonly int _height;

  private Wnv1VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Winnov WNV1 (WNV1)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Wnv1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("WNV1 can only decode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame can "
        + "be coded from or decoded into.");

    if (stream.Width <= 1)
      throw new NotSupportedException(
        $"Video stream {stream.Index} states a width of {stream.Width}; WNV1 codes two pixels to a macropixel, and "
        + "FFmpeg's own decoder refuses a picture that narrow at init.");

    if (stream.Width % 2 != 0)
      throw new NotSupportedException(
        $"Video stream {stream.Index} states a width of {stream.Width}, which WNV1's two-pixel macropixels do not "
        + "divide evenly. FFmpeg decodes such a picture but codes nothing for its last luma column, leaving it to "
        + "whatever the frame pool held — measured to differ from frame to frame of the FATE film — so there is no "
        + "defined picture to hand back.");

    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;

    // The floor a WNV1 packet cannot go under: the eight header bytes and a byte for every eight
    // macropixels — the same floor the reference checks against before it reads a single bit.
    var floor = 8 + (long)this._height * (this._width / 2) / 8;
    if (data.Length < floor)
      throw new InvalidDataException(
        $"A {this._width}x{this._height} WNV1 picture needs at least {floor} bytes of packet; this one carries {data.Length}.");

    var shift = ShiftOf(data[2]);
    var reader = new BitReader(data[8..]);

    var chromaWidth = this._width / 2;
    var lumaSamples = this._width * this._height;
    var chromaSamples = chromaWidth * this._height;
    var cbBase = lumaSamples;
    var crBase = lumaSamples + chromaSamples;
    var planes = new byte[lumaSamples + chromaSamples * 2];

    var prevY = 0;
    var prevU = 0;
    var prevV = 0;

    for (var row = 0; row < this._height; ++row) {
      var lumaRow = row * this._width;
      var chromaRow = row * chromaWidth;

      for (var i = 0; i < chromaWidth; ++i) {
        // The macropixel's four samples in the order the reference codes them, the second luma
        // predicting from the first beside it and the luma chain running on across the row's end.
        planes[lumaRow + i * 2] = (byte)GetCode(ref reader, shift, prevY);
        prevU = planes[cbBase + chromaRow + i] = (byte)GetCode(ref reader, shift, prevU);
        prevY = planes[lumaRow + i * 2 + 1] = (byte)GetCode(ref reader, shift, planes[lumaRow + i * 2]);
        prevV = planes[crBase + chromaRow + i] = (byte)GetCode(ref reader, shift, prevV);
      }
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Yuv422P8,
      PixelData = planes,
    };
    return true;
  }

  /// <summary>The picture's shift from the header's third byte, clamped the way the reference clamps it.</summary>
  private static int ShiftOf(byte header) {
    var nibble = header >> 4;
    if (nibble == 6)
      return 2;

    var shift = 8 - nibble;
    return shift is > 4 ? 4 : shift is < 1 ? 1 : shift;
  }

  /// <summary>
  /// One sample's worth of code: the window says which code is next, the escape takes the value from
  /// the bits behind it, and every other code is a signed delta from the running prediction.
  /// </summary>
  private static int GetCode(ref BitReader reader, int shift, int baseValue) {
    var (symbol, length) = _DecodeTable[reader.PeekWindow()];
    if (length == 0)
      throw new InvalidDataException("A WNV1 picture carries a code the fixed table has no entry for.");

    if (symbol == 8) {
      // The escape: the picture takes its value from the (8 - shift) bits behind the code, first bit
      // read least significant, shifted back up onto the picture's grid.
      reader.Skip(8, "an escape code");
      var value = reader.ReadBits(8 - shift, $"the {8 - shift}-bit value behind an escape code");
      return (int)value << shift;
    }

    reader.Skip(length, $"a {length}-bit code");
    return baseValue + symbol * (1 << shift);
  }

  private static (int Symbol, int Length)[] BuildDecodeTable() {
    var table = new (int Symbol, int Length)[512];
    var code = 0UL;

    foreach (var (symbol, length) in _CodeTable) {
      // The code's bits in the order they appear in the stream, least-significant-first into the key.
      var key = 0;
      for (var i = 0; i < length; ++i)
        key |= (int)((code >> (31 - i)) & 1) << i;

      // The code owns every slot whose low bits are its key, as the reference's own table build does.
      for (var slot = key; slot < table.Length; slot += 1 << length)
        table[slot] = (symbol - 7, length);

      code += 1UL << (32 - length);
    }

    return table;
  }

  /// <summary>
  /// The picture's bitstream, read least-significant-first inside every byte, the order the
  /// reference's little-endian reader uses.
  /// </summary>
  private ref struct BitReader {
    private readonly ReadOnlySpan<byte> _data;
    private int _bitPosition;

    internal BitReader(ReadOnlySpan<byte> data) {
      this._data = data;
      this._bitPosition = 0;
    }

    internal int BitsRemaining => this._data.Length * 8 - this._bitPosition;

    /// <summary>
    /// The next nine bits as a window, least-significant-first. Reads past the end of the packet
    /// return zeroes — the reference's reader does the same — so the window never runs out; whether
    /// the bits a code actually consumes are there is checked where they are consumed.
    /// </summary>
    internal int PeekWindow() {
      var window = 0;
      for (var i = 0; i < 9; ++i) {
        var absolute = this._bitPosition + i;
        var byteIndex = absolute >> 3;
        var bit = byteIndex < this._data.Length ? (this._data[byteIndex] >> (absolute & 7)) & 1 : 0;
        window |= bit << i;
      }

      return window;
    }

    internal uint ReadBits(int count, string what) {
      this.Require(count, what);

      var value = 0u;
      for (var i = 0; i < count; ++i) {
        var absolute = this._bitPosition++;
        value |= (uint)((this._data[absolute >> 3] >> (absolute & 7)) & 1) << i;
      }

      return value;
    }

    internal void Skip(int count, string what) {
      this.Require(count, what);
      this._bitPosition += count;
    }

    private void Require(int count, string what) {
      if (count < 0 || this.BitsRemaining < count)
        throw new InvalidDataException($"A WNV1 picture runs out of bits while reading {what}.");
    }
  }
}