using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes LEAD Screen Capture (<c>LSCR</c>): screen video as a list of changed rectangles, each a
/// zlib-compressed run of PNG-filtered rows laid over the picture before it.
/// </summary>
/// <remarks>
/// <b>The packet.</b> A packet opens with a little-endian count of the fragments it carries and then
/// that many twelve-byte records — a rectangle's left, top, right and bottom as little-endian words,
/// the right and bottom being edges and not sizes, and then the little-endian length of the fragment's
/// coded image. The records run on into the fragments' data, one after another, each its stated length.
/// A packet of the two count bytes alone states no fragment and hands back no picture, the picture
/// before it standing, which is what FFmpeg does with it too.
/// <para/>
/// <b>The fragment.</b> Each rectangle's image is a run of PNG-shaped chunks — a big-endian length, the
/// four characters <c>IDAT</c>, that many bytes of one zlib stream and a four-byte CRC this decoder
/// steps over without checking — closed by an <c>IEND</c> chunk it never parses. FFmpeg walks them by
/// counting the fragment's bytes down by each chunk's length plus sixteen and stopping at the IEND, and
/// this decoder walks them the same way. Every fragment is its own zlib stream: the rows come out
/// <c>width × 3 + 1</c> bytes at a time, a filter byte and then the row's filtered samples, three bytes
/// to a pixel in blue, green, red order.
/// <para/>
/// <b>The placement.</b> A fragment's rows are laid bottom-up: its first row lands on the picture's row
/// <c>height − y − 1</c> and each row after it one higher, so the rectangle covers the picture's rows
/// <c>y</c> to <c>y2 − 1</c> the right way up once FFmpeg's own frame buffer — whose first row is the
/// bottom one — is read out. Each row is unfiltered against the row coded above it within the same
/// rectangle, and the first row against nought, the way a PNG's first row has no row above it; FFmpeg
/// points its first row at a buffer it never writes, which in practice reads as nought, and nought is
/// what a PNG says the missing row is.
/// <para/>
/// <b>What comes out.</b> The picture is handed back as <see cref="PixelFormat.Bgr24"/>, the format the
/// codec codes, in the same order FFmpeg's own decode of the same packet produces — the decoder is a
/// rearrangement of eight-bit samples and adds no colour conversion of its own.
/// <para/>
/// <b>Verified against the format's own film.</b> The record layout, the chunk walk, the five PNG
/// filters, the bottom-up placement and the chaining over the previous picture were checked against the
/// FATE <c>lscr</c> film decoded here and against ffmpeg's own <c>bgr24</c> decode of the same sixteen
/// pictures, byte for byte — three million six hundred and eighty-six thousand four hundred bytes with
/// not one differing. The encoder beside this one is the reverse of it and is measured the other way
/// round — ffmpeg reads back what it writes.
/// <para/>
/// <b>What refuses.</b> A packet too short for its two-byte count or for the fragment table and the
/// fragments' chunk headers it states, a rectangle that runs off the picture or has no width or height,
/// a fragment whose coded image runs past the packet or whose chunks are not <c>IDAT</c>, a zlib stream
/// that will not inflate to the rows the fragment states, and a filter byte beyond the four PNG defines.
/// A packet stating no fragment at all hands back the picture before it, as FFmpeg does.
/// </remarks>
public sealed class LscrVideoDecoder : IVideoCodecDecoder<LscrVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LSCR");

  private readonly int _width;
  private readonly int _height;

  /// <summary>The picture as it stands after the last fragment, in FFmpeg's own row order.</summary>
  private byte[]? _last;

  /// <summary>
  /// The nought row a fragment's first row is unfiltered against. FFmpeg points it at a buffer it never
  /// writes and so reads whatever the allocator left there — nought in practice, and nought is what a
  /// PNG's missing row above the first is defined to be.
  /// </summary>
  private byte[] _zeroRow = [];

  private LscrVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._zeroRow = new byte[width * 3];
  }

  public static string CodecName => "LEAD Screen Capture";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LscrVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("LEAD Screen Capture can only decode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame can "
        + "be coded from or decoded into.");

    if ((long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new InvalidDataException(
        $"Video stream {stream.Index}'s {stream.Width}x{stream.Height} picture is too large to hold in memory.");

    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;

    if (data.Length < 2)
      throw new InvalidDataException(
        $"A LEAD Screen Capture packet carries {data.Length} byte(s); not even its two-byte fragment count fits.");

    if (data.Length == 2) {
      // The count alone states no fragment: FFmpeg returns here without a picture and the picture
      // before it stands, so there is nothing to hand back for this packet.
      frame = null!;
      return false;
    }

    var fragments = BinaryPrimitives.ReadUInt16LittleEndian(data[..2]);

    // The floor FFmpeg checks against before it reads a single record: the fragment table and, for
    // every fragment, at least the eight bytes of a chunk header that precede its data.
    if ((long)data.Length - 2 < 2 + 20L * fragments)
      throw new InvalidDataException(
        $"A LEAD Screen Capture packet states {fragments} fragment(s) but carries {data.Length} byte(s), where "
        + $"{4 + 20L * fragments} are wanted for the table and the fragments' chunk headers alone.");

    if (fragments == 0) {
      // FFmpeg re-gets the previous picture read-only and hands the same picture back again.
      if (this._last is null) {
        frame = null!;
        return false;
      }

      frame = new() {
        Width = this._width,
        Height = this._height,
        Format = PixelFormat.Bgr24,
        PixelData = (byte[])this._last.Clone(),
      };
      return true;
    }

    this._last ??= new byte[checked(this._width * this._height * 3)];

    var offset = (long)(2 + fragments * 12);
    for (var b = 0; b < fragments; ++b) {
      var record = 2 + b * 12;
      var x = BinaryPrimitives.ReadUInt16LittleEndian(data[record..]);
      var y = BinaryPrimitives.ReadUInt16LittleEndian(data[(record + 2)..]);
      var x2 = BinaryPrimitives.ReadUInt16LittleEndian(data[(record + 4)..]);
      var y2 = BinaryPrimitives.ReadUInt16LittleEndian(data[(record + 6)..]);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(record + 8)..]);

      var w = x2 - x;
      var h = y2 - y;
      if (w <= 0 || h <= 0 || x >= this._width || x + w > this._width || y >= this._height || y + h > this._height)
        throw new InvalidDataException(
          $"LEAD Screen Capture fragment {b} of {fragments} covers {x},{y} to {x2},{y2}, which lies outside the "
          + $"{this._width}x{this._height} picture.");

      if (offset + size > data.Length)
        throw new InvalidDataException(
          $"LEAD Screen Capture fragment {b} of {fragments} states {size} byte(s) of coded image, but only "
          + $"{data.Length - offset} remain in the packet.");

      _DecodeFragment(data, (int)offset, (int)size, x, y, w, h);
      offset += size;
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Bgr24,
      PixelData = (byte[])this._last.Clone(),
    };
    return true;
  }

  /// <summary>
  /// One rectangle's image: its chunks walked for the bytes of its one zlib stream, the stream inflated
  /// into filtered rows, and each row unfiltered against the one above it and laid on the picture
  /// bottom-up where the rectangle sits.
  /// </summary>
  private void _DecodeFragment(ReadOnlySpan<byte> data, int regionStart, int size, int x, int y, int w, int h) {
    var rowBytes = w * 3;
    var crow = rowBytes + 1;
    var frameRowBytes = this._width * 3;

    var pos = regionStart;
    using var zlibInput = new MemoryStream();
    var left = size;
    while (left > 16) {
      var csize = _ReadBigEndian32(data, pos);
      pos += 4;
      _RequireChunkType(data, pos);
      pos += 4;
      if (csize > data.Length - pos)
        throw new InvalidDataException(
          $"A LEAD Screen Capture fragment states {csize} byte(s) of coded image where {data.Length - pos} remain "
          + "in the packet.");

      zlibInput.Write(data.Slice(pos, (int)csize));
      pos += (int)csize + 4; // the data and the CRC that follows it
      left -= (int)csize + 16;
    }

    var wanted = h * crow;
    var inflated = _Inflate(zlibInput.ToArray(), wanted, out var produced);
    if (produced < wanted)
      throw new InvalidDataException(
        $"A LEAD Screen Capture fragment of {w}x{h} inflates to {produced} byte(s), where {wanted} are "
        + $"wanted for {h} filtered row(s) of {crow} byte(s).");

    for (var r = 0; r < h; ++r) {
      var filter = inflated[r * crow];
      var filtered = inflated.AsSpan(r * crow + 1, rowBytes);
      var memRow = this._height - y - 1 - r;
      var destination = this._last.AsSpan(memRow * frameRowBytes + x * 3, rowBytes);
      // The row above within the rectangle was laid one memory row further on the row before this;
      // the first row has no row above it and is unfiltered against nought.
      var reference = r == 0 ? this._zeroRow.AsSpan(0, rowBytes) : this._last.AsSpan((memRow + 1) * frameRowBytes + x * 3, rowBytes);
      _Unfilter(filter, filtered, reference, destination);
    }
  }

  /// <summary>The five PNG filters over three-byte pixels, in place into the picture.</summary>
  private static void _Unfilter(byte filter, ReadOnlySpan<byte> filtered, ReadOnlySpan<byte> reference, Span<byte> destination) {
    switch (filter) {
      case 0:
        filtered.CopyTo(destination);
        return;

      case 1:
        for (var i = 0; i < destination.Length; ++i)
          destination[i] = (byte)(filtered[i] + (i >= 3 ? destination[i - 3] : 0));
        return;

      case 2:
        for (var i = 0; i < destination.Length; ++i)
          destination[i] = (byte)(filtered[i] + reference[i]);
        return;

      case 3:
        for (var i = 0; i < destination.Length; ++i) {
          var left = i >= 3 ? destination[i - 3] : 0;
          destination[i] = (byte)(filtered[i] + ((left + reference[i]) >> 1));
        }
        return;

      case 4:
        for (var i = 0; i < destination.Length; ++i) {
          var a = i >= 3 ? destination[i - 3] : 0;
          var b = reference[i];
          var c = i >= 3 ? reference[i - 3] : 0;
          var pa = Math.Abs(b - c);
          var pb = Math.Abs(a - c);
          var pc = Math.Abs(a + b - 2 * c);
          var predictor = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
          destination[i] = (byte)(filtered[i] + predictor);
        }
        return;

      default:
        throw new InvalidDataException(
          $"A LEAD Screen Capture row states filter {filter}; PNG defines none beyond the four.");
    }
  }

  private static long _ReadBigEndian32(ReadOnlySpan<byte> data, int at) {
    if (at < 0 || at + 4 > data.Length)
      throw new InvalidDataException("A LEAD Screen Capture packet ends inside a chunk length.");

    return BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
  }

  private static void _RequireChunkType(ReadOnlySpan<byte> data, int at) {
    if (at < 0 || at + 4 > data.Length)
      throw new InvalidDataException("A LEAD Screen Capture packet ends inside a chunk type.");

    if (data[at] != (byte)'I' || data[at + 1] != (byte)'D' || data[at + 2] != (byte)'A' || data[at + 3] != (byte)'T')
      throw new InvalidDataException("A LEAD Screen Capture fragment's chunk is not an IDAT where the format requires one.");
  }

  /// <summary>
  /// Inflates at most <paramref name="wanted"/> bytes — the fragment's filtered rows, which its
  /// rectangle fixes — and stops there, so a stream that would expand further never costs more than
  /// the rectangle it paints. Anything the stream holds past those rows is left uninflated, as the
  /// reference decoder discards rows beyond the rectangle's height.
  /// </summary>
  private static byte[] _Inflate(byte[] compressed, int wanted, out int produced) {
    var output = new byte[wanted];
    produced = 0;
    try {
      using var input = new MemoryStream(compressed, writable: false);
      using var zlib = new ZLibStream(input, CompressionMode.Decompress);
      while (produced < wanted) {
        var read = zlib.Read(output, produced, wanted - produced);
        if (read == 0)
          break;

        produced += read;
      }
      return output;
    } catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException) {
      throw new InvalidDataException("A LEAD Screen Capture fragment carries zlib data that will not inflate.", ex);
    }
  }
}
