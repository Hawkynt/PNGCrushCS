using System;
using FileFormat.Codecs.Rl2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the run-length coded 320x200 pictures of RL2 films, as <i>Voyeur</i> plays them.</summary>
/// <remarks>Every picture stands for itself: it is drawn over the stream's background or, without one, over index 0. See <c>SPEC.md</c>.</remarks>
public sealed class Rl2VideoDecoder : IVideoCodecDecoder<Rl2VideoDecoder> {

  internal const string CodecId = "rl2";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("RL2V");

  private readonly Rl2Canvas _canvas;

  private Rl2VideoDecoder(Rl2Canvas canvas) => this._canvas = canvas;

  public static string CodecName => "RL2 Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static Rl2VideoDecoder Create(MediaStreamInfo stream) {
    Rl2Canvas.Validate(stream);
    return new(Rl2Canvas.Parse(stream.CodecPrivateData.Span));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = packet.Data.IsEmpty ? null! : new() {
      Width = Rl2Canvas.Width,
      Height = Rl2Canvas.Height,
      Format = PixelFormat.Indexed8,
      PixelData = this._canvas.Decode(packet.Data.Span),
      Palette = this._canvas.Palette,
      PaletteCount = 256,
    };
    return frame != null;
  }
}
