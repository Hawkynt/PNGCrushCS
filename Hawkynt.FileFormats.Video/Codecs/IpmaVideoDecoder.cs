using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Imagination Pilots matte animation with an immutable or transparent background.</summary>
public sealed class IpmaVideoDecoder : IVideoCodecDecoder<IpmaVideoDecoder> {
  internal static readonly CodecTag Ipma = CodecTag.FromCharacters("Ipma");
  internal static readonly CodecTag Ip20 = CodecTag.FromCharacters("Ip20");
  private readonly int _width;
  private readonly int _height;
  private readonly bool _transparent;
  private readonly uint[] _palette;
  private readonly uint[] _canvas;
  private uint[]? _background;

  public static string CodecName => "Imagination Pilots Matte Animation";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Ipma) || stream.Codec.EqualsIgnoringCase(Ip20));

  internal static void ValidateSize(int width, int height) {
    if (width <= 0 || height <= 0 || (long)width * height > 16_777_216)
      throw new NotSupportedException("IPMA dimensions are invalid or exceed the 16-megapixel safety limit.");
  }

  internal static uint[] ReadPalette(ReadOnlySpan<byte> format, int width, int height) {
    if (format.Length < 40)
      throw new InvalidDataException("IPMA requires a BITMAPINFOHEADER and palette.");
    var size = BinaryPrimitives.ReadInt32LittleEndian(format);
    var count = BinaryPrimitives.ReadInt32LittleEndian(format[32..]);
    if (count == 0)
      count = 256;
    if (size < 40 || size > format.Length || count is < 2 or > 256 || format.Length - size < count * 4)
      throw new InvalidDataException("Invalid IPMA palette extent.");
    if (BinaryPrimitives.ReadInt32LittleEndian(format[4..]) != width ||
        BinaryPrimitives.ReadInt32LittleEndian(format[8..]) != height ||
        BinaryPrimitives.ReadInt16LittleEndian(format[14..]) != 8)
      throw new NotSupportedException("IPMA requires matching bottom-up eight-bit geometry.");
    var palette = new uint[count];
    for (var i = 0; i < count; ++i)
      palette[i] = (BinaryPrimitives.ReadUInt32LittleEndian(format[(size + i * 4)..]) & 0xFFFFFFu) | 0xFF000000u;
    return palette;
  }

  private IpmaVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    ValidateSize(this._width, this._height);
    this._transparent = stream.Codec.EqualsIgnoringCase(Ip20);
    this._palette = ReadPalette(stream.CodecPrivateData.Span, this._width, this._height);
    this._canvas = new uint[this._width * this._height];
  }

  public static IpmaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Not an IPMA or IP20 video stream.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var first = !this._transparent && this._background == null;
    if (!packet.Data.IsEmpty) {
      var indices = _DecodeLzw(packet.Data.Span, this._canvas.Length);
      foreach (var index in indices)
        if (index >= this._palette.Length || first && index < 2)
          throw new InvalidDataException("Invalid IPMA palette index or reserved index in the initial background.");

      for (var y = 0; y < this._height; ++y)
        for (var x = 0; x < this._width; ++x) {
          var index = indices[y * this._width + x];
          var at = (this._height - 1 - y) * this._width + x;
          if (index >= 2)
            this._canvas[at] = this._palette[index];
          else if (index == 1)
            this._canvas[at] = this._background == null ? 0u : this._background[at];
        }
      if (first)
        this._background = (uint[])this._canvas.Clone();
    } else if (first)
      throw new InvalidDataException("IPMA cannot repeat before its background frame.");

    var pixels = new byte[this._canvas.Length * 4];
    for (var i = 0; i < this._canvas.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan(i * 4), this._canvas[i]);
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Bgra32, PixelData = pixels };
    return true;
  }

  // Raw GIF-style LZW. Unlike the still-image reader, enforce the output bound before writing
  // any dictionary expansion and require the end code, so malformed packets cannot grow memory.
  private static byte[] _DecodeLzw(ReadOnlySpan<byte> data, int length) {
    var output = new byte[length];
    Span<ushort> prefix = stackalloc ushort[4096];
    Span<byte> suffix = stackalloc byte[4096];
    Span<byte> stack = stackalloc byte[4096];
    var next = 258;
    var width = 9;
    var previous = -1;
    var first = 0;
    var position = 0;
    var bits = 0;
    uint buffer = 0;
    var written = 0;
    while (true) {
      while (bits < width) {
        if (position == data.Length)
          throw new InvalidDataException("Truncated IPMA LZW packet.");
        buffer |= (uint)data[position++] << bits;
        bits += 8;
      }
      var code = (int)(buffer & ((1u << width) - 1));
      buffer >>= width;
      bits -= width;
      if (code == 256) {
        next = 258;
        width = 9;
        previous = -1;
        continue;
      }
      if (code == 257) {
        if (written != length)
          throw new InvalidDataException("IPMA LZW frame has the wrong decoded size.");
        return output;
      }

      var current = code;
      var count = 0;
      if (code == next && previous >= 0 && next < 4096) {
        stack[count++] = (byte)first;
        current = previous;
      } else if (code >= next)
        throw new InvalidDataException("Invalid IPMA LZW dictionary reference.");

      while (current >= 258) {
        if (count >= stack.Length - 1 || current >= next)
          throw new InvalidDataException("Invalid IPMA LZW dictionary chain.");
        stack[count++] = suffix[current];
        current = prefix[current];
      }
      if (current >= 256)
        throw new InvalidDataException("Invalid IPMA LZW literal.");
      first = current;
      stack[count++] = (byte)current;
      if (count > length - written)
        throw new InvalidDataException("IPMA LZW frame exceeds its declared size.");
      while (count > 0)
        output[written++] = stack[--count];

      if (previous >= 0 && next < 4096) {
        prefix[next] = (ushort)previous;
        suffix[next++] = (byte)first;
        if (next == 1 << width && width < 12)
          ++width;
      }
      previous = code;
    }
  }
}
