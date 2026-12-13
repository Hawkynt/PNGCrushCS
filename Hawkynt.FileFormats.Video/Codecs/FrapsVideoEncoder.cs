using System;
using System.Buffers.Binary;
using FileFormat.Bmp;
using FileFormat.Codecs.Fraps;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Fraps (<c>FPS1</c>): the lossless capture codec of the Fraps game recorder, writing its
/// newest version — a twenty-four-bit picture as three Huffman-coded planes, every picture whole and
/// predicting from nothing but itself.
/// </summary>
/// <remarks>
/// <b>The mirror of <see cref="FrapsVideoDecoder"/>, and the same reading of the format.</b> The
/// decoder's remarks carry where the coding was read from and what had to be measured to settle it;
/// what is worth repeating here is the one thing this encoder is built around: <b>the picture is
/// stored as a green plane with the blue and red held as deltas from it, each plane stored bottom row
/// first and coded as deltas down its own columns, and the three planes' Huffman tables rebuilt from
/// 256 counts the decoder reads back.</b> So the encoder splits each picture into those three planes,
/// differences them down the columns the same way, builds a tree from the symbol counts exactly as the
/// decoder's tree is built from the counts it reads, and writes each symbol's codeword — the codeword
/// the decoder's own trie would have assigned that symbol, taken off the same canonical assignment in
/// <see cref="FrapsHuffmanTable"/>. A tree that differed would give the same code lengths but different
/// bit patterns, and the decoder would read the picture back as noise.
/// <para/>
/// <b>Why version 5 and not another.</b> Version 5 codes an RGB picture, which is what a
/// twenty-four-bit source already is, so no colour conversion stands between the picture that goes in
/// and the picture that comes back — the round trip is exact by construction rather than by a
/// conversion that could lose a sample. The version-2 YUV coding would demand a colour conversion the
/// format does not give back losslessly, and the raw versions state every byte uncompressed. Version 5
/// is the compressed form the format has, and the one a screen capture wants.
/// <para/>
/// <b>What is written.</b> Every packet is a whole picture: an eight-byte header naming version 5, the
/// <c>FPSx</c> tag, three plane offsets, and three planes — a thousand and twenty-four bytes of symbol
/// counts each, then their coded data. The coded data is written most-significant-bit-first and then
/// reversed word for word, which is the decoder's reading run backwards; the trailing partial word is
/// padded to a whole word so no codeword is lost in it. Fraps is an entirely intra-frame codec, so
/// every packet is a key frame and nothing is ever held back.
/// <para/>
/// <b>What is accepted.</b> Any picture that converts to eight-bit colour without changing a sample —
/// RGB and BGR with or without alpha, grey, palettised, 5-6-5 — with alpha dropped, the format having
/// no place for it. Deeper, floating-point and YUV pictures are refused by name rather than quantised.
/// The depth is twenty-four bits and nothing else: the decoder reads no other, so a stream written at
/// another depth would be one nothing here could read back.
/// <para/>
/// <b>Measured.</b> The pictures written here were muxed into an AVI and handed to ffmpeg, whose
/// <c>bgr24</c> output was compared sample for sample against the pictures that went in: thirty
/// pictures over five sequences of six — sizes 1x1, 17x13, 64x48, 100x60 and 320x240, of noise,
/// patches, shifts and a frame identical to the one before — came back with no differing sample.
/// That is the check that ties the encoder to the format rather than only to the decoder beside it,
/// since a decoder and an encoder written from the same reading agree with each other whether or not
/// that reading is right.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class FrapsVideoEncoder : IVideoCodecEncoder<FrapsVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FPS1");

  /// <summary>The version written: Huffman-coded RGB, the newest the format has.</summary>
  private const int _Version = 5;

  /// <summary>
  /// The tag the three plane offsets of a coded frame are stated after, <c>FPSx</c> little-endian:
  /// <c>'F' | 'P' &lt;&lt; 8 | 'S' &lt;&lt; 16 | 'x' &lt;&lt; 24</c>.
  /// </summary>
  private const uint _PlaneTag = 0x7853_5046;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;

  private FrapsVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;

    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: stream.Width,
      Height: stream.Height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: stream.Width * stream.Height * 3,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);

    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);

    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Fraps";

  public static CodecTag Codec => _Tag;

  /// <summary>Builds an encoder for the stream described, refusing a depth the coding is not read at.</summary>
  public static FrapsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("The Fraps codec can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException(
        $"A Fraps encoder needs the picture size up front; {stream.Width}x{stream.Height} was supplied.");
    if ((long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new NotSupportedException(
        $"A picture of {stream.Width}x{stream.Height} is more bytes than a Fraps frame can hold.");
    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException(
        $"Video stream {stream.Index} asks for {stream.BitsPerPixel} bits per pixel. Fraps version 5 is written at "
        + "twenty-four bits a pixel and nothing else, since nothing here reads another depth back.");

    return new(stream);
  }

  /// <summary>Codes one picture into a whole, self-contained frame.</summary>
  /// <remarks>
  /// Always produces a packet and always a key frame: Fraps holds no frame back and predicts from
  /// nothing but the picture being coded, so there is no state between packets and no frame that is
  /// anything less than whole.
  /// </remarks>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
    var source = picture.PixelData!;

    var blueDeltas = _EncodePlane(source, 0);
    var greens = _EncodePlane(source, 1);
    var redDeltas = _EncodePlane(source, 2);

    // The eight-byte header names version 5 and pads to eight bytes with bit 30; the four bytes after
    // the header word are the padding the format ignores, and stay zero.
    var packetBytes = new byte[8 + 16 + blueDeltas.Length + greens.Length + redDeltas.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(packetBytes, (uint)_Version | (1u << 30));

    var body = packetBytes.AsSpan(8);
    BinaryPrimitives.WriteUInt32LittleEndian(body, _PlaneTag);
    BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(4), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(8), (uint)(16 + blueDeltas.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(12), (uint)(16 + blueDeltas.Length + greens.Length));
    blueDeltas.CopyTo(body.Slice(16));
    greens.CopyTo(body.Slice(16 + blueDeltas.Length));
    redDeltas.CopyTo(body.Slice(16 + blueDeltas.Length + greens.Length));

    packet = new(
      this._stream.Index,
      packetBytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  // ============================================================================================
  // One plane
  // ============================================================================================

  /// <summary>
  /// Codes one of the picture's three planes — the blue deltas, the greens, or the red deltas — into
  /// its thousand and twenty-four bytes of symbol counts and its coded data.
  /// </summary>
  /// <remarks>
  /// The plane is read bottom row first, the way the decoder writes it, and each row is stored as
  /// deltas down the columns from the row beneath it, which is the prediction the decoder adds back.
  /// The counts of those deltas build the tree, and the tree's codewords — the same ones the decoder's
  /// trie assigns — are written most-significant-bit-first and then reversed word for word, the
  /// decoder's reading run backwards. The coded data is padded to a whole word so the decoder's
  /// reversal has no trailing partial word to leave as it was.
  /// </remarks>
  /// <param name="source">The picture as twenty-four-bit BGR, top row first.</param>
  /// <param name="channel">Which plane: zero the blue deltas, one the greens, two the red deltas.</param>
  private byte[] _EncodePlane(byte[] source, int channel) {
    var rowLength = this._width * 3;
    var symbols = new byte[this._width * this._height];
    var counts = new uint[256];
    var below = new byte[this._width];

    for (var row = 0; row < this._height; ++row) {
      // The plane's first row is the picture's last, and each plane row up from there.
      var rowBase = (this._height - 1 - row) * rowLength;
      for (var x = 0; x < this._width; ++x) {
        var at = rowBase + x * 3;
        var value = channel switch {
          0 => (byte)(source[at] - source[at + 1]),
          1 => source[at + 1],
          _ => (byte)(source[at + 2] - source[at + 1]),
        };

        // The first row is stored as it is; every row above it is stored as the difference from the
        // row beneath, which is what the decoder adds back to rebuild the plane.
        var symbol = row == 0 ? value : (byte)(value - below[x]);
        symbols[row * this._width + x] = symbol;
        counts[symbol]++;
        below[x] = value;
      }
    }

    var table = FrapsHuffmanTable.Build(counts);
    var writer = new FrapsBitWriter(Math.Max(1024, this._width * this._height));
    for (var i = 0; i < symbols.Length; ++i) {
      var (code, length) = table.GetCodeword(symbols[i]);
      writer.Write(code, length);
    }

    var bits = writer.Bytes();
    var codedSize = (bits.Length + 3) & ~3;
    var coded = new byte[codedSize];
    bits.CopyTo(coded);
    for (var word = 0; word < codedSize / 4; ++word) {
      (coded[word * 4], coded[word * 4 + 3]) = (coded[word * 4 + 3], coded[word * 4 + 0]);
      (coded[word * 4 + 1], coded[word * 4 + 2]) = (coded[word * 4 + 2], coded[word * 4 + 1]);
    }

    var plane = new byte[1024 + codedSize];
    for (var i = 0; i < 256; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(plane.AsSpan(i * 4, 4), counts[i]);
    coded.CopyTo(plane, 1024);
    return plane;
  }
}