using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Xan;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the Xan pictures of Origin's <i>Wing Commander III</i>.</summary>
/// <remarks>
/// Packets are chunks: a <c>SHOT</c> that names a palette, where one changes, and the picture, <c>VGA </c>. Palettes
/// come with the stream's configuration or, as from FFmpeg, as <c>PALT</c> chunks in a packet. See <c>SPEC.md</c>.
/// </remarks>
public sealed class XanWc3VideoDecoder : IVideoCodecDecoder<XanWc3VideoDecoder> {

  internal const string CodecId = "xan_wc3";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("XAN3");

  private readonly int _width;
  private readonly int _height;
  private readonly List<byte[]> _palettes = [];
  private int _palette;
  private byte[]? _pixels;

  private XanWc3VideoDecoder(MediaStreamInfo stream) {
    (this._width, this._height) = XanWc3Picture.SizeOf(stream);
    foreach (var palette in XanWc3Packet.PalettesOf(stream))
      this._palettes.Add(XanPalette.Show(palette.Span));
  }

  public static string CodecName => "Wing Commander III Xan Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static XanWc3VideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var content = XanWc3Packet.Parse(packet.Data);
    if (this._palettes.Count + content.Palettes.Count > XanPalette.Most)
      throw new InvalidDataException($"A film of Wing Commander III has at most {XanPalette.Most} palettes.");
    foreach (var palette in content.Palettes)
      this._palettes.Add(XanPalette.Show(palette.Span));

    var chosen = content.Shot ?? (uint)this._palette;
    if (chosen >= (uint)this._palettes.Count)
      throw new InvalidDataException($"A Xan picture asks for palette {chosen}; there are {this._palettes.Count}.");

    this._palette = (int)chosen;
    var pixels = this._pixels = XanWc3Picture.Decode(content.Picture.Span, this._pixels, this._width, this._height);
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = [.. pixels],
      Palette = [.. this._palettes[this._palette]],
      PaletteCount = 256,
    };
    return true;
  }
}
