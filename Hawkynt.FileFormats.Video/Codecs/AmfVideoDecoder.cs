using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Amf;

namespace FileFormat.Codecs;

/// <summary>Decodes Manic Karts AMF delta RLE and six-bit DAC palette records.</summary>
public sealed class AmfVideoDecoder : IVideoCodecDecoder<AmfVideoDecoder> {

  private readonly int _width, _height;
  private byte[] _indices;
  private readonly byte[] _palette = new byte[768];

  private AmfVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._indices = new byte[width * height];
  }

  public static string CodecName => "Manic Karts AMF Video";
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video
    && stream.Codec.EqualsIgnoringCase(AmfContainer.VideoTag);
  public static AmfVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream) || stream.Width is < 1 or > 4096 || stream.Height is < 1 or > 4096)
      throw new NotSupportedException("Invalid AMF video stream or dimensions.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (!AmfContainer.TryRecord(data, out var size) || size != data.Length)
      throw new InvalidDataException("Invalid AMF video record length.");
    var payload = data[3..];
    if (data[0] == AmfContainer.Palette) {
      if (!AmfContainer.IsPalette(payload))
        throw new InvalidDataException("Invalid AMF DAC palette.");
      var start = 3 * payload[0];
      for (var i = 1; i < payload.Length; ++i)
        this._palette[start + i - 1] = ChannelScaling.Expand6(payload[i]);
      frame = default!;
      return false;
    }
    if (data[0] != AmfContainer.Picture)
      throw new InvalidDataException("Unexpected AMF video record type.");

    var indices = (byte[])this._indices.Clone();
    var position = 0;
    var cursor = 0;
    while (cursor < payload.Length) {
      var command = payload[cursor++];
      var count = command switch {
        < 32 => command,
        32 or 63 => _ExtendedLength(payload, ref cursor, indices.Length - position),
        < 63 => command - 31,
        _ => 1,
      };
      if (count > indices.Length - position)
        throw new InvalidDataException("AMF run exceeds picture bounds.");
      if (command > 32) {
        var colour = command >= 64 ? command
          : cursor < payload.Length ? payload[cursor++]
          : throw new InvalidDataException("Truncated AMF repeat colour.");
        indices.AsSpan(position, count).Fill(colour);
      }
      position += count;
    }
    this._indices = indices;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])indices.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static int _ExtendedLength(ReadOnlySpan<byte> data, ref int cursor, int remaining) {
    var count = 32;
    while (cursor < data.Length) {
      var part = data[cursor++];
      count += part;
      if (count > remaining)
        throw new InvalidDataException("AMF extended run exceeds picture bounds.");
      if (part != 255)
        return count;
    }
    throw new InvalidDataException("Truncated AMF extended run.");
  }
}
