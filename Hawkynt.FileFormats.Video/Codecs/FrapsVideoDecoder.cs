using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Fraps;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Fraps (<c>FPS1</c>): the lossless capture codec of the Fraps game recorder, in the six
/// versions its header byte names.
/// </summary>
/// <remarks>
/// Fraps is an entirely intra-frame codec — every picture is decoded on its own, and the only thing
/// a frame ever predicts from is itself: the Huffman-coded versions store a plane as deltas down the
/// columns of that plane, and the raw versions are shufflings of the picture's own bytes. So there is
/// no picture kept between packets, and a packet that says "the same as the one before" (bit 31 on the
/// raw versions, an eight-byte packet on the coded ones) produces no picture at all rather than a copy
/// of one — exactly as FFmpeg's decoder drops it.
/// <para/>
/// <b>The six versions.</b> Version 0 is a reordered YUV 4:2:0, six thirty-two-bit words a group of
/// eight pixels laid out two luminance rows, a chroma row's worth of Cr and then Cb; it demands a
/// picture a multiple of eight wide and two tall. Version 1 is an upside-down BGR24 picture, or — when
/// the second header byte is two — a palette and indexed bytes. Versions 2 and 4 are Huffman-coded
/// YUV 4:2:0 planes, each plane a table of 256 counts followed by its own coded data, decoded with a
/// prediction down the columns and a half-shift added to the first chroma row. Versions 3 and 5 are
/// the same Huffman coding over an RGB picture stored bottom-up in three interleaved planes that are
/// really a green plane with the blue and red stored as deltas from it, summed back on at the end.
/// <para/>
/// <b>The coded versions are converted from FFmpeg.</b> The Huffman tree, the codeword assignment and
/// the byte-swapped, most-significant-bit-first reading of the coded data are FFmpeg's, down to the
/// tie-breaking; see <c>Fraps/FrapsHuffman.cs</c> and the notice beside it. A different Huffman tree
/// over the same counts would decode the same bytes to noise, so the shape is not negotiable.
/// <para/>
/// <b>Measured.</b> Every picture of every Fraps film in FFmpeg's FATE suite — one for each of the
/// six versions — decodes here byte for byte equal to FFmpeg's own decode of the same file.
/// <para/>
/// <b>What it refuses by name.</b> A version above five, which FFmpeg itself marks as a feature
/// nobody has written; a raw or palette frame whose length is not what the picture and header say it
/// must be; a coded frame that does not open with the tag its plane offsets are described by, or whose
/// plane offsets run out of the packet or overlap; and a coded plane too small to hold its 256 counts.
/// None of these is swallowed into a blank or repeated picture, because a genuine Fraps frame can be
/// almost entirely one repeated value and a refusal would be indistinguishable from working.
/// </remarks>
public sealed class FrapsVideoDecoder : IVideoCodecDecoder<FrapsVideoDecoder> {

  /// <summary>The four-character code Fraps is named by in the files; containers spell it in case they like.</summary>
  private static readonly CodecTag[] _Tags = [CodecTag.FromCharacters("FPS1")];

  /// <summary>
  /// The tag the three plane offsets of a coded frame are described by, <c>FPSx</c> little-endian:
  /// <c>'F' | 'P' &lt;&lt; 8 | 'S' &lt;&lt; 16 | 'x' &lt;&lt; 24</c>.
  /// </summary>
  private const uint _PlaneTag = 0x7853_5046;

  private readonly int _width;
  private readonly int _height;

