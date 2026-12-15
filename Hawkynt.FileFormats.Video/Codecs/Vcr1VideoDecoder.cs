using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes ATI VCR1 to native planar 8-bit YUV 4:1:0.</summary>
/// <remarks>Adapted from FFmpeg's LGPL-2.1-or-later vcr1.c; see THIRD-PARTY-NOTICE.Vcr1.txt.</remarks>
public sealed class Vcr1VideoDecoder : IVideoCodecDecoder<Vcr1VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VCR1");
  private readonly int _width;
  private readonly int _height;
  private readonly int _pixels;
  private readonly int _packetSize;

  private Vcr1VideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    (this._pixels, this._packetSize) = Vcr1Packing.Geometry(stream);
  }

  public static string CodecName => "ATI VCR1";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Vcr1VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not ATI VCR1 video.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    if (data.Length < this._packetSize)
      throw new InvalidDataException($"VCR1 packet needs {this._packetSize} bytes; received {data.Length}.");

    var pixels = new byte[this._pixels + this._pixels / 8];
    var chromaLength = this._pixels / 16;
    var cb = pixels.AsSpan(this._pixels, chromaLength);
    var cr = pixels.AsSpan(this._pixels + chromaLength, chromaLength);
    var pos = 32;
    var chroma = 0;
    for (var y = 0; y < this._height; y += 4) {
      var seeds = data.Slice(pos, 4);
      pos += 4;
      for (var row = 0; row < 4; ++row) {
        var luma = pixels.AsSpan((y + row) * this._width, this._width);
        var previous = seeds[row];
        for (var x = 0; x < this._width; x += row == 0 ? 4 : 8) {
          var block = data.Slice(pos, 4);
          pos += 4;
          _ReadPair(block[2], data, luma, x, ref previous);
          if (row == 0) {
            _ReadPair(block[0], data, luma, x + 2, ref previous);
            cb[chroma] = block[3];
            cr[chroma++] = block[1];
          } else {
            _ReadPair(block[3], data, luma, x + 2, ref previous);
            _ReadPair(block[0], data, luma, x + 4, ref previous);
            _ReadPair(block[1], data, luma, x + 6, ref previous);
          }
        }
      }
    }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv410P8, PixelData = pixels };
    return true;
  }

  private static void _ReadPair(byte codes, ReadOnlySpan<byte> table, Span<byte> row, int x, ref byte previous) {
    if (x != 0)
      previous = unchecked((byte)(previous + table[2 * (codes & 15)]));
    row[x] = previous;
    previous = unchecked((byte)(previous + table[2 * (codes >> 4)]));
    row[x + 1] = previous;
  }
}
