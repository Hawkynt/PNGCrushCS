using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independent MVC2 pictures using a frame palette and 4x4 block truncation coding.</summary>
/// <remarks>
/// Each 2x2 quadrant uses its most distant pair of palette colours, with nearest-colour selection.
/// At most 128 distinct source colours are preserved in the palette; otherwise a regular 125-colour
/// RGB cube is used. Alpha is discarded. The coding is lossy for general images.
/// </remarks>
public sealed class Mvc2VideoEncoder : IVideoCodecEncoder<Mvc2VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("mvc2");
  private readonly MediaStreamInfo _stream;

  private Mvc2VideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height, BitsPerPixel = 32,
      FrameRate = stream.FrameRate, TimeBase = stream.TimeBase, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Mvc2VideoDecoder.CodecName;

  public static CodecTag Codec => _Tag;

  public static Mvc2VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var width = stream.Width;
    var height = stream.Height;
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MVC2 only encodes video streams.");
    if (width < 4 || height < 4 || width > ushort.MaxValue || height > ushort.MaxValue
        || (width & 3) != 0 || (height & 3) != 0 || (long)width * height * 4 > int.MaxValue)
      throw new NotSupportedException($"MVC2 encoding requires a representable multiple-of-four picture, not {width}x{height}.");
    if (stream.BitsPerPixel is not (0 or 24 or 32))
      throw new NotSupportedException($"MVC2 does not encode {stream.BitsPerPixel} bits per pixel.");

    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MVC2 source image does not match the stream geometry or is truncated.");

    var picture = frame.Format == PixelFormat.Bgr24 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Bgr24);
    var pixels = picture.PixelData.AsSpan();
    var lookup = new Dictionary<int, byte>();
    var palette = new List<int>(128);
    var cube = false;
    for (var i = 0; i < width * height * 3; i += 3) {
      var colour = _ReadColour(pixels[i..]);
      if (lookup.ContainsKey(colour))
        continue;
      if (palette.Count == 128) {
        cube = true;
        break;
      }
      lookup.Add(colour, (byte)palette.Count);
      palette.Add(colour);
    }

    if (cube) {
      palette.Clear();
      for (var r = 0; r < 5; ++r)
        for (var g = 0; g < 5; ++g)
          for (var b = 0; b < 5; ++b)
            palette.Add((_Level(r) << 16) | (_Level(g) << 8) | _Level(b));
    }

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[6];
    BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)height);
    header[4] = 0;
    header[5] = (byte)palette.Count;
    output.Write(header);
    foreach (var colour in palette) {
      output.WriteByte((byte)(colour >> 16));
      output.WriteByte((byte)(colour >> 8));
      output.WriteByte((byte)colour);
    }

    Span<byte> indices = stackalloc byte[16];
    Span<byte> pairs = stackalloc byte[8];
    Span<byte> maskBytes = stackalloc byte[2];
    Span<int> samples = stackalloc int[16];
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        for (var row = 0; row < 4; ++row)
          for (var col = 0; col < 4; ++col) {
            var pos = row * 4 + col;
            var colour = _ReadColour(pixels[(((y + row) * width + x + col) * 3)..]);
            samples[pos] = colour;
            indices[pos] = cube ? _CubeIndex(colour) : lookup[colour];
          }

        var first = indices[0];
        var second = first;
        var twoColours = true;
        for (var i = 1; i < 16; ++i) {
          var index = indices[i];
          if (index == first)
            continue;
          if (second == first)
            second = index;
          else if (index != second) {
            twoColours = false;
            break;
          }
        }

        if (twoColours && first == second) {
          var colour = palette[first];
          var blue = colour & 255;
          var green = (colour >> 8) & 255;
          var red = colour >> 16;
          var six = blue >> 2;
          if (red == green && green == blue && ((six << 2) | (six >> 4)) == blue)
            output.WriteByte((byte)(0xC0 | six));
          else {
            output.WriteByte(first);
            output.WriteByte((byte)(0x80 | first));
          }
          continue;
        }

        var mask = 0;
        if (twoColours) {
          output.WriteByte(first);
          output.WriteByte((byte)(0x80 | second));
          for (var i = 0; i < 16; ++i)
            if (indices[i] == second)
              mask |= 1 << i;
        } else {
          for (var q = 0; q < 4; ++q) {
            var top = q / 2 * 8 + q % 2 * 2;
            var a = indices[top];
            var b = a;
            var farthest = -1;
            for (var i = 0; i < 4; ++i)
              for (var j = i + 1; j < 4; ++j) {
                var left = indices[top + i / 2 * 4 + i % 2];
                var right = indices[top + j / 2 * 4 + j % 2];
                var distance = _Distance(palette[left], palette[right]);
                if (distance <= farthest)
                  continue;
                farthest = distance;
                a = left;
                b = right;
              }
            pairs[q * 2] = a;
            pairs[q * 2 + 1] = b;
            for (var i = 0; i < 4; ++i) {
              var pos = top + i / 2 * 4 + i % 2;
              if (_Distance(samples[pos], palette[b]) < _Distance(samples[pos], palette[a]))
                mask |= 1 << pos;
            }
          }
          output.Write(pairs);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(maskBytes, (ushort)mask);
        output.Write(maskBytes);
      }

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static int _ReadColour(ReadOnlySpan<byte> bgr) => bgr[0] | (bgr[1] << 8) | (bgr[2] << 16);
  private static int _Level(int index) => (index * 255 + 2) / 4;
  private static int _Quantize(int component) => (component * 4 + 127) / 255;
  private static byte _CubeIndex(int colour) =>
    (byte)(_Quantize(colour >> 16) * 25 + _Quantize((colour >> 8) & 255) * 5 + _Quantize(colour & 255));

  private static int _Distance(int a, int b) {
    var dr = (a >> 16) - (b >> 16);
    var dg = ((a >> 8) & 255) - ((b >> 8) & 255);
    var db = (a & 255) - (b & 255);
    return dr * dr + dg * dg + db * db;
  }
}
