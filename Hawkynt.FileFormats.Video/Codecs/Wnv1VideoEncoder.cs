using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes WNV1: the Winnov Videum capture codec — YUV 4:2:2 as Huffman-coded deltas against a
/// running prediction, one shift per picture, and nothing else.
/// </summary>
/// <remarks>
/// The mirror of <see cref="Wnv1VideoDecoder"/>, writing the layout that decoder reads back: eight
/// header bytes — the third carrying the picture's shift in its high nibble, the width and height at
/// bytes four through seven as the films restate them — and then the picture as a bitstream of the
/// same fixed code table, the same macropixel order, the same prediction chains running unbroken
/// across the picture, every picture a key frame, for FFmpeg has no WNV1 encoder to compare with.
/// <para/>
/// <b>The shift is one, and that is the finest the codec honours.</b> The header's nibble asks for
/// eight minus the nibble, and seven asks for a shift of one without the reference's decoder filing
/// a complaint — the smallest grid a picture can be coded onto. Samples therefore snap to the even
/// values: a picture already on that grid goes in and comes back identical, and one off it has every
/// sample moved to the nearer even value — ties upward, and two hundred and fifty-five snapping to
/// two hundred and fifty-four, the grid's top — a worst case of one level anywhere. The escape code
/// carries any value the deltas cannot reach, seven bits of it behind the code, so nothing is lost
/// to the code's reach; only to the grid.
/// <para/>
/// <b>Verified against ffmpeg's own decode, exactly.</b> Packets written here were muxed into an AVI
/// and read back through ffmpeg as <c>yuv422p</c> planes, over pictures of even width at an odd and
/// an even height apiece and at HD, and compared sample for sample against what went in — the
/// on-grid pictures byte for byte, the off-grid ones within the level above. The decoder beside this
/// one was checked the other way round, against the FATE <c>wnv1</c> film and ffmpeg's decode of it.
/// <para/>
/// <b>What refuses.</b> A stream that is not video or has no pixels, a picture one pixel wide or
/// less, an odd width — the decoder refuses the same widths and for the same reasons — and a frame
/// whose geometry differs from the stream's.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Wnv1VideoEncoder : IVideoCodecEncoder<Wnv1VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("WNV1");

  /// <summary>The code table of <c>wnv1.c</c>, {symbol, length} in table order, copied exactly.</summary>
  private static readonly (int Symbol, int Length)[] _CodeTable =
  [
    (7, 1), (8, 3), (6, 3), (9, 4), (5, 4), (10, 5), (4, 5), (11, 6),
    (3, 6), (12, 7), (2, 7), (13, 8), (1, 8), (14, 9), (0, 9), (15, 8),
  ];

  /// <summary>
  /// The codes by the value they carry, indexed by value plus seven: the signed delta a sample is
  /// coded as, or eight for the escape. The codes are assigned in table order — every code is
  /// followed by one bit shifted to the width of the code that took it — and not by length class,
  /// which is why the escape's code is <c>11111111</c>; the table is built the way the reference
  /// builds it so the two halves of this codec cannot drift apart.
  /// </summary>
  private static readonly (uint Code, int Length)[] _CodesByValue = BuildCodes();

  /// <summary>The shift every picture is coded at: the finest the reference's decoder honours.</summary>
  private const int _Shift = 1;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;

  private Wnv1VideoEncoder(MediaStreamInfo stream) {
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
    this._width = stream.Width;
    this._height = stream.Height;
    this._chromaWidth = stream.Width / 2;
  }

  public static string CodecName => "Winnov WNV1 (WNV1)";

  public static CodecTag Codec => _Tag;

  public static Wnv1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("WNV1 can only encode a video stream.");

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
        + "divide evenly — the decoder refuses the same width and for the same reason.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"WNV1 geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    // The picture's planes at this codec's own sample siting — luma at the full width, each chroma
    // plane at half of it — which is the form the decoder hands back and the form the bitstream codes.
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv422P8, this._chromaWidth, this._height);

    var lumaSamples = this._width * this._height;
    var chromaSamples = this._chromaWidth * this._height;
    var cbBase = lumaSamples;
    var crBase = lumaSamples + chromaSamples;

    // Every sample costs at most an escape: eight code bits and the seven behind it.
    var samples = 2L * this._width * this._height;
    var data = new byte[8 + (int)((15L * samples + 7) / 8)];

    // The header: the shift in the third byte's high nibble — seven asks for a shift of one — and
    // the picture's own size restated at bytes four through seven, the way the films carry it. The
    // reference reads neither.
    data[2] = (byte)((8 - _Shift) << 4);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4, 2), (ushort)this._width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6, 2), (ushort)this._height);

    var writer = new BitWriter(data, 8);
    var prevY = 0;
    var prevU = 0;
    var prevV = 0;

    for (var row = 0; row < this._height; ++row) {
      var lumaRow = row * this._width;
      var chromaRow = row * this._chromaWidth;

      for (var i = 0; i < this._chromaWidth; ++i) {
        // The macropixel's four samples in the order the reference codes them, each snapped onto the
        // grid and coded against the prediction the decoder will hold for it.
        WriteSample(ref writer, Quantise(planes[lumaRow + i * 2]), ref prevY);
        WriteSample(ref writer, Quantise(planes[cbBase + chromaRow + i]), ref prevU);
        WriteSample(ref writer, Quantise(planes[lumaRow + i * 2 + 1]), ref prevY);
        WriteSample(ref writer, Quantise(planes[crBase + chromaRow + i]), ref prevV);
      }
    }

    // The bit position counts the header's bits already behind it, so rounding it up to whole bytes
    // gives the packet's whole length, header included.
    Array.Resize(ref data, (writer.BitPosition + 7) / 8);
    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);

    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>A sample snapped onto the grid of even values: ties upward, and the top snaps down to two hundred and fifty-four.</summary>
  private static int Quantise(int sample) => sample >= 255 ? 254 : (sample + 1) & ~1;

  /// <summary>
  /// One sample: the delta from the running prediction when the code's signed values reach it, the
  /// escape carrying the value outright when they do not, and the prediction moved to the value either way.
  /// </summary>
  private static void WriteSample(ref BitWriter writer, int value, ref int prediction) {
    var delta = value - prediction;
    var scaled = delta >> 1; // Both live on the grid of even values, so the halving is exact.

    if (scaled is >= -7 and <= 7) {
      var (code, length) = _CodesByValue[scaled + 7];
      writer.WriteCode(code, length);
    } else {
      var (escape, escapeLength) = _CodesByValue[8 + 7];
      writer.WriteCode(escape, escapeLength);
      writer.WriteBits((uint)(value >> _Shift), 8 - _Shift);
    }

    prediction = value;
  }

  private static (uint Code, int Length)[] BuildCodes() {
    var codes = new (uint Code, int Length)[16];
    var code = 0UL;

    foreach (var (symbol, length) in _CodeTable) {
      // The value the row carries is its symbol less seven, and the array is indexed by value plus
      // seven — which is the symbol itself — so the row lands where its value will be looked for.
      codes[symbol] = ((uint)code, length);
      code += 1UL << (32 - length);
    }

    return codes;
  }

  /// <summary>
  /// The picture's bitstream, written least-significant-first inside every byte — the order the
  /// reference's little-endian reader reads in — with each code's bits in the order they appear in
  /// the code, first bit out first.
  /// </summary>
  private ref struct BitWriter {
    private readonly byte[] _data;

    internal BitWriter(byte[] data, int headerBytes) {
      this._data = data;
      this.BitPosition = headerBytes * 8;
    }

    /// <summary>The bits written so far, the header's bits already counted.</summary>
    internal int BitPosition { get; private set; }

    /// <summary>The next <paramref name="count"/> bits of <paramref name="value"/>, bit zero first.</summary>
    internal void WriteBits(uint value, int count) {
      for (var i = 0; i < count; ++i) {
        if ((value & (1u << i)) != 0)
          this._data[this.BitPosition >> 3] |= (byte)(1 << (this.BitPosition & 7));
        this.BitPosition++;
      }
    }

    /// <summary>A code's bits in the order they appear in the code, the code's first bit out first.</summary>
    internal void WriteCode(uint code, int length) {
      for (var i = 0; i < length; ++i) {
        if ((code & (1u << (31 - i))) != 0)
          this._data[this.BitPosition >> 3] |= (byte)(1 << (this.BitPosition & 7));
        this.BitPosition++;
      }
    }
  }
}