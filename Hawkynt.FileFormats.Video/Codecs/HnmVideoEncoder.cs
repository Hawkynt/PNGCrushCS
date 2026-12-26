using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Codecs.Hnm;
using FileFormat.Core;
using FileFormat.Hnm;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes the early Cryo HNM0 and HNM1 indexed raster records that <see cref="HnmVideoDecoder"/>
/// reads, laid out as the original films lay them out.
/// </summary>
/// <remarks>
/// The wire grammar is the one in <c>hnm01-container-spec.md</c>; the layout choices follow the
/// original LOGO.HNM (HNM0) and the documented HNM1 superchunks. Each picture is coded as the
/// rectangle bounding what changed since the picture before, in the cheapest of the record forms the
/// format has:
/// <list type="bullet">
/// <item>HNM0: every picture record carries the HSQ-wrapped LZ form (flag 0200) — NihAV's
/// na_game_tool, like the original films, reads no other — over either raw rows or row runs (flag
/// 8000); an unchanged picture is the six-byte record <c>06 00 00 82 00 FF</c> the original uses.</item>
/// <item>HNM1: raw rows, row runs (8000), HSQ over either (0200), the split raster (checksum 173)
/// and, for a whole-screen picture, the direct linear form without coordinates (0600).</item>
/// </list>
/// Every form is tried both opaque (mode FE) and transparent (mode FF, where index zero leaves the
/// pixel as it was), the latter whenever no changed pixel is index zero; the shortest record wins.
/// The first picture always covers the whole screen, since the engine's screen before the film is
/// not part of the file.
/// <para/>
/// The palette is the VGA DAC state, six bits a component (see <see cref="VgaIndexedPicture"/>):
/// pictures are written exactly or refused. HNM0 has no palette updates, so its palette is the first
/// picture's and every later colour must already be in it; HNM1 states later changes as <c>pl</c>
/// chunks in front of the picture. The stream description carries the first picture's palette, so
/// it is complete once the first picture has been encoded. Neither generation states a frame rate;
/// the description passes the requested clock through for the caller's own use.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class HnmVideoEncoder : IVideoCodecEncoder<HnmVideoEncoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private const ushort _PALETTE_TAG = 0x6C70;
  private const int _LARGEST_RECORD = ushort.MaxValue;

  /// <summary>The HNM1 header size the larger original films use; it holds about 3,900 frame offsets.</summary>
  private const int _USUAL_HEADER = 0x4000;

  private readonly MediaStreamInfo _request;
  private readonly bool _versionOne;
  private readonly string _name;
  private byte[] _palette = new byte[VgaIndexedPicture.PaletteBytes];
  private byte[]? _initialPalette;
  private byte[]? _canvas;
  private bool _describedEarly;
  private int _frames;

  private HnmVideoEncoder(MediaStreamInfo request, bool versionOne) {
    this._request = request;
    this._versionOne = versionOne;
    this._name = versionOne ? "Cryo HNM1" : "Cryo HNM0";
  }

  public static string CodecName => "Cryo HNM0/HNM1";

  /// <summary>The HNM1 tag; HNM0 is written when a stream asks for <c>hnm0</c>.</summary>
  public static CodecTag Codec => HnmContainer.Hnm1;

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm0) || stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm1);

  public static HnmVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || !Accepts(stream))
      throw new NotSupportedException("The Cryo HNM0/HNM1 encoder writes hnm0 or hnm1 video only.");
    if (stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException($"Early Cryo HNM is a 320x200 VGA picture; {stream.Width}x{stream.Height} was requested.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"Early Cryo HNM is eight-bit indexed video, not {stream.BitsPerPixel}-bit.");
    return new(stream, stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm1));
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var fixedPalette = !this._versionOne && (this._initialPalette != null || this._describedEarly);
    var (indices, palette) = VgaIndexedPicture.Index(frame, _WIDTH, _HEIGHT, this._palette, VgaExpansion.Replicate, fixedPalette, this._name);

    byte[] prefix = [];
    if (this._initialPalette == null && !this._describedEarly)
      this._initialPalette = palette;
    else if (this._versionOne)
      prefix = _PaletteChunk(this._palette, palette);

    var record = this._Record(indices, prefix.Length);
    this._palette = palette;
    this._canvas = indices;
    packet = new(this._request.Index, record, presentationTimestamp, presentationTimestamp, 1,
      IsKeyFrame: false, ContainerPrivateData: prefix);
    ++this._frames;
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._initialPalette == null)
      this._describedEarly = true;
    var palette = this._initialPalette ?? new byte[VgaIndexedPicture.PaletteBytes];
    var block = _PaletteBlock(palette);
    byte[] container = [];
    if (this._versionOne) {
      var needed = 2 + block.Length + 4 * (Math.Max(this._frames, 1) + 1);
      var size = needed <= _USUAL_HEADER ? _USUAL_HEADER : Math.Min(needed, ushort.MaxValue);
      container = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(container, (ushort)size);
    }
    return new() {
      Index = this._request.Index,
      Kind = MediaStreamKind.Video,
      Codec = this._versionOne ? HnmContainer.Hnm1 : HnmContainer.Hnm0,
      Handler = this._versionOne ? HnmContainer.Hnm1 : HnmContainer.Hnm0,
      TimeBase = this._request.TimeBase,
      FrameRate = this._request.FrameRate,
      DeclaredFrameCount = this._request.DeclaredFrameCount,
      Width = _WIDTH,
      Height = _HEIGHT,
      BitsPerPixel = 8,
      CodecPrivateData = block,
      ContainerPrivateData = container,
      Language = this._request.Language,
      Name = this._request.Name,
    };
  }

  /// <summary>The initial palette ranges: two halves of 128 (HNM0 reads no 256-entry count), then FF FF.</summary>
  private static byte[] _PaletteBlock(ReadOnlySpan<byte> palette) {
    var result = new byte[2 + 384 + 2 + 384 + 2];
    for (var half = 0; half < 2; ++half) {
      var at = half * 386;
      result[at] = (byte)(half * 128);
      result[at + 1] = 128;
      palette.Slice(half * 384, 384).CopyTo(result.AsSpan(at + 2));
    }
    result[^2] = result[^1] = 0xFF;
    return result;
  }

  /// <summary>An HNM1 <c>pl</c> chunk with the changed ranges, FF FF and FF padding to an even size.</summary>
  private static byte[] _PaletteChunk(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after) {
    var runs = VgaIndexedPicture.ChangedRuns(before, after, 255);
    if (runs.Count == 0)
      return [];
    var payload = new List<byte>();
    foreach (var (start, count) in runs) {
      payload.Add((byte)start);
      payload.Add((byte)count);
      for (var i = start * 3; i < (start + count) * 3; ++i)
        payload.Add(after[i]);
    }
    payload.Add(0xFF);
    payload.Add(0xFF);
    if ((payload.Count & 1) != 0)
      payload.Add(0xFF);
    var result = new byte[4 + payload.Count];
    BinaryPrimitives.WriteUInt16LittleEndian(result, _PALETTE_TAG);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)result.Length);
    payload.CopyTo(result, 4);
    return result;
  }

  private byte[] _Record(byte[] indices, int prefixLength) {
    var (left, top, width, height) = this._ChangedRectangle(indices);
    if (width == 0)
      return this._versionOne ? [0, 0, 0, 0xFE] : [0, 0x82, 0, 0xFF];

    var opaque = _Crop(indices, left, top, width, height);
    var transparent = this._canvas == null ? null : _Transparent(indices, this._canvas, left, top, width, height);

    byte[]? best = null;
    foreach (var (raster, mode) in new[] { (opaque, (byte)0xFE), (transparent, (byte)0xFF) }) {
      if (raster == null)
        continue;
      foreach (var record in this._versionOne
        ? _Hnm1Forms(raster, left, top, width, height, mode)
        : _Hnm0Forms(raster, left, top, width, height, mode))
        if (record != null && (best == null || record.Length < best.Length))
          best = record;
    }

    if (best == null || 2L + prefixLength + best.Length > _LARGEST_RECORD)
      throw new NotSupportedException(
        $"This picture does not fit one {this._name} record of at most 65,535 bytes in any of the format's codings.");
    return best;
  }

  /// <summary>The rectangle with unchanged pixels as index zero, or null when a changed pixel is itself zero.</summary>
  private static byte[]? _Transparent(byte[] indices, byte[] canvas, int left, int top, int width, int height) {
    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (top + y) * _WIDTH + left + x;
      var value = indices[at];
      if (value == canvas[at])
        continue;
      if (value == 0)
        return null;
      result[y * width + x] = value;
    }
    return result;
  }

  private (int Left, int Top, int Width, int Height) _ChangedRectangle(byte[] indices) {
    if (this._canvas == null)
      return (0, 0, _WIDTH, _HEIGHT);
    int left = _WIDTH, right = -1, top = _HEIGHT, bottom = -1;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var at = y * _WIDTH + x;
      if (indices[at] == this._canvas[at])
        continue;
      left = Math.Min(left, x);
      right = Math.Max(right, x);
      top = Math.Min(top, y);
      bottom = Math.Max(bottom, y);
    }
    return right < 0 ? (0, 0, 0, 0) : (left, top, right - left + 1, bottom - top + 1);
  }

  private static byte[] _Crop(byte[] indices, int left, int top, int width, int height) {
    var result = new byte[width * height];
    for (var y = 0; y < height; ++y)
      indices.AsSpan((top + y) * _WIDTH + left, width).CopyTo(result.AsSpan(y * width));
    return result;
  }

  private static byte[] _Coordinates(int left, int top) {
    var result = new byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)left);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)top);
    return result;
  }

  private static byte[] _Header(int width, int height, int flags, byte mode) {
    var result = new byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)(width | flags));
    result[2] = (byte)height;
    result[3] = mode;
    return result;
  }

  private static byte[] _Join(params byte[][] parts) {
    var length = 0;
    foreach (var part in parts)
      length += part.Length;
    var result = new byte[length];
    var at = 0;
    foreach (var part in parts) {
      part.CopyTo(result, at);
      at += part.Length;
    }
    return result;
  }

  /// <summary>HNM0 records: the HSQ header as a six-byte preamble, then LZ over coordinates and raw rows or row runs.</summary>
  private static IEnumerable<byte[]?> _Hnm0Forms(byte[] raster, int left, int top, int width, int height, byte mode) {
    var coordinates = _Coordinates(left, top);
    foreach (var (body, flags) in new[] { (raster, 0x0200), (HnmRasterEncoder.Rows(raster, width, height), 0x8200) }) {
      var hsq = HnmRasterEncoder.HsqBody(_Join(coordinates, body));
      yield return hsq == null ? null : _Join(_Header(width, height, flags, mode), hsq);
    }
  }

  /// <summary>Every HNM1 record form the decoder and na_game_tool agree on.</summary>
  private static IEnumerable<byte[]?> _Hnm1Forms(byte[] raster, int left, int top, int width, int height, byte mode) {
    var coordinates = _Coordinates(left, top);
    var rows = HnmRasterEncoder.Rows(raster, width, height);
    yield return _Join(_Header(width, height, 0, mode), coordinates, raster);
    yield return _Join(_Header(width, height, 0x8000, mode), coordinates, rows);

    var hsq = HnmRasterEncoder.HsqBody(_Join(coordinates, raster));
    yield return hsq == null ? null : _Join(_Header(width, height, 0x0200, mode), hsq);
    var hsqRows = HnmRasterEncoder.HsqBody(_Join(coordinates, rows));
    yield return hsqRows == null ? null : _Join(_Header(width, height, 0x8200, mode), hsqRows);

    var split = HnmRasterEncoder.SplitBody(raster, coordinates);
    yield return split == null ? null : _Join(_Header(width, height, 0x0200, mode), split);

    // The direct form drops the coordinates; NihAV places it as a rectangle at the origin and the
    // decoder as an opaque linear copy, which agree only for an opaque whole-width picture at the origin.
    if (left == 0 && top == 0 && width == _WIDTH && mode == 0xFE) {
      var direct = HnmRasterEncoder.HsqBody(raster);
      yield return direct == null ? null : _Join(_Header(width, height, 0x0600, mode), direct);
      var directSplit = HnmRasterEncoder.SplitBody(raster, []);
      yield return directSplit == null ? null : _Join(_Header(width, height, 0x0600, mode), directSplit);
    }
  }
}
