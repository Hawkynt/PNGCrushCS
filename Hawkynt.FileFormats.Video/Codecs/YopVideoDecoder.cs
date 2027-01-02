using System;
using System.IO;
using FileFormat.Codecs.Yop;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the 2x2 block pictures of Psygnosis YOP films, as <i>The City of Lost Children</i> plays them.</summary>
/// <remarks>Every picture stands for itself, apart from palette entries an earlier one has set. See <c>SPEC.md</c>.</remarks>
public sealed class YopVideoDecoder : IVideoCodecDecoder<YopVideoDecoder> {

  internal const string CodecId = "yop";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("YOPV");

  private readonly YopPalette _palette;
  private readonly int _width;
  private readonly int _height;

  private YopVideoDecoder(MediaStreamInfo stream) {
    (this._width, this._height) = YopBlocks.SizeOf(stream);
    this._palette = new(stream.CodecPrivateData.Span);
  }

  public static string CodecName => "Psygnosis YOP Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static YopVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var data = packet.Data.Span;
    if (data.Length < this._palette.PictureOffset)
      throw new InvalidDataException($"A YOP packet of {data.Length} bytes ends within its palette.");
    if (data[0] > 1)
      throw new InvalidDataException($"A YOP packet is marked {data[0]}, neither even nor odd.");

    var pixels = YopBlocks.Decode(data[this._palette.PictureOffset..], this._width, this._height);
    this._palette.Load(data[YopPalette.PacketHeaderSize..], data[0] == 1);
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = this._palette.Colors,
      PaletteCount = 256,
    };
    return true;
  }
}
