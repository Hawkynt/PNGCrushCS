using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes exact indexed Discworld II BMV pictures as independent literal frames.</summary>
/// <remarks>No external encoder is available. The external decoder test is provided but has not yet been measured.</remarks>
public sealed class BmvVideoEncoder : IVideoCodecEncoder<BmvVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private BmvVideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "bmv_video",
    Width = BmvVideoDecoder.Width, Height = BmvVideoDecoder.Height, BitsPerPixel = 8,
    FrameRate = stream.FrameRate, TimeBase = stream.TimeBase, DeclaredFrameCount = stream.DeclaredFrameCount,
    Name = stream.Name, Language = stream.Language,
  };

  /// <inheritdoc />
  public static string CodecName => BmvVideoDecoder.CodecName;

  /// <inheritdoc />
  public static CodecTag Codec => BmvVideoDecoder.Tag;

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) => BmvVideoDecoder.Accepts(stream);

  /// <inheritdoc />
  public static BmvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    BmvVideoDecoder.ValidateStream(stream);
    return new(stream);
  }

  /// <inheritdoc />
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <inheritdoc />
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != BmvVideoDecoder.Width || frame.Height != BmvVideoDecoder.Height
        || frame.Format != PixelFormat.Indexed8 || frame.HasAlpha
        || frame.PaletteCount is < 1 or > 256 || frame.Palette is not { } palette
        || palette.Length < frame.PaletteCount * 3 || frame.PixelData.Length != BmvVideoDecoder.PixelCount)
      throw new NotSupportedException("BMV encoding requires an opaque 640x429 Indexed8 picture with a valid RGB palette.");

    foreach (var index in frame.PixelData)
      if (index >= frame.PaletteCount)
        throw new ArgumentException("BMV picture contains an index outside its palette.", nameof(frame));

    // Advance directly to literal mode. The code represents (length + 1) * 2 + 1.
    Span<byte> codeBytes = stackalloc byte[8];
    codeBytes.Clear();
    var code = (BmvVideoDecoder.PixelCount + 1) * 2 + 1;
    var nibble = 0;
    while (code >= 16) {
      codeBytes[nibble / 2] |= (byte)((code & 3) << (4 * (nibble & 1)));
      ++nibble;
      code >>= 2;
    }

    codeBytes[nibble / 2] |= (byte)(code << (4 * (nibble & 1)));
    var codeLength = nibble / 2 + 1;
    var bytes = new byte[1 + 768 + codeLength + BmvVideoDecoder.PixelCount];
    bytes[0] = 0x0B; // intra with complete palette
    palette.AsSpan(0, frame.PaletteCount * 3).CopyTo(bytes.AsSpan(1));
    codeBytes[..codeLength].CopyTo(bytes.AsSpan(769));
    frame.PixelData.AsSpan().CopyTo(bytes.AsSpan(769 + codeLength));
    packet = new(this._stream.Index, bytes, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
