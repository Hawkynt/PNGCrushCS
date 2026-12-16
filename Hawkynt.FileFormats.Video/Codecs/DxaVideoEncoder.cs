using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes DXA pictures: zlib key frames with their complete palette, XOR deltas
/// (method 3) when smaller, and NULL repeats for unchanged indices.</summary>
/// <remarks>Indexed input keeps its palette and indices exactly; other input goes through the shared
/// palette quantizer. A key frame is forced at least every <see cref="KeyFrameInterval"/> pictures.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DxaVideoEncoder : IVideoCodecEncoder<DxaVideoEncoder> {

  internal const int KeyFrameInterval = 30;
  private readonly MediaStreamInfo _stream;
  private readonly int _size;
  private byte[]? _previous;
  private byte[]? _palette;
  private int _sinceKey;

  private DxaVideoEncoder(MediaStreamInfo stream) {
    var timeBase = stream.FrameRate.IsKnown ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
      : stream.TimeBase.IsKnown ? stream.TimeBase : new Rational(1, 10);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = timeBase, FrameRate = new(timeBase.Denominator, timeBase.Numerator),
      DeclaredFrameCount = stream.DeclaredFrameCount,
    };
    this._size = stream.Width * stream.Height;
  }

  public static string CodecName => DxaVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("DEXA");

  public static DxaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!DxaVideoDecoder.Accepts(stream) || stream.Width is <= 0 or > 2048 || stream.Height is <= 0 or > 2048
        || (stream.Width & 3) != 0 || (stream.Height & 3) != 0)
      throw new NotSupportedException("DXA encoding requires DEXA video and complete 4x4 blocks up to 2048 pixels per axis.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("DXA picture does not match the stream geometry.");
    var (indices, palette) = this._Index(frame);

    var key = this._previous is null || this._sinceKey >= KeyFrameInterval - 1;
    var method = (byte)2;
    byte[]? compressed = null;
    if (key || !indices.AsSpan().SequenceEqual(this._previous)) {
      compressed = _Compress(indices);
      if (!key) {
        var delta = new byte[this._size];
        for (var i = 0; i < delta.Length; ++i)
          delta[i] = (byte)(indices[i] ^ this._previous![i]);
        var coded = _Compress(delta);
        if (coded.Length < compressed.Length) {
          compressed = coded;
          method = 3;
        } else
          // A whole index plane is no larger than the delta: make it a restart point.
          key = true;
      }
    }

    // A key frame carries its palette so that it decodes on its own; others only when it changed.
    var hasPalette = key || !palette.AsSpan().SequenceEqual(this._palette);
    var prefix = hasPalette ? 4 + DxaVideoDecoder.PaletteBytes : 0;
    var data = new byte[checked(prefix + (compressed is null ? 4 : 9 + compressed.Length))];
    if (hasPalette) {
      "CMAP"u8.CopyTo(data);
      palette.CopyTo(data, 4);
    }
    var body = data.AsSpan(prefix);
    if (compressed is null)
      "NULL"u8.CopyTo(body);
    else {
      "FRAM"u8.CopyTo(body);
      body[4] = method;
      BinaryPrimitives.WriteUInt32BigEndian(body[5..], (uint)compressed.Length);
      compressed.CopyTo(body[9..]);
    }

    this._previous = indices;
    this._palette = palette;
    this._sinceKey = key ? 0 : this._sinceKey + 1;
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, 1, key);
    return true;
  }

  private (byte[] Indices, byte[] Palette) _Index(RawImage frame) {
    var palette = new byte[DxaVideoDecoder.PaletteBytes];
    if (frame.Format == PixelFormat.Indexed8) {
      if (frame.PaletteCount is < 1 or > 256 || frame.Palette is null || frame.Palette.Length < frame.PaletteCount * 3)
        throw new InvalidDataException("DXA indexed input requires a complete palette of 1-256 entries.");
      if (frame.HasAlpha)
        throw new NotSupportedException("DXA has no alpha channel.");
      frame.Palette.AsSpan(0, frame.PaletteCount * 3).CopyTo(palette);
      var indices = frame.PixelData.AsSpan(0, this._size).ToArray();
      foreach (var index in indices)
        if (index >= frame.PaletteCount)
          throw new InvalidDataException("DXA input contains an index outside its palette.");
      return (indices, palette);
    }

    var bgra = frame.ToBgra32();
    for (var i = 3; i < this._size * 4; i += 4)
      if (bgra[i] != 255)
        throw new NotSupportedException("DXA has no alpha channel.");
    var quantized = ColorQuantizer.Quantize(bgra, this._size, 256);
    quantized.Palette.CopyTo(palette, 0);
    return (ColorQuantizer.PackIndices(quantized.Indices, PixelFormat.Indexed8), palette);
  }

  private static byte[] _Compress(byte[] indices) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(indices);
    return output.ToArray();
  }
}
