using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;
using FileFormat.Codecs.Dxa;

namespace FileFormat.Codecs;

/// <summary>Decodes paletted Feeble Files / ScummVM DXA pictures and their delta frames.</summary>
public sealed class DxaVideoDecoder : IVideoCodecDecoder<DxaVideoDecoder> {

  internal const int PaletteBytes = 768;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previous;
  private byte[] _palette = new byte[PaletteBytes];

  private DxaVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Feeble Files / ScummVM DXA";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("DEXA"))
      || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("DXA "))
      || string.Equals(stream.CodecId, "dxa", StringComparison.OrdinalIgnoreCase));

  public static DxaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("DXA requires DEXA video.");
    if (stream.Width is <= 0 or > 2048 || stream.Height is <= 0 or > 2048
        || (stream.Width & 3) != 0 || (stream.Height & 3) != 0)
      throw new NotSupportedException("DXA decoding requires dimensions up to 2048 and complete 4x4 blocks.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var palette = this._palette;
    while (data.Length >= 4 && data[..4].SequenceEqual("CMAP"u8)) {
      if (data.Length < 4 + PaletteBytes)
        throw new InvalidDataException("Truncated DXA palette.");
      palette = data.Slice(4, PaletteBytes).ToArray();
      data = data[(4 + PaletteBytes)..];
    }

    var pixels = this._width * this._height;
    byte[] indices;
    // A NULL tag, or a packet with no picture at all, repeats the previous indices.
    if (packet.Data.IsEmpty || data.SequenceEqual("NULL"u8))
      indices = this._previous ?? new byte[pixels];
    else {
      if (data.Length < 9 || !data[..4].SequenceEqual("FRAM"u8)
          || BinaryPrimitives.ReadUInt32BigEndian(data[5..]) != data.Length - 9)
        throw new InvalidDataException("Invalid DXA frame packet.");
      var method = data[4];
      if (method is not (2 or 3 or 5 or 12 or 13))
        throw new NotSupportedException($"DXA compression type {method} has no verified pixel layout.");
      var inflated = _Inflate(data[9..], method is 12 or 13 ? checked(pixels * 2 + 12) : pixels);
      if (method is 2 or 3 or 5) {
        if (inflated.Length != pixels)
          throw new InvalidDataException("DXA zlib frame does not contain one index per pixel.");
        indices = inflated;
        if (method != 2) {
          var previous = this._previous ?? throw new InvalidDataException("DXA XOR frame has no reference picture.");
          for (var i = 0; i < pixels; ++i)
            indices[i] ^= previous[i];
        }
      } else {
        var previous = this._previous ?? throw new InvalidDataException("DXA block frame has no reference picture.");
        indices = DxaBlocks.Decode(inflated, previous, this._width, this._height, method);
      }
    }

    this._palette = palette;
    this._previous = indices;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])indices.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static byte[] _Inflate(ReadOnlySpan<byte> payload, int maximum) {
    using var input = new MemoryStream(payload.ToArray(), writable: false);
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    var result = new byte[maximum];
    var written = 0;
    while (written < result.Length) {
      var read = zlib.Read(result.AsSpan(written));
      if (read == 0)
        break;
      written += read;
    }
    if (zlib.ReadByte() != -1)
      throw new InvalidDataException("DXA frame expands beyond its geometry-derived limit.");
    return written == result.Length ? result : result.AsSpan(0, written).ToArray();
  }
}
