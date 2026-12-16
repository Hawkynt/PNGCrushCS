using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Interspective;

namespace FileFormat.Codecs;

/// <summary>Renders the documented Interspective intra and skip-coded predicted pictures.</summary>
public sealed class InterspectiveVideoDecoder : IVideoCodecDecoder<InterspectiveVideoDecoder> {

  private byte[]? _canvas;
  private byte[]? _palette;

  private InterspectiveVideoDecoder() { }

  public static string CodecName => "Interspective animation";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.CodecId == InterspectiveContainer.CodecId;

  public static InterspectiveVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != InterspectivePicture.Width
        || stream.Height != InterspectivePicture.Height || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Interspective decoder requires 320x200 indexed video.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    byte[] pixels;
    byte[] palette;
    if (packet.IsKeyFrame) {
      pixels = new byte[InterspectivePicture.PixelCount];
      palette = InterspectivePicture.ReadIntra(packet.Data.Span, pixels).ToArray();
    } else {
      if (this._canvas == null || this._palette == null)
        throw new InvalidDataException("Interspective predicted picture has no preceding intra picture.");
      pixels = (byte[])this._canvas.Clone();
      InterspectivePicture.ReadDelta(packet.Data.Span, pixels);
      palette = this._palette;
    }

    this._canvas = pixels;
    this._palette = palette;
    frame = new() {
      Width = InterspectivePicture.Width, Height = InterspectivePicture.Height,
      Format = PixelFormat.Indexed8, PixelData = (byte[])pixels.Clone(),
      Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }
}
