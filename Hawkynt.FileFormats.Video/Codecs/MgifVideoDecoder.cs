using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Mgif;

namespace FileFormat.Codecs;

/// <summary>Decodes MGIF97's delta-integrated LZW and RGB555 palette updates.</summary>
public sealed class MgifVideoDecoder : IVideoCodecDecoder<MgifVideoDecoder> {

  private const int _PIXELS = MgifContainer.Width * MgifContainer.Height;
  private const int _MAX_EXPANDED = 64000;
  private readonly ushort[] _palette = new ushort[256];
  private readonly ushort[] _picture = new ushort[_PIXELS];

  public static string CodecName => "Gates of Skeldal MGIF";
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(MgifContainer.VideoCodec);
  public static MgifVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream) || stream.Width != MgifContainer.Width || stream.Height != MgifContainer.Height)
      throw new NotSupportedException("MGIF pictures must be 320x180.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    ReadOnlyMemory<byte> image = default;
    byte mode = 0;
    foreach (var (type, chunk) in MgifContainer.Chunks(packet.Data)) {
      if (type == 3) {
        if (chunk.Length > 512 || (chunk.Length & 1) != 0)
          throw new InvalidDataException("Invalid MGIF RGB555 palette.");
        for (var i = 0; i < chunk.Length / 2; ++i)
          this._palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(chunk.Span[(i * 2)..]);
      } else if (type is 1 or 2 or 6) {
        image = chunk;
        mode = type;
      }
    }

    if (mode is 1 or 6) {
      var indices = mode == 1 ? _Expand(image.Span) : image.Span;
      if (indices.Length != _PIXELS)
        throw new InvalidDataException("MGIF full picture must contain 57600 indices.");
      for (var i = 0; i < _PIXELS; ++i)
        this._picture[i] = this._palette[indices[i]];
    } else if (mode == 2)
      this._ApplyDelta(_Expand(image.Span));

    var rgb = new byte[_PIXELS * 3];
    for (var i = 0; i < _PIXELS; ++i) {
      var color = this._picture[i];
      rgb[i * 3] = _Scale((color >> 10) & 31);
      rgb[i * 3 + 1] = _Scale((color >> 5) & 31);
      rgb[i * 3 + 2] = _Scale(color & 31);
    }
    frame = new() { Width = MgifContainer.Width, Height = MgifContainer.Height, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }

  private static byte _Scale(int value) => (byte)((value << 3) | (value >> 2));

  private void _ApplyDelta(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("Truncated MGIF delta offset.");
    var mapLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (mapLength > data.Length - 4)
      throw new InvalidDataException("MGIF delta map exceeds its payload.");
    var map = data.Slice(4, (int)mapLength);
    var pixels = data[(4 + (int)mapLength)..];
    var row = 0;
    var column = 0;
    var offset = 0;
    var p = 0;
    while (row < MgifContainer.Height) {
      if (offset >= map.Length)
        throw new InvalidDataException("Truncated MGIF delta map.");
      var skip = map[offset++];
      if (skip >= 192) {
        row += (skip & 63) + 1;
        column = 0;
        continue;
      }
      if (offset >= map.Length)
        throw new InvalidDataException("Missing MGIF delta copy count.");
      column += skip * 2;
      var count = map[offset++] * 2;
      if (column > MgifContainer.Width || count > MgifContainer.Width - column || count > pixels.Length - p)
        throw new InvalidDataException("MGIF delta copy exceeds its row or pixel data.");
      for (var i = 0; i < count; ++i)
        this._picture[row * MgifContainer.Width + column + i] = this._palette[pixels[p++]];
      column += count;
    }
    if (row != MgifContainer.Height || offset != map.Length || p != pixels.Length)
      throw new InvalidDataException("MGIF delta does not consume its map and pixel data exactly.");
  }

  private static byte[] _Expand(ReadOnlySpan<byte> source) {
    const int capacity = 1 << 14;
    var prefixes = new int[capacity];
    var suffixes = new byte[capacity];
    var stack = new byte[capacity];
    var output = new byte[_MAX_EXPANDED];
    var written = 0;
    var width = 9;
    var next = 258;
    var previous = -1;
    byte first = 0, value = 0;
    var bit = 0;
    while (true) {
      if ((long)bit + width > (long)source.Length * 8)
        throw new InvalidDataException("Truncated MGIF LZW code.");
      var code = 0;
      for (var i = 0; i < width; ++i, ++bit)
        code |= ((source[bit >> 3] >> (bit & 7)) & 1) << i;
      if (code == 257)
        return output[..written];
      if (code == 256) {
        width = 9;
        next = 258;
        previous = -1;
        value = 0;
        continue;
      }

      if (code > next || (code == next && previous < 0))
        throw new InvalidDataException("Undefined MGIF LZW code.");
      var entry = code;
      var depth = 0;
      if (entry == next) {
        stack[depth++] = first;
        entry = previous;
      }
      while (entry >= 258) {
        if (entry >= next || depth >= stack.Length - 1)
          throw new InvalidDataException("Invalid MGIF LZW dictionary chain.");
        stack[depth++] = suffixes[entry];
        entry = prefixes[entry];
      }
      if ((uint)entry > 255)
        throw new InvalidDataException("Invalid MGIF LZW literal.");
      first = (byte)entry;
      stack[depth++] = first;
      if (depth > output.Length - written)
        throw new InvalidDataException("MGIF LZW expansion exceeds 64000 bytes.");
      while (depth != 0) {
        value = unchecked((byte)(value + stack[--depth]));
        output[written++] = value;
      }
      if (previous >= 0 && next < capacity) {
        prefixes[next] = previous;
        suffixes[next++] = first;
        if (width < 14 && next == (1 << width) - 1)
          ++width;
      }
      previous = code;
    }
  }
}
