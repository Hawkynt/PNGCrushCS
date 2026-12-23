using System;
using FileFormat.Codecs.Lcw2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes LEAD MCMW 2.0 (LCW2): headerless JPEG 2000 tile-parts, one intra picture per packet.</summary>
/// <remarks>See Codecs/Lcw2/LCW2.md for the main header the stream's parameter block stands for.</remarks>
public sealed class Lcw2VideoDecoder : IVideoCodecDecoder<Lcw2VideoDecoder> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("LCW2");

  // The codec's colour-difference reconstruction weights.
  private const float _CR_TO_FIRST = 1.402f;
  private const float _CB_TO_MIDDLE = 0.3441362679f;
  private const float _CR_TO_MIDDLE = 0.7141362429f;
  private const float _CB_TO_LAST = 1.772f;

  private readonly Lcw2Parameters _parameters;

  private Lcw2VideoDecoder(Lcw2Parameters parameters) => this._parameters = parameters;

  public static string CodecName => "LEAD MCMW 2.0 (LCW2)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_codec);
  }

  public static Lcw2VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected an LCW2 video stream.");
    return new(Lcw2Parameters.FromStream(stream));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var parameters = this._parameters;
    var image = Lcw2Codestream.Decode(parameters, packet.Data.Span);
    var width = parameters.Width;
    var height = parameters.Height;
    var luma = image.Planes[0];

    if (parameters.Components == 1) {
      var grey = new byte[width * height];
      for (var y = 0; y < height; ++y) {
        var source = (height - 1 - y) * width;
        for (var x = 0; x < width; ++x)
          grey[y * width + x] = _Level(luma[source + x]);
      }

      frame = new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = grey };
      return true;
    }

    // The coded triple is the codec's luma and two colour differences of the DIB's byte order,
    // blue first; the chroma planes are replicated over each factor-by-factor block.
    var factor = parameters.ChromaFactor;
    var chromaWidth = image.PlaneWidths[1];
    var cb = image.Planes[1];
    var cr = image.Planes[2];
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y) {
      var codedRow = height - 1 - y;
      var chromaRow = codedRow / factor * chromaWidth;
      for (var x = 0; x < width; ++x) {
        float l = luma[codedRow * width + x];
        float u = cb[chromaRow + x / factor];
        float v = cr[chromaRow + x / factor];
        var target = 3 * (y * width + x);
        pixels[target] = _Level(u * _CB_TO_LAST + l);
        pixels[target + 1] = _Level(l - u * _CB_TO_MIDDLE - v * _CR_TO_MIDDLE);
        pixels[target + 2] = _Level(v * _CR_TO_FIRST + l);
      }
    }

    frame = new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    return true;
  }

  private static byte _Level(float value) => (byte)Math.Clamp((int)MathF.Floor(value + 0.5f) + 128, 0, 255);
}
