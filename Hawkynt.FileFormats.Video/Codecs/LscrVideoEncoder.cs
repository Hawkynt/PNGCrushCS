using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes LEAD Screen Capture screen video (<c>LSCR</c>): changed rectangles laid over the picture
/// before them, each a zlib-compressed run of PNG-filtered rows.
/// </summary>
/// <remarks>
/// Inverse of <see cref="LscrVideoDecoder"/>, which is itself an adaptation of FFmpeg's
/// <c>libavcodec/lscrdec.c</c>; FFmpeg has no LSCR encoder, so the encoder is this package's own and
/// is measured the other way round — FFmpeg's decoder reads back what it writes.
/// <para/>
/// A packet opens with a little-endian count of the fragments it carries and then that many
/// twelve-byte records — a rectangle's left, top, right and bottom as little-endian words, the right
/// and bottom being edges — and then the fragments' coded images, one after another. The first
/// picture is a single fragment covering the whole picture, which is the key frame; each picture after
/// it is coded as one fragment over the bounding box of the pixels that changed since the picture
/// before, or the whole picture again when nothing changed. A fragment's image is a run of PNG-shaped
/// chunks — a big-endian length, the four characters <c>IDAT</c>, that many bytes of one zlib stream
/// and the four-byte CRC — closed by an <c>IEND</c>, and its rows are the rectangle's, bottom-up,
/// each a filter byte and the row's filtered samples with the filter that compresses it best of the
/// five PNG defines.
/// <para/>
/// Rows are coded bottom-up — a fragment's first row is the picture's bottom row — which is the order
/// the format lays them in and the order FFmpeg's own frame buffer reads out, so a film coded here
/// reads back the way up it was written. When <see cref="MediaStreamInfo.BitsPerPixel"/> is unset or
/// <c>24</c>, eight-bit BGR24 is coded; a stream stating any other depth is refused rather than
/// quantised, the codec being eight-bit colour only.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class LscrVideoEncoder : IVideoCodecEncoder<LscrVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LSCR");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _previous;
  private bool _hasReference;

  private LscrVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._previous = new byte[checked(this._width * this._height * 3)];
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
      BitsPerPixel = 24,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "LEAD Screen Capture";

  public static CodecTag Codec => _Tag;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static LscrVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("LEAD Screen Capture can only encode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"LEAD Screen Capture stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");

    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException(
        $"LEAD Screen Capture stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; the codec codes eight-bit BGR24 only and refuses rather than quantise.");

    if ((long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new InvalidDataException(
        $"LEAD Screen Capture stream {stream.Index}'s {stream.Width}x{stream.Height} picture is too large to hold in memory.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var prepared = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
    var current = prepared.PixelData;

    var minX = 0;
    var minY = 0;
    var maxX = this._width;
    var maxY = this._height;

    if (this._hasReference) {
      // The bounding box of the pixels that changed since the picture before; a picture that changed
      // nowhere is coded whole again, the way the first one is.
      var any = false;
      minX = this._width;
      minY = this._height;
      maxX = -1;
      maxY = -1;
      for (var y = 0; y < this._height; ++y) {
        var row = y * this._width * 3;
        for (var x = 0; x < this._width; ++x) {
          var at = row + x * 3;
          if (current[at] != this._previous[at]
            || current[at + 1] != this._previous[at + 1]
            || current[at + 2] != this._previous[at + 2]) {
            any = true;
            if (x < minX) minX = x;
            if (x + 1 > maxX) maxX = x + 1;
            if (y < minY) minY = y;
            if (y + 1 > maxY) maxY = y + 1;
          }
        }
      }

      if (!any) {
        minX = 0;
        minY = 0;
        maxX = this._width;
        maxY = this._height;
      }
    }

    var w = maxX - minX;
    var h = maxY - minY;
    var rowBytes = w * 3;
    var crow = rowBytes + 1;

    // The rows of the rectangle, coded bottom-up: the fragment's first row is the picture's bottom
    // row, each row after it one higher, the way the format lays them. The rectangle is filtered as a
    // standalone image — its first row against nought, each row after it against the row coded before
    // it within the rectangle, the way the decoder unfilter expects — and each row carries the one of
    // the five PNG filters whose filtered bytes measure smallest.
    var rows = new byte[h * crow];
    var previous = new byte[rowBytes]; // the row coded before this one, rebuilt as we go
    var rebuilt = new byte[rowBytes]; // the row being rebuilt, for the next row to predict from
    var scratch = new byte[rowBytes];
    for (var coded = 0; coded < h; ++coded) {
      var imageRow = maxY - 1 - coded;
      var srcRow = imageRow * this._width * 3 + minX * 3;

      // Each of the five filters is tried by rebuilding the row left to right under it — the first
      // row from nought, as the decoder's first row is — and the one whose filtered bytes measure
      // smallest is the one written. The reconstruction under the chosen filter is what the next row
      // predicts from, so the filtered bytes and the reconstruction agree byte for byte.
      var best = 0;
      var bestScore = long.MaxValue;
      for (var filter = 0; filter < 5; ++filter) {
        var score = 0L;
        Array.Clear(rebuilt, 0, rowBytes);
        for (var i = 0; i < rowBytes; ++i) {
          var a = i >= 3 ? rebuilt[i - 3] : 0;
          var b = previous[i];
          var c = i >= 3 ? previous[i - 3] : 0;
          var predictor = filter switch {
            1 => a,
            2 => b,
            3 => (a + b) >> 1,
            4 => _Paeth(a, b, c),
            _ => 0,
          };
          var filtered = (byte)(current[srcRow + i] - predictor);
          rebuilt[i] = (byte)(current[srcRow + i]); // the row reconstructs to itself under any filter
          scratch[i] = filtered;
          score += filtered <= 127 ? filtered : 256 - filtered;
        }

        if (score < bestScore) {
          bestScore = score;
          best = filter;
          scratch.CopyTo(rows.AsSpan(coded * crow + 1, rowBytes));
        }
      }

      rows[coded * crow] = (byte)best;
      (previous, rebuilt) = (rebuilt, previous);
      Array.Clear(rebuilt, 0, rowBytes);
    }

    current.CopyTo(this._previous, 0);
    this._hasReference = true;

    // The fragment's image: one zlib stream over the filtered rows, written as PNG-shaped chunks —
    // a big-endian length, the four characters IDAT, the data and the four-byte CRC — closed by an
    // IEND. The record's length covers the IEND too, the way the format counts a fragment.
    using var zlib = new MemoryStream();
    using (var compressor = new ZLibStream(zlib, CompressionLevel.Optimal, leaveOpen: true))
      compressor.Write(rows, 0, rows.Length);

    var idat = zlib.ToArray();
    var regionSize = 12 + idat.Length + 12; // IDAT header and CRC, then IEND and its CRC
    var packetSize = 2 + 12 + regionSize;

    var output = new byte[packetSize];
    var pos = 0;
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(pos, 2), 1);
    pos += 2;
    // The rectangle's left and right are measured from the left of the picture, but its top and bottom
    // from the bottom, the way the format lays rows out: a fragment whose picture rows run from minY to
    // maxY - 1 is stated with its top at height - maxY and its bottom at height - minY, so a decoder
    // placing the fragment's bottom-up rows lands them on those very picture rows.
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(pos, 2), (ushort)minX);
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(pos + 2, 2), (ushort)(this._height - maxY));
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(pos + 4, 2), (ushort)maxX);
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(pos + 6, 2), (ushort)(this._height - minY));
    BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(pos + 8, 4), (uint)regionSize);
    pos += 12;

    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(pos, 4), (uint)idat.Length);
    pos += 4;
    output[pos] = (byte)'I';
    output[pos + 1] = (byte)'D';
    output[pos + 2] = (byte)'A';
    output[pos + 3] = (byte)'T';
    pos += 4;
    idat.CopyTo(output, pos);
    pos += idat.Length;
    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(pos, 4), _Crc32("IDAT"u8, idat));
    pos += 4;

    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(pos, 4), 0);
    pos += 4;
    output[pos] = (byte)'I';
    output[pos + 1] = (byte)'E';
    output[pos + 2] = (byte)'N';
    output[pos + 3] = (byte)'D';
    pos += 4;
    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(pos, 4), _Crc32("IEND"u8, []));

    // A fragment covering the whole picture is the key frame the decoder recognises by its record;
    // one over a changed rectangle is not, and the packet says so rather than every packet claiming
    // to be a key frame.
    var isKeyFrame = minX == 0 && minY == 0 && maxX == this._width && maxY == this._height;

    packet = new(
      this._stream.Index,
      output,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  private static int _Paeth(int a, int b, int c) {
    var pa = Math.Abs(b - c);
    var pb = Math.Abs(a - c);
    var pc = Math.Abs(a + b - 2 * c);
    return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>The CRC-32 a chunk carries: over its four type characters and then its data.</summary>
  private static uint _Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data) {
    var crc = new System.IO.Hashing.Crc32();
    crc.Append(type);
    crc.Append(data);
    return crc.GetCurrentHashAsUInt32();
  }
}