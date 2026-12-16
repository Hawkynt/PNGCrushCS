using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Kega Game Video: RGB555 literals and copies within or between pictures.</summary>
/// <remarks>
/// Adapted from FFmpeg's kgv1dec.c, copyright (c) 2010 Daniel Verkamp, LGPL-2.1-or-later.
/// Frame geometry is carried in the packet. RGB555 words are expanded to RGB24 without losing
/// native precision. Invalid runs are refused rather than publishing a partially decoded picture.
/// </remarks>
public sealed class Kgv1VideoDecoder : IVideoCodecDecoder<Kgv1VideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("KGV1");
  private ushort[]? _previous;
  private int _width;
  private int _height;

  private Kgv1VideoDecoder() { }

  public static string CodecName => "Kega Game Video (KGV1)";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static Kgv1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Kega Game Video.");

    return new();
  }

  /// <summary>Reads one complete picture, or repeats the last picture for an empty packet.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null) {
        frame = null!;
        return false;
      }

      frame = _Expand(this._previous, this._width, this._height);
      return true;
    }

    _Require(data.Length >= 2, "picture dimensions");
    var width = (data[0] + 1) * 8;
    var height = (data[1] + 1) * 8;
    var count = width * height;
    _Require(data.Length >= 2 + count / 513, "minimum coded picture size");
    var previous = width == this._width && height == this._height ? this._previous : null;
    var current = new ushort[count];
    Span<int> offsets = stackalloc int[8];
    offsets.Fill(-1);
    var input = 2;
    var output = 0;

    while (output < count) {
      _Require(data.Length - input >= 2, "control word");
      var word = BinaryPrimitives.ReadUInt16LittleEndian(data[input..]);
      input += 2;
      if ((word & 0x8000) == 0) {
        current[output++] = word;
        continue;
      }

      var mode = word >> 13;
      if (mode == 7) {
        var slot = (word >> 10) & 7;
        if (offsets[slot] < 0) {
          _Require(data.Length - input >= 3, "previous-frame offset");
          offsets[slot] = data[input] | (data[input + 1] << 8) | (data[input + 2] << 16);
          input += 3;
        }

        var length = (word & 1023) + 3;
        var source = (output + offsets[slot]) % count;
        _Require(previous != null && length <= count - source && length <= count - output, "previous-frame copy");
        previous!.AsSpan(source, length).CopyTo(current.AsSpan(output));
        output += length;
        continue;
      }

      var distance = (word & 8191) + 1;
      var run = mode == 4 ? 2 : 3;
      if (mode == 6) {
        _Require(input < data.Length, "extended copy length");
        run = data[input++] + 4;
      }

      _Require(distance <= output && run <= count - output, "same-frame copy");
      // Forward iteration intentionally allows the source to overlap the destination.
      for (var i = 0; i < run; ++i, ++output)
        current[output] = current[output - distance];
    }

    frame = _Expand(current, width, height);
    this._previous = current;
    this._width = width;
    this._height = height;
    return true;
  }

  private static RawImage _Expand(ushort[] words, int width, int height) {
    var rgb = new byte[words.Length * 3];
    for (var i = 0; i < words.Length; ++i) {
      var word = words[i];
      rgb[3 * i] = _Expand5(word >> 10);
      rgb[3 * i + 1] = _Expand5((word >> 5) & 31);
      rgb[3 * i + 2] = _Expand5(word & 31);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static byte _Expand5(int sample) => (byte)((sample << 3) | (sample >> 2));

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated KGV1 {field}.");
  }
}
