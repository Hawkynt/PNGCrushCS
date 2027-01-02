using System;
using System.IO;
using FileFormat.Codecs.TiertexSeq;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the 8x8 block pictures of Tiertex SEQ films, as the CD version of <i>Flashback</i> plays them.</summary>
/// <remarks>See <c>Formats/TiertexSeq/SPEC.md</c>.</remarks>
public sealed class TiertexSeqVideoDecoder : IVideoCodecDecoder<TiertexSeqVideoDecoder> {

  internal const string CodecId = "tiertexseqvideo";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("TSEQ");

  internal const int HasPalette = 1, HasPicture = 2, PaletteSize = 768;

  private byte[] _pixels = new byte[TiertexSeqBlocks.Pixels];
  private byte[] _palette = new byte[PaletteSize];

  private TiertexSeqVideoDecoder(MediaStreamInfo stream) => TiertexSeqBlocks.CheckSize(stream);

  public static string CodecName => "Tiertex SEQ Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static TiertexSeqVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  /// <summary>Checks the flags of a packet and finds its picture data, which is empty where it has none.</summary>
  internal static ReadOnlySpan<byte> PictureOf(ReadOnlySpan<byte> packet) {
    if (packet.IsEmpty || packet[0] is < 1 or > (HasPalette | HasPicture))
      throw new InvalidDataException("A Tiertex SEQ packet has neither palette nor picture, or unknown flags.");

    var start = (packet[0] & HasPalette) == 0 ? 1 : 1 + PaletteSize;
    if (packet.Length < start || (packet[0] & HasPicture) != 0 && packet.Length < start + TiertexSeqBlocks.MethodBytes)
      throw new InvalidDataException($"A Tiertex SEQ packet of {packet.Length} bytes is cut off.");

    return (packet[0] & HasPicture) == 0 ? [] : packet[start..];
  }

  /// <summary>Whether a packet needs none before it.</summary>
  internal static bool StandsAlone(ReadOnlySpan<byte> packet)
    => packet[0] == (HasPalette | HasPicture) && TiertexSeqBlocks.StandsAlone(PictureOf(packet));

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var data = packet.Data.Span;
    var picture = PictureOf(data);
    if (!picture.IsEmpty) {
      var pixels = (byte[])this._pixels.Clone();
      TiertexSeqBlocks.Decode(picture, pixels);
      this._pixels = pixels;
    }

    if ((data[0] & HasPalette) != 0) {
      var palette = new byte[PaletteSize];
      for (var i = 0; i < PaletteSize; ++i)
        palette[i] = ChannelScaling.Expand6(data[1 + i] & 63);
      this._palette = palette;
    }

    frame = new() {
      Width = TiertexSeqBlocks.Width,
      Height = TiertexSeqBlocks.Height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._pixels.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }
}
