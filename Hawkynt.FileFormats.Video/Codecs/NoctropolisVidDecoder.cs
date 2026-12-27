using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.NoctropolisVid;

namespace FileFormat.Codecs;

/// <summary>Reconstructs Noctropolis VID pictures from palette, full and delta packets.</summary>
public sealed class NoctropolisVidDecoder : IVideoCodecDecoder<NoctropolisVidDecoder> {
  private static readonly CodecTag _Codec = CodecTag.FromCharacters("VID ");
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _pixels;
  private readonly byte[] _palette = new byte[768];
  private readonly int _version;

  private NoctropolisVidDecoder(int width, int height, int version) {
    this._width = width;
    this._height = height;
    this._version = version;
    this._pixels = new byte[checked(width * height)];
  }

  public static string CodecName => "Noctropolis VID";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Codec);

  public static NoctropolisVidDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("Noctropolis VID raster exceeds the supported decoder dimensions.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Noctropolis VID uses eight-bit palette indices.");
    // The container's header (private data) gives the version, whose deltas end differently.
    var header = stream.ContainerPrivateData.Span;
    return new(stream.Width, stream.Height, header.Length > 4 && header.StartsWith("VID\0"u8) && header[4] == 1 ? 1 : 2);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = default!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      throw new InvalidDataException("Empty Noctropolis VID packet.");
    if (data[0] == 2) {
      if (data.Length != 769)
        throw new InvalidDataException("Noctropolis VID palette must contain 256 RGB triplets.");
      for (var i = 0; i < this._palette.Length; ++i)
        this._palette[i] = ChannelScaling.Expand6(data[i + 1] & 63);
      return false;
    }

    if (data.Length < 3)
      throw new InvalidDataException("Truncated Noctropolis VID picture header.");
    switch (data[0]) {
      case 0:
        if (data.Length - 3 != this._pixels.Length)
          throw new InvalidDataException("Noctropolis VID raw picture size does not match the raster.");
        data[3..].CopyTo(this._pixels);
        break;
      case 1:
      case 3:
      case 4:
        var at = 3;
        var row = 0;
        if (data[0] == 4) {
          if (data.Length < 5)
            throw new InvalidDataException("Truncated Noctropolis VID partial picture header.");
          row = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]);
          at = 5;
          if (row > this._height)
            throw new InvalidDataException("Noctropolis VID partial picture row is outside the raster.");
        }
        // A partial picture starting just below the raster changes nothing and has no terminator.
        if (row < this._height) {
          var canvas = this._pixels.AsSpan(row * this._width);
          NoctropolisVidContainer.WalkRaster(data, ref at, canvas.Length, data[0] == 3, this._version, canvas);
        }
        if (at != data.Length)
          throw new InvalidDataException("Unexpected bytes after Noctropolis VID raster.");
        break;
      default:
        throw new NotSupportedException($"Unknown Noctropolis VID picture packet 0x{data[0]:X2}.");
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._pixels.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }
}
