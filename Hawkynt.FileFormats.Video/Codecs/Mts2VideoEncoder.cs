using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.MsMpeg4;
using FileFormat.Codecs.Mts2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes MTS2 at quality 100, preserving all native YUV444 samples using vector and literal coding.</summary>
/// <remarks>FFmpeg's mss4 decoder reads the output back to the samples written. RGB input is converted to BT.601 YUV.
/// DCT output is deliberately not selected: vector escapes represent arbitrary samples without transform loss.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Mts2VideoEncoder : IVideoCodecEncoder<Mts2VideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private byte[][]? _previous;
  private int _sinceKey;

  private Mts2VideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height, Planes: 1,
      BitsPerPixel: 24, Compression: unchecked((int)Codec.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height, BitsPerPixel = 24,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Mts2VideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("MTS2");

  public static Mts2VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException("MTS2 writes 8-bit YUV444 video only.");
    Mts2VideoDecoder.ValidateSize(stream.Width, stream.Height);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MTS2 source geometry or pixel data is invalid.");

    var planar = frame.Format switch {
      PixelFormat.Yuv444P8 => frame,
      PixelFormat.Rgb24 => FastRawImageConverter.Convert(frame, PixelFormat.Yuv444P8, RawImageColorInfo.Bt601Limited),
      _ => throw new NotSupportedException($"MTS2 does not encode {frame.Format} directly."),
    };
    var current = new[] { planar.GetPlaneData(0).ToArray(), planar.GetPlaneData(1).ToArray(), planar.GetPlaneData(2).ToArray() };
    var key = this._previous == null || this._sinceKey >= 120;
    var repeat = !key;
    if (repeat)
      for (var c = 0; c < 3; ++c)
        repeat &= current[c].AsSpan().SequenceEqual(this._previous![c]);

    var bits = new MsMpeg4BitWriter();
    bits.Write(width, 16);
    bits.Write(height, 16);
    bits.Write(key ? 2 : 3, 8);
    bits.Write(0, 8);
    bits.Write(100, 8);
    bits.Write(repeat ? 2 : key ? 0 : 1, 8);
    if (!repeat) {
      var previousVectors = new int[3,4];
      var block = new byte[3,256];
      for (var y = 0; y < height; y += 16)
        for (var x = 0; x < width; x += 16) {
          var unchanged = !key;
          for (var c = 0; c < 3; ++c)
            for (var j = 0; j < 16; ++j)
              for (var i = 0; i < 16; ++i) {
                var at = Math.Min(y + j, height - 1) * width + Math.Min(x + i, width - 1);
                var value = current[c][at];
                block[c,j * 16 + i] = value;
                if (unchanged && value != this._previous![c][at])
                  unchanged = false;
              }

          if (unchanged)
            bits.WriteBit(0);
          else {
            bits.Write(3, 2);
            _WriteVector(bits, block, previousVectors);
          }
        }
    }

    this._previous = current;
    this._sinceKey = key ? 1 : this._sinceKey + 1;
    packet = new(this._stream.Index, bits.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: key);
    return true;
  }

  private static void _WriteVector(MsMpeg4BitWriter bits, byte[,] block, int[,] previous) {
    var lengths = new int[3];
    var vectors = new int[3,4];
    var targets = new int[3,256];
    for (var c = 0; c < 3; ++c) {
      var count = 0;
      for (var i = 0; i < 256; ++i) {
        var value = block[c,i];
        var index = 0;
        while (index < count && vectors[c,index] != value)
          ++index;
        if (index == count && count < 4)
          vectors[c,count++] = value;
        targets[c,i] = index;
      }
      lengths[c] = count == 3 ? 4 : count;
      var kind = c == 0 ? 0 : 1;
      var unary = Array.IndexOf(Mts2Syntax.VectorLengths[kind], lengths[c]);
      for (var i = 0; i < unary; ++i)
        bits.WriteBit(1);
      if (unary < 3)
        bits.WriteBit(0);
      for (var i = 0; i < lengths[c]; ++i) {
        var value = vectors[c,i];
        var delta = ((value - previous[c,i] + 128) & 255) - 128;
        Mts2Syntax.WriteCoefficient(bits, Mts2Syntax.Vector[kind], delta);
        previous[c,i] = value;
      }
    }

    var selectors = new int[3];
    var literals = new int[3];
    for (var row = 0; row < 16; ++row) {
      bits.Write(3, 2); // per-pixel changes, starting with selector zero
      Array.Clear(selectors);
      for (var col = 0; col < 16; ++col) {
        var at = row * 16 + col;
        var change = false;
        for (var c = 0; c < 3; ++c)
          change |= selectors[c] != targets[c,at];
        bits.WriteBit(change ? 1 : 0);
        if (change) {
          var changed = false;
          for (var c = 2; c >= 0; --c) {
            if (lengths[c] == 1)
              continue;
            var target = targets[c,at];
            var update = selectors[c] != target;
            if (c != 0 || changed)
              bits.WriteBit(update ? 1 : 0);
            if (!update)
              continue;
            if (lengths[c] > 2)
              bits.Write(target > selectors[c] ? target - 1 : target, lengths[c] - 2);
            selectors[c] = target;
            changed = true;
          }
        }

        for (var c = 0; c < 3; ++c) {
          if (selectors[c] < lengths[c])
            continue;
          var value = block[c,at];
          var update = value != literals[c];
          bits.WriteBit(update ? 1 : 0);
          if (update)
            bits.Write(value, 8);
          literals[c] = value;
        }
      }
    }
  }
}
