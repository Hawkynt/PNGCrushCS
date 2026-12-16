using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Lfd;

/// <summary>Plays the visual subset of a Landru FILM stream, one indexed picture per tick packet.</summary>
/// <remarks>
/// The stream's codec-private data is the whole LFD archive, which is where the script finds its
/// sprites and palettes. A key packet carries the script and starts the film from its first tick;
/// every later packet advances it by one tick. Rendering is <see cref="LfdFilmRenderer.RenderPreview(LfdContainer, int)"/>:
/// a 320×200 canvas from a black palette, sound commands skipped, anything else outside the
/// supported subset refused with <see cref="NotSupportedException"/> when it is reached.
/// </remarks>
public sealed class LfdFilmDecoder : IVideoCodecDecoder<LfdFilmDecoder> {

  private static readonly CodecTag _Film = CodecTag.FromCharacters("FILM");

  private readonly LfdContainer _resources;
  private IEnumerator<RawImage>? _frames;

  private LfdFilmDecoder(LfdContainer resources) => this._resources = resources;

  public static string CodecName => "Landru FILM (visual preview)";

  /// <summary>A FILM stream that carries the LFD archive it draws its resources from.</summary>
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == _Film && stream.CodecPrivateData.Span.StartsWith("RMAP"u8);

  public static LfdFilmDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("A Landru FILM stream needs its LFD archive as codec-private data.");

    return new(LfdContainer.FromResources(stream.CodecPrivateData));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.IsKeyFrame || this._frames == null) {
      this._frames?.Dispose();
      this._frames = LfdFilmRenderer.RenderPreview(this._resources, packet.Data).GetEnumerator();
    }

    if (this._frames.MoveNext()) {
      frame = this._frames.Current;
      return true;
    }

    frame = null!;
    return false;
  }
}
