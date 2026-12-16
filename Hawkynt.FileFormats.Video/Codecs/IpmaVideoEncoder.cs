using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Gif;

namespace FileFormat.Codecs;

/// <summary>Encodes fixed-palette Imagination Pilots matte animation with binary transparency.</summary>
// No independent tool has read this writer's output yet.
[VerifiedBy()]
public sealed class IpmaVideoEncoder : IVideoCodecEncoder<IpmaVideoEncoder> {
  private readonly MediaStreamInfo _requested;
  private readonly bool _transparent;
  private uint[]? _palette;
  private Dictionary<uint, byte>? _colors;
  private uint[]? _previous;
  private uint[]? _background;

  public static string CodecName => IpmaVideoDecoder.CodecName;
  public static CodecTag Codec => IpmaVideoDecoder.Ipma;
  public static bool Accepts(MediaStreamInfo stream) => IpmaVideoDecoder.Accepts(stream);

  private IpmaVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._transparent = stream.Codec.EqualsIgnoringCase(IpmaVideoDecoder.Ip20);
    if (!stream.CodecPrivateData.IsEmpty)
      this._SetPalette(IpmaVideoDecoder.ReadPalette(stream.CodecPrivateData.Span, stream.Width, stream.Height));
  }

  public static IpmaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("IPMA/IP20 requires an eight-bit palette video stream.");
    IpmaVideoDecoder.ValidateSize(stream.Width, stream.Height);
    return new(stream);
  }

  private void _SetPalette(uint[] palette) {
    this._palette = palette;
    this._colors = new();
    for (var i = 2; i < palette.Length; ++i)
      this._colors.TryAdd(palette[i], (byte)i);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._requested.Width;
    var height = this._requested.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("IPMA frame geometry or pixel buffer is invalid.");
    if (frame.Format is not (PixelFormat.Indexed8 or PixelFormat.Bgra32 or PixelFormat.Rgba32 or PixelFormat.Bgr24 or PixelFormat.Rgb24))
      throw new NotSupportedException("IPMA requires eight-bit RGB, RGBA or indexed pixels.");

    var bgra = frame.ToBgra32();
    var current = new uint[width * height];
    for (var i = 0; i < current.Length; ++i) {
      var color = BinaryPrimitives.ReadUInt32LittleEndian(bgra.AsSpan(i * 4));
      var alpha = color >> 24;
      if (alpha != 255 && (alpha != 0 || !this._transparent))
        throw new NotSupportedException("IPMA requires opaque pixels; IP20 also allows fully transparent pixels.");
      current[i] = alpha == 0 ? 0u : color;
    }

    if (this._palette == null) {
      var palette = new List<uint> { 0xFF000000, 0xFF000000 };
      var seen = new HashSet<uint>();
      if (frame.Format == PixelFormat.Indexed8 && frame.Palette is { } rgb) {
        for (var i = 0; i < frame.PaletteCount; ++i) {
          var offset = i * 3;
          if (offset + 2 >= rgb.Length)
            throw new InvalidDataException("IPMA input palette is truncated.");
          var color = 0xFF000000u | (uint)rgb[offset] << 16 | (uint)rgb[offset + 1] << 8 | rgb[offset + 2];
          if (seen.Add(color))
            palette.Add(color);
        }
      } else {
        foreach (var color in current)
          if (color != 0 && seen.Add(color))
            palette.Add(color);
      }
      if (palette.Count > 256)
        throw new NotSupportedException("IPMA reserves two palette indices and supports at most 254 paint colors.");
      this._SetPalette(palette.ToArray());
    }

    var first = this._previous == null;
    var indices = new byte[current.Length];
    var independent = this._transparent || first;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (height - 1 - y) * width + x;
        var color = current[at];
        byte index;
        if (!first && color == this._previous![at]) {
          index = 0;
          independent = false;
        } else if (this._transparent && color == 0 || !first && !this._transparent && color == this._background![at])
          index = 1;
        else if (!this._colors!.TryGetValue(color, out index))
          throw new NotSupportedException("IPMA cannot paint a color outside its fixed palette.");
        indices[y * width + x] = index;
      }

    // GIF and IPMA use identical LZW codes. Strip only the GIF transport framing.
    var framed = GifLzwCodec.Encode(indices, 8);
    using var payload = new MemoryStream();
    for (var pos = 1; framed[pos] != 0;) {
      var count = framed[pos++];
      payload.Write(framed, pos, count);
      pos += count;
    }

    if (first && !this._transparent)
      this._background = current;
    this._previous = current;
    packet = new(this._requested.Index, payload.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: independent);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    var palette = this._palette ?? throw new InvalidOperationException("Encode the first IPMA picture or supply a stream palette first.");
    var tag = this._transparent ? IpmaVideoDecoder.Ip20 : IpmaVideoDecoder.Ipma;
    var format = new byte[40 + 4 * palette.Length];
    BinaryPrimitives.WriteInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), this._requested.Width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), this._requested.Height);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(14), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), tag.Value);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(32), palette.Length);
    for (var i = 0; i < palette.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(40 + i * 4), palette[i] & 0xFFFFFFu);
    return new() {
      Index = this._requested.Index, Kind = MediaStreamKind.Video, Codec = tag, Handler = tag,
      CodecId = "V_MS/VFW/FOURCC", Width = this._requested.Width, Height = this._requested.Height,
      BitsPerPixel = 8, CodecPrivateData = format, TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate, DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Language = this._requested.Language, Name = this._requested.Name,
    };
  }
}
