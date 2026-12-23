using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Bink;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Bink Video 1 (<c>BIKb</c>, <c>BIKf</c>, <c>BIKg</c>, <c>BIKh</c>, <c>BIKi</c>, <c>BIKk</c>) — RAD
/// Game Tools' FMV codec of 1999 onwards: 8x8 blocks of ten types (skip, 16x16 scaled, motion copy, run,
/// motion plus residue, intra DCT, fill, motion plus inter DCT, two-colour pattern, raw) per plane, the
/// values each type needs coming from per-row bundles of Huffman-coded data.
/// </summary>
/// <remarks>
/// <b>Source.</b> Converted from FFmpeg's <c>libavcodec/bink.c</c> and <c>binkdsp.c</c> (Konstantin
/// Shishkov, Peter Ross; LGPL-2.1-or-later), tables copied exactly from <c>binkdata.h</c> — see
/// <c>Bink/THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>. <see cref="BinkPictureDecoder"/> holds the bitstream.
/// <para/>
/// <b>Output.</b> <see cref="PixelFormat.Yuv420P8"/>, the picture's own size (chroma rounded up), studio
/// range except for revision <c>k</c>, which RAD codes full range. A stream whose video flags set the
/// alpha-plane bit (0x00100000) carries a fourth plane decoded before the others; no planar format here
/// holds alpha, so such a stream comes out as <see cref="PixelFormat.Rgba32"/> through BT.601. The
/// grayscale flag and the display-scaling nibble are, as in FFmpeg, not acted on: the planes are decoded
/// as coded.
/// <para/>
/// <b>Inter-frame state.</b> Every revision but <c>b</c> decodes each picture into a fresh buffer and
/// copies or predicts from the previous one; revision <c>b</c> decodes in place over the previous picture
/// and treats only the first picture after creation as a key frame for its vertical motion bias.
/// <para/>
/// <b>Measured.</b> Every Bink 1 sample on samples.ffmpeg.org and in FFmpeg's FATE suite that FFmpeg 9.0
/// decodes — revisions <c>f</c> and <c>i</c>, eleven films, 2,936 pictures — decodes here to the same planes,
/// frame for frame. The two revision-<c>b</c> films match on every picture FFmpeg itself decodes the same way
/// twice; past that FFmpeg's output depends on what its recycled frame buffers held (see
/// <see cref="BinkPictureDecoder"/>). No public file of revision <c>g</c>, <c>h</c> or <c>k</c>, and none with
/// an alpha plane, is known; those paths follow FFmpeg's code and are exercised by synthetic packets.
/// </remarks>
public sealed class BinkVideoDecoder : IVideoCodecDecoder<BinkVideoDecoder> {

  private const uint _FLAG_ALPHA = 0x00100000;
  private const int _MAXIMUM_WIDTH = 7680;
  private const int _MAXIMUM_HEIGHT = 4800;

  private readonly BinkPictureDecoder _picture;
  private readonly int _width;
  private readonly int _height;
  private readonly bool _hasAlpha;
  private readonly bool _isFullRange;

  private BinkVideoDecoder(char version, int width, int height, bool hasAlpha) {
    this._width = width;
    this._height = height;
    this._hasAlpha = hasAlpha;
    this._isFullRange = version == 'k';
    this._picture = new(version, width, height, hasAlpha);
  }

  public static string CodecName => "Bink Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video && RevisionOf(stream.Codec) != null;
  }

  /// <summary>The revision letter of a Bink 1 codec tag, or null for any other tag.</summary>
  internal static char? RevisionOf(CodecTag codec) {
    var value = codec.Value;
    if ((value & 0xFFFFFF) != ('B' | 'I' << 8 | 'K' << 16))
      return null;

    var letter = (char)(value >> 24);
    return letter is 'b' or 'f' or 'g' or 'h' or 'i' or 'k' ? letter : null;
  }

  public static BinkVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    var version = RevisionOf(stream.Codec)
      ?? throw new NotSupportedException($"Codec {stream.Codec} is not a Bink Video 1 revision this decoder knows.");
    if (stream.Width is <= 0 or > _MAXIMUM_WIDTH || stream.Height is <= 0 or > _MAXIMUM_HEIGHT)
      throw new InvalidDataException(
        $"A Bink video stream states a picture of {stream.Width}x{stream.Height}, outside 1..7680 by 1..4800.");

    var flags = stream.CodecPrivateData.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(stream.CodecPrivateData.Span) : 0u;
    return new(version, stream.Width, stream.Height, (flags & _FLAG_ALPHA) != 0);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.ToArray();
    this._picture.Decode(data, data.Length);
    frame = this._Output();
    return true;
  }

  /// <summary>Forgets the previous picture, as a seek does.</summary>
  public void Reset() => this._picture.Reset();

  private RawImage _Output() {
    var planes = this._picture.Current;
    var chromaWidth = (this._width + 1) >> 1;
    var chromaHeight = (this._height + 1) >> 1;
    var lumaSize = this._width * this._height;
    var chromaSize = chromaWidth * chromaHeight;
    var pixels = new byte[lumaSize + 2 * chromaSize];
    _CopyPlane(planes[0], pixels, 0, this._width, this._height);
    _CopyPlane(planes[1], pixels, lumaSize, chromaWidth, chromaHeight);
    _CopyPlane(planes[2], pixels, lumaSize + chromaSize, chromaWidth, chromaHeight);

    var colorInfo = this._isFullRange
      ? RawImageColorInfo.FromCodePoints(6, 6, 6, fullRange: true, RawChromaLocation.Left)
      : RawImageColorInfo.Bt601Limited;
    var yuv = new RawImage {
      Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels, ColorInfo = colorInfo,
    };
    if (!this._hasAlpha)
      return yuv;

    var rgb = FastRawImageConverter.Convert(yuv, PixelFormat.Rgb24, colorInfo).PixelData;
    var rgba = new byte[lumaSize * 4];
    var alpha = planes[3];
    for (var y = 0; y < this._height; ++y)
      for (var x = 0; x < this._width; ++x) {
        var p = y * this._width + x;
        rgba[p * 4] = rgb[p * 3];
        rgba[p * 4 + 1] = rgb[p * 3 + 1];
        rgba[p * 4 + 2] = rgb[p * 3 + 2];
        rgba[p * 4 + 3] = alpha.Pixels[y * alpha.Stride + x];
      }

    return new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  private static void _CopyPlane(BinkPictureDecoder.Plane plane, byte[] destination, int at, int width, int height) {
    for (var row = 0; row < height; ++row)
      Buffer.BlockCopy(plane.Pixels, row * plane.Stride, destination, at + row * width, width);
  }
}
