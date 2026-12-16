using System;
using FileFormat.Core;
using FileFormat.J2v;

namespace FileFormat.Codecs;

/// <summary>Decodes CineFeed palette and previous-raster instructions to RGB24.</summary>
public sealed class J2vVideoDecoder : IVideoCodecDecoder<J2vVideoDecoder> {
  private readonly MediaStreamInfo _stream;
  private byte[] _indices;
  private byte[] _palette = new byte[J2vFrame.PaletteSize];

  private J2vVideoDecoder(MediaStreamInfo stream) {
    this._stream = stream;
    this._indices = new byte[stream.Width * stream.Height];
  }

  public static string CodecName => "Jazz Jackrabbit 2 (J2V)";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec == J2vFrame.Tag || string.Equals(stream.CodecId, "jazz2", StringComparison.OrdinalIgnoreCase));
  public static J2vVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Not a jazz2 video stream.");
    J2vFrame.ValidateGeometry(stream.Width, stream.Height);
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var indices = (byte[])this._indices.Clone();
    var palette = (byte[])this._palette.Clone();
    J2vFrame.FromPacket(packet, this._stream.Width, this._stream.Height, indices, this._indices, palette);
    var rgb = new byte[indices.Length * 3];
    for (var i = 0; i < indices.Length; ++i)
      palette.AsSpan(indices[i] * 4, 3).CopyTo(rgb.AsSpan(i * 3, 3));
    this._indices = indices;
    this._palette = palette;
    frame = new() {
      Width = this._stream.Width, Height = this._stream.Height,
      Format = PixelFormat.Rgb24, PixelData = rgb,
    };
    return true;
  }
}
