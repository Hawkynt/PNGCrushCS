using System;
using System.IO;
using FileFormat.Codecs.Mdec;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes the pictures made for the PlayStation's motion decoder (MDEC), as <c>.STR</c> films and
/// Electronic Arts' <c>mTCD</c> chunks carry them: bitstream versions 1, 2 and 3, the one of
/// <i>Serial Experiments Lain</i>, and IKI.
/// </summary>
/// <remarks>
/// Every picture stands on its own. Versions 1 to 3 are converted from FFmpeg's <c>libavcodec/mdec.c</c>
/// (LGPL-2.1-or-later) and give FFmpeg's samples; the other two, which FFmpeg does not read, follow the
/// published description of the format. See <c>Mdec/SPEC.md</c>. Pictures come out as
/// <see cref="PixelFormat.Yuv420P8"/>, full range.
/// </remarks>
public sealed class MdecVideoDecoder : IVideoCodecDecoder<MdecVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("MDEC");
  private static readonly CodecTag _EaTag = CodecTag.FromCharacters("mTCD");

  private readonly int _width, _height;

  private MdecVideoDecoder(int width, int height) => (this._width, this._height) = (width, height);

  public static string CodecName => "Sony PlayStation MDEC";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag) || stream.Codec.EqualsIgnoringCase(_EaTag));
  }

  public static MdecVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not PlayStation MDEC.");
    if (stream.Width is < 1 or > ushort.MaxValue || stream.Height is < 1 or > ushort.MaxValue)
      throw new InvalidDataException($"MDEC stream {stream.Index} states a picture of {stream.Width}x{stream.Height}.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    frame = MdecPicture.Decode(packet.Data.Span, this._width, this._height);
    return true;
  }
}
