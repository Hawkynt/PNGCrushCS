using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Gav;

namespace FileFormat.Codecs;

/// <summary>Decodes GAV literal and repeat runs into an independent indexed picture.</summary>
/// <remarks>The palette belongs to this picture, not to decoder history. See Formats/Gav/SPEC.md.</remarks>
public sealed class GavVideoDecoder : IVideoCodecDecoder<GavVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _pixels;
  private readonly bool _local;
  private readonly byte[] _globalPalette;

  private GavVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._pixels = checked(stream.Width * stream.Height);
    this._local = stream.CodecPrivateData.Span[0] != 0;
    this._globalPalette = stream.CodecPrivateData.Span[1..].ToArray();
  }

  public static string CodecName => "GTE Vantage animation";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(GavContainer.VideoCodec);

  public static GavVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("This stream is not GAV video.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > Array.MaxLength)
      throw new NotSupportedException("GAV picture dimensions exceed a managed raster.");
    if (stream.CodecPrivateData.Length != GavContainer.PaletteSize + 1)
      throw new InvalidDataException("GAV requires its palette configuration.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var payload = packet.Data.Span;
    if (payload.Length < (this._local ? GavContainer.PaletteSize + 1 : 1))
      throw new InvalidDataException("GAV frame lacks its palette or RLE data.");

    var sourcePalette = this._local ? payload[..GavContainer.PaletteSize] : this._globalPalette.AsSpan();
    var rle = this._local ? payload[GavContainer.PaletteSize..] : payload;
    // Validate the full raster before allocating from the untrusted picture dimensions.
    this._Walk(rle, default, false);
    var pixels = new byte[this._pixels];
    this._Walk(rle, pixels, true);
    var palette = new byte[GavContainer.PaletteSize];
    for (var i = 0; i < palette.Length; ++i) {
      var component = sourcePalette[i];
      if (component > 63)
        throw new InvalidDataException("GAV VGA palette components must fit in six bits.");
      palette[i] = (byte)((component << 2) | (component >> 4));
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = palette,
      PaletteCount = 256,
    };
    return true;
  }

  private void _Walk(ReadOnlySpan<byte> source, Span<byte> destination, bool write) {
    var input = 0;
    var output = 0;
    while (input < source.Length) {
      var opcode = source[input++];
      if (opcode == 0) {
        if (output != this._pixels)
          throw new InvalidDataException("GAV RLE ended before completing the picture.");
        return;
      }

      var count = opcode & 0x7f;
      var repeat = (opcode & 0x80) != 0;
      var consumed = repeat ? 1 : count;
      if (consumed > source.Length - input || count > this._pixels - output)
        throw new InvalidDataException("GAV RLE run exceeds its input or picture.");
      if (write) {
        var target = destination.Slice(output, count);
        if (repeat)
          target.Fill(source[input]);
        else
          source.Slice(input, count).CopyTo(target);
      }
      input += consumed;
      output += count;
    }

    throw new InvalidDataException("GAV RLE is missing its end marker.");
  }
}
