using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes WINX, Winnov Video 2: YUV 4:2:2 in 8x8 tiles, each skipped or coded as deltas against
/// three running predictors.
/// </summary>
/// <remarks>
/// The mirror of <see cref="WinxVideoDecoder"/>, writing packets the way the vendor's
/// <c>wnvwinx.dll</c> writes them (see <c>Codecs/Winx/SPEC.md</c>).
/// <para/>
/// <b>The grid.</b> Tile mode three, the finer of the two, codes every sample onto the multiples of
/// four: a sample moves to the nearest one, ties upward, and two hundred and fifty-three and above
/// to two hundred and fifty-two, the grid's top — at most two levels from where it went in. A
/// picture already on that grid comes back exactly. A tile whose samples all sit on the multiples
/// of eight is also tried in mode one, and written that way when that is shorter.
/// <para/>
/// <b>The deltas</b> are taken modulo the grid with the decoder's eight-bit wrap, so a step from
/// nought to two hundred and fifty-two is the delta minus one; where no code of the book reaches,
/// the escape carries the sample outright.
/// <para/>
/// <b>Pictures.</b> The first picture and every thirtieth after it are key frames, every tile
/// coded. In between, a tile whose samples on the grid equal what the decoder already holds is
/// skipped, and the skips behind the last coded tile are left to the end-of-picture mode, as the
/// vendor's encoder leaves them. Every packet ends the way the vendor's do: the end-of-picture mode, zero bits to a
/// multiple of four bytes, and twelve zero bytes behind, for the vendor decoder reads ahead.
/// <para/>
/// <b>Verified against the vendor's decoder</b>: packets written here, muxed into AVI, decoded by
/// <c>wnvwinx.dll</c> under Wine to exactly the samples this package's decoder returns.
/// <para/>
/// <b>What refuses</b>: a stream that is not video, sides that are not multiples of eight, and a
/// picture wider than 1280 or taller than 1024 — the vendor's decoder refuses those as a bad size,
/// so nothing could play them back — and a frame whose geometry differs from the stream's.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class WinxVideoEncoder : IVideoCodecEncoder<WinxVideoEncoder> {

  /// <summary>A key frame is written first and then every this many pictures.</summary>
  internal const int KeyFrameInterval = 30;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;
  private readonly WinxCoding.BitWriter _fine = new();
  private readonly WinxCoding.BitWriter _coarse = new();
  private byte[]? _reference;
  private long _pictureNumber;

  private WinxVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = WinxCoding.Tag,
      Handler = WinxCoding.Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 24, // what the vendor's encoder states in its BITMAPINFOHEADER
      Language = stream.Language,
      Name = stream.Name,
    };
    this._width = stream.Width;
    this._height = stream.Height;
    this._chromaWidth = stream.Width / 2;
  }

  public static string CodecName => WinxCoding.CodecName;

  public static CodecTag Codec => WinxCoding.Tag;

  public static WinxVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    WinxCoding.ValidateGeometry(stream, "encode");

    if (stream.Width > WinxCoding.VendorMaximumWidth || stream.Height > WinxCoding.VendorMaximumHeight)
      throw new NotSupportedException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}; the vendor's WINX "
        + $"decoder refuses pictures larger than {WinxCoding.VendorMaximumWidth}x{WinxCoding.VendorMaximumHeight}, "
        + "so no player could read them back.");

    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"WINX geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");

    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv422P8, this._chromaWidth, this._height);
    for (var i = 0; i < planes.Length; ++i)
      planes[i] = _Quantise(planes[i]);

    var key = this._reference is null || this._pictureNumber % KeyFrameInterval == 0;
    var reference = this._reference ??= new byte[planes.Length];
    var lumaSamples = this._width * this._height;
    var chromaSamples = this._chromaWidth * this._height;
    var tilesAcross = this._width / WinxCoding.TileSize;
    var tiles = tilesAcross * (this._height / WinxCoding.TileSize);

    var writer = new WinxCoding.BitWriter();
    var lastCoded = 0L;
    for (var tile = 0; tile < tiles; ++tile) {
      var x = tile % tilesAcross * WinxCoding.TileSize;
      var y = tile / tilesAcross * WinxCoding.TileSize;

      if (!key && this._TileEquals(planes, reference, x, y, lumaSamples, chromaSamples)) {
        writer.Write(0, 1);
        continue;
      }

      this._fine.Clear();
      this._fine.Write(WinxCoding.FineMode, 4);
      this._CodeTile(this._fine, WinxCoding.FineMode, planes, x, y, lumaSamples, chromaSamples);

      var chosen = this._fine;
      if (this._TileOnCoarseGrid(planes, x, y, lumaSamples, chromaSamples)) {
        this._coarse.Clear();
        this._coarse.Write(WinxCoding.CoarseMode, 4);
        this._CodeTile(this._coarse, WinxCoding.CoarseMode, planes, x, y, lumaSamples, chromaSamples);
        if (this._coarse.BitCount < this._fine.BitCount)
          chosen = this._coarse;
      }

      writer.Append(chosen);
      lastCoded = writer.BitCount;
    }

    // The end mode skips every tile after it, so the skip bits behind the last coded tile are dropped,
    // as the vendor's encoder drops them.
    writer.Truncate(lastCoded);
    writer.Write(WinxCoding.EndMode, 4);
    planes.CopyTo(reference, 0);
    ++this._pictureNumber;

    packet = new(
      this._stream.Index,
      writer.ToArray(4, 12),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: key);
    return true;
  }

  /// <summary>A sample moved to the nearest multiple of four, ties upward, the top held at 252.</summary>
  private static byte _Quantise(byte sample) => (byte)Math.Min(252, (sample + 2) & ~3);

  private void _CodeTile(WinxCoding.BitWriter writer, int mode, byte[] planes, int x, int y, int lumaSamples, int chromaSamples) {
    var rawBits = WinxCoding.RawBits(mode);
    var shift = WinxCoding.Shift(mode);
    var predictedY = 0;
    var predictedU = 0;
    var predictedV = 0;

    for (var row = 0; row < WinxCoding.TileSize; ++row) {
      var lumaRow = (y + row) * this._width + x;
      var chromaRow = (y + row) * this._chromaWidth + x / 2;
      for (var pair = 0; pair < WinxCoding.TileSize / 2; ++pair) {
        _Sample(writer, planes[lumaRow + pair * 2], ref predictedY, rawBits, shift);
        _Sample(writer, planes[lumaSamples + chromaRow + pair], ref predictedU, rawBits, shift);
        _Sample(writer, planes[lumaRow + pair * 2 + 1], ref predictedY, rawBits, shift);
        _Sample(writer, planes[lumaSamples + chromaSamples + chromaRow + pair], ref predictedV, rawBits, shift);
      }
    }
  }

  /// <summary>One sample: the delta modulo the grid when the book reaches it, the escape and the raw value otherwise.</summary>
  private static void _Sample(WinxCoding.BitWriter writer, int value, ref int prediction, int rawBits, int shift) {
    var steps = 1 << rawBits;
    var delta = ((value - prediction) >> shift) & (steps - 1);
    if (delta >= steps / 2)
      delta -= steps;

    if (delta is >= -7 and <= 7) {
      var (code, length) = WinxCoding.DeltaCodes[delta + 7];
      writer.Write(code, length);
    } else {
      writer.Write(WinxCoding.EscapeCode, WinxCoding.EscapeLength);
      writer.Write((uint)(value >> shift), rawBits);
    }

    prediction = value;
  }

  private bool _TileOnCoarseGrid(byte[] planes, int x, int y, int lumaSamples, int chromaSamples) {
    for (var row = 0; row < WinxCoding.TileSize; ++row) {
      var lumaRow = (y + row) * this._width + x;
      var chromaRow = (y + row) * this._chromaWidth + x / 2;
      for (var i = 0; i < WinxCoding.TileSize; ++i)
        if ((planes[lumaRow + i] & 7) != 0)
          return false;
      for (var i = 0; i < WinxCoding.TileSize / 2; ++i)
        if ((planes[lumaSamples + chromaRow + i] & 7) != 0 || (planes[lumaSamples + chromaSamples + chromaRow + i] & 7) != 0)
          return false;
    }

    return true;
  }

  private bool _TileEquals(byte[] planes, byte[] reference, int x, int y, int lumaSamples, int chromaSamples) {
    for (var row = 0; row < WinxCoding.TileSize; ++row) {
      var lumaRow = (y + row) * this._width + x;
      var chromaRow = (y + row) * this._chromaWidth + x / 2;
      if (!planes.AsSpan(lumaRow, WinxCoding.TileSize).SequenceEqual(reference.AsSpan(lumaRow, WinxCoding.TileSize))
          || !planes.AsSpan(lumaSamples + chromaRow, WinxCoding.TileSize / 2).SequenceEqual(reference.AsSpan(lumaSamples + chromaRow, WinxCoding.TileSize / 2))
          || !planes.AsSpan(lumaSamples + chromaSamples + chromaRow, WinxCoding.TileSize / 2).SequenceEqual(reference.AsSpan(lumaSamples + chromaSamples + chromaRow, WinxCoding.TileSize / 2)))
        return false;
    }

    return true;
  }
}
