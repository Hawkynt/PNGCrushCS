using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes WINX, Winnov Video 2: YUV 4:2:2 in 8x8 tiles, each skipped or coded as deltas against
/// three running predictors, with the picture's skipped tiles carried over from the one before.
/// </summary>
/// <remarks>
/// <b>The layout</b> is written up in <c>Codecs/Winx/SPEC.md</c>, recovered from the vendor's own
/// <c>wnvwinx.dll</c>. A packet is a bitstream read least-significant-first with no header. Every
/// tile in raster order starts with one bit: nought skips it; a one is the low bit of a four-bit
/// mode, where one and three code the tile and fifteen ends the picture. A coded tile is its
/// thirty-two macropixels, eight rows of four, each as Y0, U, Y1, V; three predictors start at
/// nought with every tile and run on through it. Each sample is either a code of the fixed book —
/// a delta of minus seven to seven, shifted onto the tile's grid and added with eight-bit
/// wrap-around — or the eight one-bits of the escape and a raw value of five or six bits that
/// replaces the prediction outright.
/// <para/>
/// <b>What comes out</b> is the samples themselves, as <see cref="PixelFormat.Yuv422P8"/>: the
/// vendor decoder writes these very samples when asked for YUY2 and converts them for every other
/// output it offers.
/// <para/>
/// <b>Verified against the vendor's decoder</b>: all 202 pictures of the public
/// <c>winx-codec.avi</c>, and pictures the vendor encoder coded in mode one, decoded byte for byte
/// as the vendor DLL decodes them to YUY2 under Wine.
/// <para/>
/// <b>What refuses</b>: sides that are not multiples of eight, a tile mode other than one, three
/// and fifteen (where the vendor decoder silently abandons the rest of the picture), and a packet
/// that ends before its picture does. An empty packet repeats the picture before it.
/// </remarks>
public sealed class WinxVideoDecoder : IVideoCodecDecoder<WinxVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;

  /// <summary>The picture the next packet's skipped tiles keep: luma, then U, then V. All zero before the first packet, as the vendor's is.</summary>
  private byte[]? _planes;

  private WinxVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._chromaWidth = width / 2;
  }

  public static string CodecName => WinxCoding.CodecName;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(WinxCoding.Tag);
  }

  public static WinxVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    WinxCoding.ValidateGeometry(stream, "decode");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var lumaSamples = this._width * this._height;
    var planes = this._planes ??= new byte[lumaSamples * 2];
    var data = packet.Data.Span;

    if (!data.IsEmpty)
      this._DecodePicture(data, planes, lumaSamples);

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Yuv422P8,
      PixelData = (byte[])planes.Clone(),
    };
    return true;
  }

  private void _DecodePicture(ReadOnlySpan<byte> data, byte[] planes, int lumaSamples) {
    var reader = new WinxCoding.BitReader(data);
    var tilesAcross = this._width / WinxCoding.TileSize;
    var tiles = tilesAcross * (this._height / WinxCoding.TileSize);
    var chromaSamples = this._chromaWidth * this._height;

    // Decoding into a copy keeps the previous picture intact when the packet is refused part way.
    var work = (byte[])planes.Clone();
    var luma = work.AsSpan(0, lumaSamples);
    var u = work.AsSpan(lumaSamples, chromaSamples);
    var v = work.AsSpan(lumaSamples + chromaSamples, chromaSamples);

    for (var tile = 0; tile < tiles; ++tile) {
      if (reader.Remaining <= 0)
        throw new InvalidDataException(
          $"A WINX packet ends at tile {tile} of {tiles} without the end-of-picture mode.");

      if (reader.Peek(1) == 0) {
        reader.Read(1, "a skipped tile");
        continue;
      }

      var mode = (int)reader.Read(4, "a tile mode");
      if (mode == WinxCoding.EndMode)
        break;

      if (mode is not (WinxCoding.CoarseMode or WinxCoding.FineMode))
        throw new InvalidDataException(
          $"A WINX packet codes tile {tile} in mode {mode}; only modes 1 and 3 code a tile and 15 ends the picture.");

      var x = tile % tilesAcross * WinxCoding.TileSize;
      var y = tile / tilesAcross * WinxCoding.TileSize;
      this._DecodeTile(ref reader, mode, x, y, luma, u, v);
    }

    work.CopyTo(planes, 0);
  }

  private void _DecodeTile(ref WinxCoding.BitReader reader, int mode, int x, int y, Span<byte> luma, Span<byte> u, Span<byte> v) {
    var rawBits = WinxCoding.RawBits(mode);
    var shift = WinxCoding.Shift(mode);
    var predictedY = 0;
    var predictedU = 0;
    var predictedV = 0;

    for (var row = 0; row < WinxCoding.TileSize; ++row) {
      var lumaRow = (y + row) * this._width + x;
      var chromaRow = (y + row) * this._chromaWidth + x / 2;
      for (var pair = 0; pair < WinxCoding.TileSize / 2; ++pair) {
        luma[lumaRow + pair * 2] = (byte)(predictedY = _Sample(ref reader, predictedY, rawBits, shift));
        u[chromaRow + pair] = (byte)(predictedU = _Sample(ref reader, predictedU, rawBits, shift));
        luma[lumaRow + pair * 2 + 1] = (byte)(predictedY = _Sample(ref reader, predictedY, rawBits, shift));
        v[chromaRow + pair] = (byte)(predictedV = _Sample(ref reader, predictedV, rawBits, shift));
      }
    }
  }

  /// <summary>One sample: the escape's raw value outright, or a delta added to the prediction with eight-bit wrap.</summary>
  private static int _Sample(ref WinxCoding.BitReader reader, int prediction, int rawBits, int shift) {
    var window = reader.Peek(9);
    if ((window & 0xFF) == WinxCoding.EscapeCode) {
      reader.Read(WinxCoding.EscapeLength, "an escape code");
      return (int)(reader.Read(rawBits, "the raw value behind an escape") << shift) & 0xFF;
    }

    // A magnitude is that many one-bits, a nought and a sign bit; nought alone is a delta of nought.
    var magnitude = 0;
    while (((window >> magnitude) & 1) != 0)
      ++magnitude;

    if (magnitude == 0) {
      reader.Read(1, "a delta code");
      return prediction;
    }

    var code = reader.Read(magnitude + 2, "a delta code");
    var delta = ((code >> (magnitude + 1)) & 1) != 0 ? -magnitude : magnitude;
    return (prediction + (delta << shift)) & 0xFF;
  }
}
