// Adapted from FFmpeg libavcodec/midivid.c, copyright (c) 2019 Paul B Mahol.
// Original: LGPL-2.1-or-later. This adaptation: LGPL-3.0-or-later.
// See THIRD-PARTY-NOTICE.MVDV.txt.
using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes MidiVid VQ (MVDV) into native planar YUV 4:4:4.</summary>
public sealed class MvdvVideoDecoder : IVideoCodecDecoder<MvdvVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MVDV");
  private readonly int _width;
  private readonly int _height;
  private readonly int _planeSize;
  private byte[]? _previous;

  private MvdvVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._planeSize = _CheckGeometry(stream);
  }

  public static string CodecName => "MidiVid VQ (MVDV)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "mvdv", StringComparison.OrdinalIgnoreCase));
  }

  public static MvdvVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not MidiVid VQ (MVDV).");
    return new(stream);
  }

  internal static int _CheckGeometry(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video || stream.Width <= 0 || stream.Height <= 0
        || (stream.Width & 3) != 0 || (stream.Height & 3) != 0
        || (long)stream.Width * stream.Height > 32 * 1024 * 1024)
      throw new NotSupportedException("MVDV requires positive dimensions divisible by four and at most 32 Mi pixels.");
    return stream.Width * stream.Height;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null)
        throw new InvalidDataException("MVDV repeat packet has no reference picture.");
    } else {
      if (data.Length <= 13)
        throw new InvalidDataException("Truncated MVDV packet header.");
      var maskBytes = ((this._width + 31) / 32) * (this._height / 4);
      var blocks = this._planeSize / 4;
      var limit = 8 + maskBytes + 512 * 12 + (blocks + 7) / 8 + blocks + 288;
      ReadOnlySpan<byte> payload = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == 0
        ? _Expand(data[12..], limit)
        : data[12..];
      this._previous = this._Decode(payload, maskBytes, blocks);
    }

    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Yuv444P8,
      PixelData = (byte[])this._previous!.Clone(),
    };
    return true;
  }

  private byte[] _Decode(ReadOnlySpan<byte> payload, int maskBytes, int blocks) {
    var header = _Take(ref payload, 4);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(header);
    var intra = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != 0;
    if (count > 512)
      throw new InvalidDataException("MVDV codebook exceeds 512 addressable vectors.");

    ReadOnlySpan<byte> mask = default;
    var updated = blocks;
    if (!intra) {
      if (this._previous == null)
        throw new InvalidDataException("MVDV inter picture has no reference picture.");
      var declared = BinaryPrimitives.ReadUInt32LittleEndian(_Take(ref payload, 4));
      mask = _Take(ref payload, maskBytes);
      updated = 0;
      for (var y = 0; y < this._height / 4; ++y)
      for (var x = 0; x < this._width / 4; ++x)
        if ((mask[y * ((this._width + 31) / 32) + x / 8] & (1 << (x & 7))) != 0)
          updated += 4;
      if (declared != (uint)updated)
        throw new InvalidDataException("MVDV update count disagrees with the skip bitmap.");
    }

    var vectors = _Take(ref payload, count * 12);
    ReadOnlySpan<byte> high = count > 256 ? _Take(ref payload, (updated + (intra ? 0 : 7)) / 8) : default;
    var low = _Take(ref payload, updated);
    var picture = intra ? new byte[this._planeSize * 3] : (byte[])this._previous!.Clone();
    var index = 0;
    var maskStride = (this._width + 31) / 32;

    for (var row = 0; row < this._height / 2; ++row)
    for (var column = 0; column < this._width / 2; ++column) {
      var group = column / 2;
      if (!intra && (mask[(row / 2) * maskStride + group / 8] & (1 << (group & 7))) == 0)
        continue;

      var vector = (int)low[index];
      if (index / 8 < high.Length)
        vector |= ((high[index / 8] >> (index & 7)) & 1) << 8;
      ++index;
      if (vector >= count)
        throw new InvalidDataException("MVDV vector index exceeds the codebook.");

      var bottom = (this._height - 1 - row * 2) * this._width + column * 2;
      var source = vectors.Slice(vector * 12, 12);
      for (var plane = 0; plane < 3; ++plane) {
        var offset = plane * this._planeSize + bottom;
        picture[offset] = source[plane];
        picture[offset + 1] = source[plane + 3];
        picture[offset - this._width] = source[plane + 6];
        picture[offset - this._width + 1] = source[plane + 9];
      }
    }

    return picture;
  }

  private static ReadOnlySpan<byte> _Take(scoped ref ReadOnlySpan<byte> input, int length) {
    if (input.Length < length)
      throw new InvalidDataException("Truncated MVDV payload.");
    var result = input[..length];
    input = input[length..];
    return result;
  }

  private static byte[] _Expand(ReadOnlySpan<byte> input, int limit) {
    // At most eighteen bytes per two-byte match; also bound expansion by picture geometry.
    var output = new byte[(int)Math.Min(limit, (long)input.Length * 16)];
    var pos = 0;
    while (input.Length >= 3) {
      var flags = BinaryPrimitives.ReadUInt16LittleEndian(_Take(ref input, 2));
      for (var bit = 0; bit < 16 && !input.IsEmpty; ++bit) {
        if ((flags & (1 << bit)) == 0) {
          if (pos == output.Length)
            throw new InvalidDataException("MVDV LZSS expansion exceeds the picture bound.");
          output[pos++] = _Take(ref input, 1)[0];
          continue;
        }

        var pair = _Take(ref input, 2);
        var distance = ((pair[0] & 0xF0) << 4) | pair[1];
        var length = (pair[0] & 15) + 3;
        if (distance > pos || length > output.Length - pos)
          throw new InvalidDataException("Invalid MVDV LZSS match.");
        for (var i = 0; i < length; ++i) {
          output[pos] = distance == 0 ? (byte)0 : output[pos - distance];
          ++pos;
        }
      }
    }

    return output.AsSpan(0, pos).ToArray();
  }
}
