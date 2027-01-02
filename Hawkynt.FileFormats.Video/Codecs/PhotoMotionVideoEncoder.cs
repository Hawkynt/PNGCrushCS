using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.PhotoMotion;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes IBM PhotoMotion pictures.</summary>
/// <remarks>
/// The indices are lossless, the colours are what the format holds: six bits for each of red, green and blue, 256 of them at a
/// time. A palette goes out when it changes, and only the part that did; each picture takes the shortest of the codings.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class PhotoMotionVideoEncoder : IVideoCodecEncoder<PhotoMotionVideoEncoder> {

  private readonly MediaStreamInfo _requested;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: false);
  private readonly int _width;
  private readonly int _height;
  private byte[] _pixels = [];
  private byte[] _palette = new byte[768];

  private PhotoMotionVideoEncoder(MediaStreamInfo stream) {
    (this._width, this._height) = PhotoMotionPicture.SizeOf(stream);
    if (this._width > PhotoMotionPicture.MaximumWidth || this._height > PhotoMotionPicture.MaximumHeight)
      throw new NotSupportedException($"PhotoMotion pictures are shown on a VGA screen of {PhotoMotionPicture.MaximumWidth}x{PhotoMotionPicture.MaximumHeight}; {this._width}x{this._height} do not fit.");
    this._requested = stream;
  }

  public static string CodecName => PhotoMotionVideoDecoder.CodecName;
  public static CodecTag Codec => PhotoMotionVideoDecoder.Tag;

  public static PhotoMotionVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"PhotoMotion needs complete pictures of {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");

    var (pixels, palette) = this._mapper.Map(frame, this._width, this._height);
    if (frame.Format != PixelFormat.Indexed8)
      (pixels, palette) = _StartAt128(pixels, palette);
    var isFirst = this._pixels.Length == 0;
    var (type, picture) = PhotoMotionPicture.Encode(pixels, this._pixels, this._width);
    var colors = this._ChangedColors(palette, isFirst);
    var data = new byte[colors.Length + PhotoMotionChunk.PreambleSize + picture.Length];
    colors.CopyTo(data, 0);
    _WriteChunk(data.AsSpan(colors.Length), type, picture);

    (this._pixels, this._palette) = (pixels, palette);
    packet = new(this._requested.Index, data,
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: isFirst);
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = PhotoMotionVideoDecoder.CodecId,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 8,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Swaps the halves of the palette, because runs of one cell exist for the upper half only and index 0 cannot be drawn by any run.</summary>
  private static (byte[] Pixels, byte[] Palette) _StartAt128(byte[] pixels, byte[] palette) {
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] ^= 0x80;
    return (pixels, [.. palette.AsSpan(384), .. palette.AsSpan(0, 384)]);
  }

  /// <summary>The chunk with the colours from the first changed one to the last, or nothing. The first picture always has one.</summary>
  private byte[] _ChangedColors(ReadOnlySpan<byte> palette, bool isFirst) {
    var first = palette.CommonPrefixLength(this._palette) / 3;
    if (first == 256) {
      if (!isFirst)
        return [];
      first = 0;
    }

    var end = 256;
    while (end > first + 1 && palette.Slice(3 * end - 3, 3).SequenceEqual(this._palette.AsSpan(3 * end - 3, 3)))
      --end;

    var data = new byte[4 + 3 * (end - first)];
    BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)first);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)(end - first));
    palette[(3 * first)..(3 * end)].CopyTo(data.AsSpan(4));
    var chunk = new byte[PhotoMotionChunk.PreambleSize + data.Length];
    _WriteChunk(chunk, PhotoMotionChunk.Palette, data);
    return chunk;
  }

  private static void _WriteChunk(Span<byte> target, ushort type, ReadOnlySpan<byte> data) {
    BinaryPrimitives.WriteUInt16LittleEndian(target, type);
    BinaryPrimitives.WriteUInt32LittleEndian(target[2..], (uint)data.Length);
    data.CopyTo(target[PhotoMotionChunk.PreambleSize..]);
  }
}
