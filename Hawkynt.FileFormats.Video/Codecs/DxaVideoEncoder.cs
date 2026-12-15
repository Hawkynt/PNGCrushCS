using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes opaque indexed or exactly palette-representable DXA pictures with zlib and XOR prediction.</summary>
/// <remarks>Key frames repeat the complete palette, making them independently decodable.
/// FFmpeg interoperability is not yet measured; see dxa-codec-spec.md.</remarks>
public sealed class DxaVideoEncoder : IVideoCodecEncoder<DxaVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private readonly int _size;
  private byte[]? _previous;
  private byte[]? _palette;
  private int _sinceKey;

  public static string CodecName => DxaVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("DEXA");
  public static bool Accepts(MediaStreamInfo stream) => DxaVideoDecoder.Accepts(stream);

  public static DxaVideoEncoder Create(MediaStreamInfo stream) {
    DxaVideoDecoder.Validate(stream);
    return new(stream);
  }

  private DxaVideoEncoder(MediaStreamInfo stream) {
    this._stream = stream;
    this._size = stream.Width * stream.Height;
  }

  /// <summary>Describes the native indexed video stream and preserves its timing.</summary>
  public MediaStreamInfo DescribeStream() => new() {
    Index = this._stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
    CodecId = "dxa", Width = this._stream.Width, Height = this._stream.Height, BitsPerPixel = 8,
    TimeBase = this._stream.TimeBase, FrameRate = this._stream.FrameRate,
    DeclaredFrameCount = this._stream.DeclaredFrameCount,
    Name = this._stream.Name, Language = this._stream.Language,
  };

  /// <summary>Encodes one frame; no quantization or alpha loss is implicit.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("DXA requires complete pictures of the stream's fixed geometry.");
    var (pixels, palette) = this._Index(frame);
    var key = this._previous is null || this._sinceKey >= 29;
    var method = (byte)2;
    byte[]? compressed;
    if (!key && pixels.AsSpan().SequenceEqual(this._previous))
      compressed = null;
    else {
      compressed = _Compress(pixels);
      if (!key) {
        var delta = new byte[this._size];
        for (var i = 0; i < delta.Length; ++i)
          delta[i] = (byte)(pixels[i] ^ this._previous![i]);
        var coded = _Compress(delta);
        if (coded.Length < compressed.Length) {
          compressed = coded;
          method = 3;
        } else
          key = true;
      }
    }

    var hasPalette = key || !palette.AsSpan().SequenceEqual(this._palette);
    var prefix = hasPalette ? 4 + DxaVideoDecoder.PaletteBytes : 0;
    var result = new byte[prefix + (compressed is null ? 4 : 9 + compressed.Length)];
    if (hasPalette) {
      "CMAP"u8.CopyTo(result);
      palette.CopyTo(result, 4);
    }
    var body = result.AsSpan(prefix);
    if (compressed is null)
      "NULL"u8.CopyTo(body);
    else {
      "FRAM"u8.CopyTo(body);
      body[4] = method;
      BinaryPrimitives.WriteInt32BigEndian(body[5..], compressed.Length);
      compressed.CopyTo(body[9..]);
    }

    this._previous = pixels;
    this._palette = palette;
    this._sinceKey = key ? 0 : this._sinceKey + 1;
    packet = new(this._stream.Index, result, presentationTimestamp, presentationTimestamp, IsKeyFrame: key);
    return true;
  }

  private (byte[] Pixels, byte[] Palette) _Index(RawImage frame) {
    var palette = new byte[DxaVideoDecoder.PaletteBytes];
    if (frame.Format == PixelFormat.Indexed8) {
      if (frame.PaletteCount is < 1 or > 256 || frame.Palette is null || frame.Palette.Length < frame.PaletteCount * 3)
        throw new InvalidDataException("DXA indexed input requires a complete palette of 1–256 entries.");
      if (frame.HasAlpha)
        throw new NotSupportedException("DXA cannot store palette alpha.");
      frame.Palette.AsSpan(0, frame.PaletteCount * 3).CopyTo(palette);
      var indices = frame.PixelData.AsSpan(0, this._size).ToArray();
      foreach (var index in indices)
        if (index >= frame.PaletteCount)
          throw new InvalidDataException("DXA input contains an index outside its palette.");
      return (indices, palette);
    }

    if (frame.Format is not (PixelFormat.Rgb24 or PixelFormat.Bgr24 or PixelFormat.Rgba32 or PixelFormat.Bgra32))
      throw new NotSupportedException($"DXA cannot exactly encode {frame.Format} without a separate pixel conversion.");
    var rgba = frame.ToRgba32();
    var colors = new Dictionary<int, byte>();
    var pixels = new byte[this._size];
    for (var i = 0; i < pixels.Length; ++i) {
      var offset = i * 4;
      if (rgba[offset + 3] != 255)
        throw new NotSupportedException("DXA cannot store alpha.");
      var color = rgba[offset] << 16 | rgba[offset + 1] << 8 | rgba[offset + 2];
      if (!colors.TryGetValue(color, out var index)) {
        if (colors.Count == 256)
          throw new NotSupportedException("DXA cannot store more than 256 exact colours per picture.");
        index = (byte)colors.Count;
        colors.Add(color, index);
        rgba.AsSpan(offset, 3).CopyTo(palette.AsSpan(index * 3, 3));
      }
      pixels[i] = index;
    }
    return (pixels, palette);
  }

  private static byte[] _Compress(byte[] pixels) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
      zlib.Write(pixels);
    return output.ToArray();
  }
}
