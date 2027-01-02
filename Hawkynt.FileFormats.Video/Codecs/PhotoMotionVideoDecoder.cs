using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.PhotoMotion;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the pictures of IBM PhotoMotion films, which the PC games of American Laser Games play as well.</summary>
/// <remarks>A packet holds whole chunks: a palette where there is a new one, then the picture. See <c>SPEC.md</c>.</remarks>
public sealed class PhotoMotionVideoDecoder : IVideoCodecDecoder<PhotoMotionVideoDecoder> {

  internal const string CodecId = "mmvideo";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("IBMM");

  private readonly int _width;
  private readonly int _height;
  private byte[] _pixels;
  private byte[] _palette = new byte[768];

  private PhotoMotionVideoDecoder(MediaStreamInfo stream) {
    (this._width, this._height) = PhotoMotionPicture.SizeOf(stream);
    this._pixels = new byte[this._width * this._height];
  }

  public static string CodecName => "IBM PhotoMotion Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  public static PhotoMotionVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    // A damaged packet leaves picture and palette as they were.
    var (pixels, palette) = (this._pixels, this._palette);
    var isDrawn = false;
    for (var rest = packet.Data.Span; !rest.IsEmpty;) {
      if (rest.Length < PhotoMotionChunk.PreambleSize || BinaryPrimitives.ReadUInt32LittleEndian(rest[2..]) > rest.Length - PhotoMotionChunk.PreambleSize)
        throw new InvalidDataException("A PhotoMotion packet ends within a chunk.");

      var type = BinaryPrimitives.ReadUInt16LittleEndian(rest);
      var end = PhotoMotionChunk.PreambleSize + (int)BinaryPrimitives.ReadUInt32LittleEndian(rest[2..]);
      var data = rest[PhotoMotionChunk.PreambleSize..end];
      rest = rest[end..];
      if (PhotoMotionChunk.IsPalette(type))
        palette = _Load(type, data, palette);
      else if (isDrawn || !PhotoMotionChunk.IsPicture(type))
        throw new InvalidDataException($"A PhotoMotion packet holds one picture after its palettes, no chunk of type 0x{type:X2}.");
      else {
        pixels = pixels.AsSpan().ToArray();
        PhotoMotionPicture.Decode(type, data, pixels, this._width);
        isDrawn = true;
      }
    }

    (this._pixels, this._palette) = (pixels, palette);
    if (!isDrawn)
      return false;

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels.AsSpan().ToArray(),
      Palette = palette,
      PaletteCount = 256,
    };
    return true;
  }

  private static byte[] _Load(ushort type, ReadOnlySpan<byte> data, byte[] palette) {
    var (first, count) = (0, 256);
    if (type == PhotoMotionChunk.Palette) {
      if (data.Length < 4)
        throw new InvalidDataException("A PhotoMotion palette ends within its range.");
      (first, count) = (BinaryPrimitives.ReadUInt16LittleEndian(data), BinaryPrimitives.ReadUInt16LittleEndian(data[2..]));
      data = data[4..];
    }

    if (first + count > 256 || data.Length < 3 * count)
      throw new InvalidDataException($"A PhotoMotion palette states {count} colours from index {first} in {data.Length} bytes.");

    // Pictures given out earlier keep the palette they were shown with.
    var result = palette.AsSpan().ToArray();
    for (var i = 0; i < 3 * count; ++i)
      result[3 * first + i] = (byte)(data[i] << 2);
    return result;
  }
}
