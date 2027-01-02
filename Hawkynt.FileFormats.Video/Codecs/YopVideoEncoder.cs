using System;
using System.IO;
using FileFormat.Codecs.Yop;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Psygnosis YOP pictures.</summary>
/// <remarks>
/// The blocks are lossless, the colours are what the format holds: six bits for each of red, green and blue, and 255 of them
/// for each picture, chosen anew when a picture needs others. A stream that brings its own configuration keeps
/// its colour count and index ranges, and its own pictures come back index for index.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class YopVideoEncoder : IVideoCodecEncoder<YopVideoEncoder> {

  /// <summary>255 colours from index 1 on for every picture, which leaves index 0 black as in the films of the game, and sound blocks of 1024 bytes.</summary>
  private static readonly byte[] _USUAL_CONFIGURATION = [255, 1, 1, 0, 0, 0, 0, 4];

  private readonly MediaStreamInfo _requested;
  private readonly byte[] _configuration;
  private readonly YopPalette _palette;
  private readonly VgaPaletteMapper _mapper;
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _buffer;
  private bool _isOdd;

  private YopVideoEncoder(MediaStreamInfo stream) {
    (this._width, this._height) = YopBlocks.SizeOf(stream);
    this._requested = stream;
    this._configuration = stream.CodecPrivateData.IsEmpty || !YopVideoDecoder.Accepts(stream)
      ? _USUAL_CONFIGURATION
      : stream.CodecPrivateData.ToArray();
    this._palette = new(this._configuration);
    if (this._palette.Count == 0)
      throw new NotSupportedException("A YOP stream whose pictures bring no colours cannot be encoded.");

    this._mapper = new(this._palette.Count, replicate: true);
    this._buffer = new byte[YopBlocks.LongestPicture(this._width, this._height)];
  }

  public static string CodecName => YopVideoDecoder.CodecName;
  public static CodecTag Codec => YopVideoDecoder.Tag;

  public static YopVideoEncoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"YOP needs complete pictures of {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");

    var (indices, colors) = this._TryKeepIndices(frame, out var kept) ? (frame.PixelData, kept) : this._Map(frame);
    Array.Clear(this._buffer);
    var length = YopBlocks.Encode(indices, this._width, this._height, this._buffer);
    var data = new byte[this._palette.PictureOffset + length];
    data[0] = this._isOdd ? (byte)1 : (byte)0;
    colors.CopyTo(data, YopPalette.PacketHeaderSize);
    this._buffer.AsSpan(0, length).CopyTo(data.AsSpan(this._palette.PictureOffset));
    this._palette.Load(colors, this._isOdd);
    this._isOdd = !this._isOdd;

    packet = new(this._requested.Index, data,
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = YopVideoDecoder.CodecId,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 8,
    CodecPrivateData = this._configuration,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Whether the picture already says everything by this stream's own indices: its range in six-bit colours, and elsewhere only what the decoder still holds.</summary>
  private bool _TryKeepIndices(RawImage frame, out byte[] sixBits) {
    sixBits = [];
    if (frame.Format != PixelFormat.Indexed8 || frame.Palette is not { Length: >= 768 } palette || frame.PaletteCount != 256)
      return false;

    var first = this._palette.First(this._isOdd);
    var end = first + this._palette.Count;
    foreach (var index in frame.PixelData.AsSpan(0, this._width * this._height))
      if ((index < first || index >= end)
          && !palette.AsSpan(3 * index, 3).SequenceEqual(this._palette.Colors.AsSpan(3 * index, 3)))
        return false;

    var result = new byte[3 * this._palette.Count];
    for (var i = 0; i < result.Length; ++i) {
      var value = palette[3 * first + i];
      result[i] = (byte)(value >> 2);
      if (ChannelScaling.Expand6(result[i]) != value)
        return false;
    }

    sixBits = result;
    return true;
  }

  private (byte[] Indices, byte[] Colors) _Map(RawImage frame) {
    var (indices, palette) = this._mapper.Map(frame, this._width, this._height);
    var first = this._palette.First(this._isOdd);
    for (var i = 0; i < indices.Length; ++i)
      indices[i] += (byte)first;

    return (indices, palette[..(3 * this._palette.Count)]);
  }
}
