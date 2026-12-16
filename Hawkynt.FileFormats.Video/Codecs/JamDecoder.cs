using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jam;

namespace FileFormat.Codecs;

/// <summary>Decodes JAM indexed pictures with raw, intra-LZSS and previous-picture LZSS coding.</summary>
public sealed class JamDecoder : IVideoCodecDecoder<JamDecoder> {
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _palette = new byte[768];
  private byte[]? _previous;

  private JamDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "JAM video";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(JamContainer.Tag);

  public static JamDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width <= 0 || stream.Height <= 0
        || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("JAM requires valid dimensions of at most 64 megapixels.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var chunk = packet.Data.Span;
    if (JamContainer.ChunkLength(chunk) != chunk.Length)
      throw new InvalidDataException("JAM packet contains more than one chunk.");
    var type = JamContainer.Word(chunk, 0);
    var method = JamContainer.Word(chunk, 4);
    var expanded = JamContainer.Word(chunk, 12);
    var payload = chunk[JamContainer.HeaderSize..];
    if (type == 3)
      return false;
    if (type == 2) {
      if (payload.Length != this._palette.Length || expanded != this._palette.Length)
        throw new NotSupportedException("JAM partial or compressed palette updates are not verified.");
      payload.CopyTo(this._palette);
      return false;
    }

    var count = this._width * this._height;
    if (expanded != count)
      throw new InvalidDataException("JAM picture size differs from its declared dimensions.");
    if (method == 2 && payload.Length != count)
      throw new InvalidDataException("JAM raw picture has the wrong length.");
    // Even an all-copy flag word can expand at most 32 tokens of 34 bytes each.
    if (method != 2 && (long)payload.Length * 17 < count)
      throw new InvalidDataException("JAM compressed picture cannot expand to its declared size.");
    var indices = new byte[count];
    if (method == 2)
      payload.CopyTo(indices);
    else
      this._Expand(payload, indices, method == 0);

    var rgb = new byte[count * 3];
    for (var i = 0; i < count; ++i)
      this._palette.AsSpan(indices[i] * 3, 3).CopyTo(rgb.AsSpan(i * 3, 3));
    this._previous = indices;
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }

  private void _Expand(ReadOnlySpan<byte> payload, Span<byte> destination, bool differential) {
    var input = 0;
    var output = 0;
    while (output < destination.Length) {
      if (payload.Length - input < 4)
        throw new InvalidDataException("Truncated JAM LZSS flags.");
      var flags = JamContainer.Word(payload, input);
      input += 4;
      for (var bit = 0; bit < 32 && output < destination.Length; ++bit) {
        if ((flags & (1u << bit)) != 0) {
          if (input >= payload.Length)
            throw new InvalidDataException("Truncated JAM LZSS literal.");
          destination[output++] = payload[input++];
          continue;
        }

        if (payload.Length - input < 2)
          throw new InvalidDataException("Truncated JAM LZSS copy token.");
        var token = payload[input] | (payload[input + 1] << 8);
        input += 2;
        var length = (token >> 11) + 3;
        var source = output + (token & 2047) - (differential ? 1024 : 2081);
        if (length > destination.Length - output || source < 0)
          throw new InvalidDataException("JAM LZSS copy lies outside the picture.");
        if (differential) {
          if (this._previous is not { } previous || source > previous.Length - length)
            throw new InvalidDataException("JAM differential copy has no valid previous-picture source.");
          previous.AsSpan(source, length).CopyTo(destination[output..]);
          output += length;
        } else {
          if (source >= output)
            throw new InvalidDataException("JAM intra copy references unwritten pixels.");
          for (var i = 0; i < length; ++i)
            destination[output++] = destination[source + i];
        }
      }
    }
  }
}
