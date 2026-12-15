using System;
using System.IO;
using System.Collections.Generic;
using FileFormat.Core;
using static FileFormat.Codecs.CaimansProSyntax;

namespace FileFormat.Codecs;

/// <summary>Writes independent Caimans Pro pictures as unsplit flat intra blocks.</summary>
/// <remarks>Uses the supplied cartridge VLC tables, never an embedded ROM.
/// Lossy: each padded 16x16 plane block becomes one representable mean value.</remarks>
public sealed class CaimansProVideoEncoder : IVideoCodecEncoder<CaimansProVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly Code _mode;
  private readonly Code[] _nearest = new Code[256];

  private readonly record struct Code(uint Bits, int Length);

  private CaimansProVideoEncoder(MediaStreamInfo stream) {
    this._stream = stream;
    var syntax = new CaimansProSyntax(stream.CodecPrivateData);
    this._mode = _FlatMode(syntax);
    var values = new Code[256];

    // Each lookup region is constant between consecutive boundaries. Validate
    // every boundary covered by an inverse code, not just its endpoints: ROM
    // tables are supplied by the caller and can contain inconsistent entries.
    var boundaries = new List<uint>();
    for (uint i = 0; i < 64; ++i)
      boundaries.Add(i << 12);
    for (uint i = 1; i < 0xd0; ++i)
      boundaries.Add(i << 18);
    for (uint i = 0x0d; i < 0x94; ++i)
      boundaries.Add(i << 22);
    for (uint i = 0x25; i < 256; ++i)
      boundaries.Add(i << 24);
    foreach (var look in boundaries)
      _Add(syntax, values, look, boundaries);

    for (var value = 0; value < this._nearest.Length; ++value) {
      var best = 256;
      for (var i = 0; i < values.Length; ++i) {
        if (values[i].Length == 0 || Math.Abs(i - value) >= best)
          continue;
        best = Math.Abs(i - value);
        this._nearest[value] = values[i];
      }
      if (best == 256)
        throw new NotSupportedException("Caimans Pro ROM has no usable intra value VLC.");
    }
  }

  public static string CodecName => CaimansProVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.None;
  public static bool Accepts(MediaStreamInfo stream) => CaimansProSyntax.Accepts(stream);

  public static CaimansProVideoEncoder Create(MediaStreamInfo stream) {
    Validate(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("Caimans Pro picture geometry must match the requested stream.");
    if (frame.Format != PixelFormat.Yuv410P8)
      throw new NotSupportedException("Caimans Pro flat encoding requires native Yuv410P8 input.");

    var chroma = ((frame.Width + 3) / 4) * ((frame.Height + 3) / 4);
    if (frame.PixelData.Length < frame.Width * frame.Height + 2 * chroma)
      throw new InvalidDataException("Truncated Caimans Pro source picture.");

    var writer = new BitWriter();
    writer.Put(0x20, 22);
    writer.Put(0, 8);
    writer.Put(0, 2);
    writer.Put(7, 8); // five unused bits, explicit-size format 7
    writer.Put((uint)frame.Width, 12);
    writer.Put((uint)frame.Height, 12);
    writer.Put(0, 2); // no optional fields

    var origin = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var (_, width, height) = Plane(plane, frame.Width, frame.Height);
      for (var y = 0; y < height; y += 16)
        for (var x = 0; x < width; x += 16) {
          var total = 0;
          for (var row = 0; row < 16; ++row)
            for (var col = 0; col < 16; ++col)
              total += frame.PixelData[origin + Math.Min(y + row, height - 1) * width + Math.Min(x + col, width - 1)];
          var code = this._nearest[(total + 128) / 256];
          writer.Put(0, 1); // no subdivision
          writer.Put(this._mode.Bits, this._mode.Length);
          writer.Put(code.Bits, code.Length);
        }
      origin += width * height;
    }

    packet = new(this._stream.Index, writer.Finish(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static Code _FlatMode(CaimansProSyntax syntax) {
    for (var i = 0; i < 128; ++i) {
      var (value, length) = syntax.Mode(true, 5, i);
      if (value != 0 || length is < 1 or > 7)
        continue;
      var code = i >> (7 - length);
      var start = code << (7 - length);
      var end = start + (1 << (7 - length));
      var valid = true;
      for (var j = start; j < end; ++j)
        if (syntax.Mode(true, 5, j) != (0, length)) {
          valid = false;
          break;
        }
      if (valid)
        return new((uint)code, length);
    }
    throw new NotSupportedException("Caimans Pro ROM has no flat root-mode VLC.");
  }

  private static void _Add(CaimansProSyntax syntax, Span<Code> values, uint look, List<uint> boundaries) {
    var (value, length) = syntax.Value(true, look);
    if ((uint)value > 255 || length is < 1 or > 24)
      return;
    var code = look >> (32 - length);
    var first = code << (32 - length);
    var last = first | (uint.MaxValue >> length);
    // A code must resolve identically for any following bits.
    if (syntax.Value(true, first) != (value, length) || syntax.Value(true, last) != (value, length))
      return;
    foreach (var boundary in boundaries) {
      if (boundary <= first)
        continue;
      if (boundary > last)
        break;
      if (syntax.Value(true, boundary) != (value, length))
        return;
    }
    if (values[value].Length == 0 || length < values[value].Length)
      values[value] = new(code, length);
  }
}
