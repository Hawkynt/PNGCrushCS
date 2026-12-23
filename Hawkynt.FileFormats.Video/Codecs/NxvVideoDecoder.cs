using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Nxv;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented full and half-resolution NXV big-endian RGB565 rasters.</summary>
/// <remarks>Half-resolution pictures are expanded by pixel replication. Raster orientation is not
/// independently verified. Version 3.0.2 is not sufficiently documented to decode.</remarks>
public sealed class NxvVideoDecoder : IVideoCodecDecoder<NxvVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _scale;

  private NxvVideoDecoder(int width, int height, int scale) {
    this._width = width;
    this._height = height;
    this._scale = scale;
  }

  public static string CodecName => "NXV RGB565";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(NxvContainer.VideoCodec);
  }

  public static NxvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream.Width, stream.Height, GetScale(stream));
  }

  internal static int GetScale(MediaStreamInfo stream) {
    var scale = stream.CodecId switch {
      "NXV/1.0.0" => 1,
      "NXV/3.0.1" => 2,
      _ => throw new NotSupportedException($"NXV picture layout {stream.CodecId ?? "(unspecified)"} is not documented."),
    };
    if (stream.Width is < 1 or > 255 || stream.Height is < 1 or > 255
        || stream.Width % scale != 0 || stream.Height % scale != 0
        || stream.Width / scale * (stream.Height / scale) * 2 > ushort.MaxValue)
      throw new InvalidDataException("Invalid NXV picture geometry.");
    return scale;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var codedWidth = this._width / this._scale;
    var codedHeight = this._height / this._scale;
    var data = packet.Data.Span;
    if (data.Length != codedWidth * codedHeight * 2)
      throw new InvalidDataException("NXV RGB565 picture length does not match its geometry.");
    var rgb = new byte[this._width * this._height * 3];
    for (var y = 0; y < this._height; ++y)
      for (var x = 0; x < this._width; ++x) {
        var pixel = BinaryPrimitives.ReadUInt16BigEndian(data[((y / this._scale * codedWidth + x / this._scale) * 2)..]);
        var at = (y * this._width + x) * 3;
        var r = (pixel >> 11) & 31;
        var g = (pixel >> 5) & 63;
        var b = pixel & 31;
        rgb[at] = (byte)((r << 3) | (r >> 2));
        rgb[at + 1] = (byte)((g << 2) | (g >> 4));
        rgb[at + 2] = (byte)((b << 3) | (b >> 2));
      }
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Rgb24,
      PixelData = rgb,
    };
    return true;
  }
}
