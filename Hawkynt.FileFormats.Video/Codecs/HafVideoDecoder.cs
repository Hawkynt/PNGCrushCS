using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Gif;
using FileFormat.Haf;

namespace FileFormat.Codecs;

/// <summary>Death Rally's independent 320x120 VGA pictures with GIF LZW-compressed indices.</summary>
public sealed class HafVideoDecoder : IVideoCodecDecoder<HafVideoDecoder> {

  private readonly int _streamIndex;

  private HafVideoDecoder(int streamIndex) => this._streamIndex = streamIndex;

  public static string CodecName => "Death Rally HAF";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(HafContainer.Codec);

  public static HafVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != HafContainer.Width || stream.Height != HafContainer.Height
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Death Rally HAF requires 320x120 indexed 8-bit video.");

    return new(stream.Index);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.StreamIndex != this._streamIndex || !HafContainer.IsFrameBody(packet.Data.Span))
      throw new InvalidDataException("Invalid Death Rally HAF picture packet.");

    var body = packet.Data.Span;
    var palette = body[..HafContainer.PaletteSize].ToArray();
    for (var i = 0; i < palette.Length; ++i) {
      var component = palette[i];
      if (component > 63)
        throw new InvalidDataException("Death Rally HAF palette components must be six-bit VGA values.");
      palette[i] = (byte)((component << 2) | (component >> 4));
    }

    var indices = GifReader.DecodeLzwIndices(body[HafContainer.PaletteSize..^1],
      HafContainer.Width * HafContainer.Height);
    frame = new() {
      Width = HafContainer.Width,
      Height = HafContainer.Height,
      Format = PixelFormat.Indexed8,
      PixelData = indices,
      Palette = palette,
      PaletteCount = 256,
    };
    return true;
  }
}