  public static string CodecName => "Fraps";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      return false;

    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return false;
  }

  /// <summary>
  /// Builds a decoder for one stream.
  /// </summary>
  /// <remarks>
  /// Unlike most codecs in this package, Fraps is read here from the stream and not from the frame: a
  /// Fraps frame header states its version and nothing else, so the picture size — which every version
  /// needs to know where its pixels go — is the size the container's stream header gives, as it is for
  /// FFmpeg's decoder too.
  /// </remarks>
  public static FrapsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException(
        $"A Fraps stream states a picture of {stream.Width}x{stream.Height}, which has no pixels to decode.");

    return new(stream.Width, stream.Height);
  }

  private FrapsVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  /// <summary>Decodes one packet, which for this codec is one whole frame — or, for a frame that says
  /// it is the same as the one before, no picture at all.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < 4)
      throw new InvalidDataException(
        $"A Fraps packet is {data.Length} byte(s), too short to hold the four-byte header every frame opens with.");

    var header = BinaryPrimitives.ReadUInt32LittleEndian(data);
    var version = (int)(header & 0xff);
    var isPalette = data[1] == 2 && version == 1;
    var headerSize = (header & (1u << 30)) != 0 ? 8 : 4;

    if (version > 5)
      throw new NotSupportedException(
        $"Fraps version {version} is not implemented; the versions this decoder reads run from 0 to 5, and "
        + "FFmpeg marks anything above that as a feature nobody has written either.");

    var body = data.Slice(headerSize);

    if (isPalette)
      return _DecodePalette(body, out frame);

    if (version < 2)
      return _DecodeRaw(body, header, headerSize, version, out frame);

    return _DecodeCoded(body, data.Length, version, out frame);
  }

  // ============================================================================================
  // The raw versions: 0 (reordered YUV 4:2:0) and 1 (upside-down BGR24, or a palette)
  // ============================================================================================

  private bool _DecodeRaw(ReadOnlySpan<byte> body, uint header, int headerSize, int version, out RawImage frame) {
    // Bit 31 says this frame is the same as the one before it, and the packet carries no pixels. No
    // picture comes back — the frame before stands, as it does in FFmpeg's decoder.
    if ((header & (1u << 31)) != 0) {
      frame = null!;
      return false;
    }

    var needed = this._width * this._height * 3;
    if (version == 0)
      needed /= 2;
    needed += headerSize;

    if (body.Length + headerSize != needed)
      throw new InvalidDataException(
        $"A Fraps version {version} frame holds {body.Length + headerSize} bytes where its "
        + $"{this._width}x{this._height} picture needs {needed}.");

    return version == 0 ? _DecodeVersion0(body, out frame) : _DecodeVersion1(body, out frame);
  }

  /// <summary>Version 0: a reordered YUV 4:2:0, six words to a group of eight pixels.</summary>
  private bool _DecodeVersion0(ReadOnlySpan<byte> body, out RawImage frame) {
    if ((this._width % 8) != 0 || (this._height % 2) != 0)
      throw new InvalidDataException(
        $"A Fraps version 0 frame is {this._width}x{this._height}, and that layout needs a picture a multiple of "
        + "eight pixels wide and two tall.");

    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    var pixels = new byte[this._width * this._height + 2 * chromaWidth * chromaHeight];

    var luma = 0;
    var cbCr = this._width * this._height;
    var at = 0;
    for (var row = 0; row < this._height / 2; ++row) {
      // Two luminance rows and the chroma row beneath them, read eight pixels at a time. Every word
      // is copied whole: the source and the destination are both little-endian, so the bytes keep the
      // order they arrive in and this is a shuffle, not a conversion.
      var topRow = luma + (row * 2) * this._width;
      var bottomRow = luma + (row * 2 + 1) * this._width;
      var cr = cbCr + row * chromaWidth;
      var cb = cbCr + chromaWidth * chromaHeight + row * chromaWidth;

      for (var x = 0; x < this._width; x += 8) {
        body.Slice(at, 8).CopyTo(pixels.AsSpan(topRow));
        body.Slice(at + 8, 8).CopyTo(pixels.AsSpan(bottomRow));
        body.Slice(at + 16, 4).CopyTo(pixels.AsSpan(cr));
        body.Slice(at + 20, 4).CopyTo(pixels.AsSpan(cb));
        at += 24;
        topRow += 8;
        bottomRow += 8;
        cr += 4;
        cb += 4;
      }
    }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    return true;
  }

  /// <summary>Version 1: an upside-down BGR24 picture.</summary>
  private bool _DecodeVersion1(ReadOnlySpan<byte> body, out RawImage frame) {
    var pixels = new byte[this._width * this._height * 3];
    var rowLength = this._width * 3;

    for (var row = 0; row < this._height; ++row)
      body.Slice(row * rowLength, rowLength).CopyTo(pixels.AsSpan((this._height - row - 1) * rowLength));

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Bgr24, PixelData = pixels };
    return true;
  }

  private bool _DecodePalette(ReadOnlySpan<byte> body, out RawImage frame)
    => throw new NotSupportedException(
      "Fraps' palette mode — a version 1 frame whose second header byte is two, carrying a 256-entry "
      + "palette and indexed bytes — is not implemented; no published Fraps film uses it and this "
      + "package's pictures carry no palette to write it into.");

  // ============================================================================================
  // The coded versions: 2 and 4 (Huffman YUV 4:2:0), 3 and 5 (Huffman RGB)
  // ============================================================================================

  private bool _DecodeCoded(ReadOnlySpan<byte> body, int packetSize, int version, out RawImage frame) {
    // An eight-byte packet is a coded frame that says it is the same as the one before and carries no
    // planes; no picture comes back, as in FFmpeg's decoder.
    if (packetSize == 8) {
      frame = null!;
      return false;
    }

    if (body.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(body) != _PlaneTag)
      throw new InvalidDataException(
        "A Fraps Huffman-coded frame does not open with the FPSx tag its three plane offsets are stated after.");

    if (packetSize < 3 * 1024 + 24)
      throw new InvalidDataException(
        $"A Fraps Huffman-coded frame is {packetSize} bytes, too small for three planes of 1024 bytes of counts "
        + "plus the tag and offsets that locate them.");

    // The three plane offsets, each relative to the start of the body, each past the 1024 bytes of
    // counts the plane before it holds.
    var offsets = new uint[4];
    for (var i = 0; i < 3; ++i) {
      offsets[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + i * 4, 4));
      if (offsets[i] >= (uint)body.Length || (i > 0 && (long)offsets[i] <= (long)offsets[i - 1] + 1024))
        throw new InvalidDataException(
          $"Fraps plane {i} of a Huffman-coded frame is stated at offset {offsets[i]}, which is outside the "
          + $"{body.Length}-byte body or leaves the plane before it of no room.");
    }

    offsets[3] = (uint)body.Length;

    return version is 3 or 5 ? _DecodeCodedRgb(body, offsets, out frame) : _DecodeCodedYuv(body, offsets, out frame);
  }

  private bool _DecodeCodedYuv(ReadOnlySpan<byte> body, uint[] offsets, out RawImage frame) {
    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    var lumaSize = this._width * this._height;
    var chromaSize = chromaWidth * chromaHeight;
    var pixels = new byte[lumaSize + 2 * chromaSize];

    // Luminance first at full size, then the two chroma planes at half — the first row of each of
    // them taking the half-shift that turns a stored delta back into a chroma sample.
    _DecodePlane(pixels, 0, this._width, this._width, this._height,
      body.Slice(ToInt(offsets[0])), ToInt(offsets[1] - offsets[0]), offsetFirstRow: false, step: 1);
    _DecodePlane(pixels, lumaSize, chromaWidth, this._width / 2, this._height / 2,
      body.Slice(ToInt(offsets[1])), ToInt(offsets[2] - offsets[1]), offsetFirstRow: true, step: 1);
    _DecodePlane(pixels, lumaSize + chromaSize, chromaWidth, this._width / 2, this._height / 2,
      body.Slice(ToInt(offsets[2])), ToInt(offsets[3] - offsets[2]), offsetFirstRow: true, step: 1);

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    return true;
  }

  private bool _DecodeCodedRgb(ReadOnlySpan<byte> body, uint[] offsets, out RawImage frame) {
    var pixels = new byte[this._width * this._height * 3];
    var rowLength = this._width * 3;

    // Three planes, one per colour channel, written bottom row first into the one picture: the first
    // plane the blue channel's deltas, the second the green they are deltas from, the third the red.
    for (var channel = 0; channel < 3; ++channel)
      _DecodePlane(pixels, channel + rowLength * (this._height - 1), -rowLength, this._width, this._height,
        body.Slice(ToInt(offsets[channel])), ToInt(offsets[channel + 1] - offsets[channel]),
        offsetFirstRow: false, step: 3);

    // The stored picture is a green plane with blue and red held as deltas from it; sum the green
    // back on to give the real colours.
    for (var at = 0; at < pixels.Length; at += 3) {
      pixels[at] = (byte)(pixels[at] + pixels[at + 1]);
      pixels[at + 2] = (byte)(pixels[at + 2] + pixels[at + 1]);
    }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Bgr24, PixelData = pixels };
    return true;
  }

  /// <summary>
  /// Decodes one Huffman-coded plane into the picture: its 256 counts build the tree, its coded data
  /// is read bit by bit, and every sample is a delta added to the one above it in the same column.
  /// </summary>
  /// <param name="pixels">The picture the plane is written into.</param>
  /// <param name="start">Where the plane's first sample goes.</param>
  /// <param name="stride">How far apart one row of the plane's samples sits in the picture — negative
  /// for the bottom-up RGB versions, where it counts upwards through memory.</param>
  /// <param name="width">How many samples a row holds.</param>
  /// <param name="height">How many rows the plane holds.</param>
  /// <param name="src">The plane: 1024 bytes of counts, then its coded data.</param>
  /// <param name="size">How many bytes the plane holds in all.</param>
  /// <param name="offsetFirstRow">Whether the first row's samples take a half-shift, as the chroma
  /// planes' do, turning the stored deltas back into chroma.</param>
  /// <param name="step">How far apart consecutive samples of a row sit in the picture — three for the
  /// interleaved RGB channels, one for the planar ones.</param>
  private static void _DecodePlane(
    byte[] pixels, int start, int stride, int width, int height,
    ReadOnlySpan<byte> src, int size, bool offsetFirstRow, int step) {

    if (size < 1024)
      throw new InvalidDataException(
        $"A Fraps Huffman-coded plane is {size} bytes, smaller than the 1024 bytes its 256 counts occupy.");

    var counts = new uint[256];
    for (var i = 0; i < 256; ++i)
      counts[i] = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(i * 4, 4));
    var table = FrapsHuffmanTable.Build(counts);

    // The coded data follows the counts, and FFmpeg reads it with every four-byte word reversed and
    // then the bits taken most-significant-first from the result. Both are done here, the reversal
    // leaving any trailing partial word as it was.
    var codedSize = size - 1024;
    var coded = src.Slice(1024, codedSize);
    var swapped = new byte[codedSize];
    for (var word = 0; word < codedSize / 4; ++word) {
      swapped[word * 4] = coded[word * 4 + 3];
      swapped[word * 4 + 1] = coded[word * 4 + 2];
      swapped[word * 4 + 2] = coded[word * 4 + 1];
      swapped[word * 4 + 3] = coded[word * 4];
    }

    var reader = new FrapsBitReader(swapped);
    var rowAt = start;
    for (var row = 0; row < height; ++row) {
      var at = rowAt;
      for (var i = 0; i < width * step; i += step) {
        var sample = table.Decode(ref reader);
        if (row > 0)
          sample = (byte)(sample + pixels[at - stride]);
        else if (offsetFirstRow)
          sample = (byte)(sample + 0x80);
        pixels[at] = sample;
        at += step;
      }

      rowAt += stride;
    }
  }

  private static int ToInt(uint value) {
    if (value > int.MaxValue)
      throw new InvalidDataException($"A Fraps plane offset of {value} does not fit a packet this decoder reads.");
    return (int)value;
  }
}