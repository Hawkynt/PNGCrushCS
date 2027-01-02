using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Thp;

/// <summary>Streams, pictures and audio blocks the THP and MTH tests share.</summary>
internal static class ThpFilms {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("THP ");

  internal static MediaStreamInfo Video(int width, int height, Rational? rate = null, ReadOnlyMemory<byte> state = default) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Tag, CodecId = "thp", Width = width, Height = height,
    FrameRate = rate ?? new(30, 1), ContainerPrivateData = state,
  };

  internal static MediaStreamInfo Audio(int index, int channels, bool littleEndian = false, int rate = 32000) => new() {
    Index = index, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("THPA"),
    CodecId = littleEndian ? "adpcm_thp_le" : "adpcm_thp", Channels = channels, SampleRate = rate, TimeBase = new(1, rate),
  };

  /// <summary>What a THP file says beyond its streams, as the reader hands it to the writer.</summary>
  internal static byte[] State(bool isNew, byte videoType = 0, bool littleEndian = false)
    => [(byte)'T', (byte)'H', (byte)'P', 0, 0, 1, (byte)(isNew ? 0x10 : 0), 0, 0, 0, 0, videoType, (byte)(littleEndian ? 1 : 0)];

  internal static RawImage Gradient(int width, int height, int step) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        pixels[at] = (byte)(40 + 160 * x / width);
        pixels[at + 1] = (byte)(40 + 160 * y / height);
        pixels[at + 2] = (byte)(128 + 60 * Math.Sin((x + y + step * 3) / 19.0));
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  internal static List<CodedPacket> Pictures(int width, int height, int count) {
    var encoder = ThpVideoEncoder.Create(Video(width, height));
    return Enumerable.Range(0, count).Select(i => {
      encoder.TryEncode(Gradient(width, height, i), i, out var packet);
      return packet;
    }).ToList();
  }

  /// <summary>A block whose 16-bit header fields and samples the caller states; eight bytes hold fourteen samples.</summary>
  internal static byte[] Block(int samples, short[] coefficients, (short Last, short BeforeLast)[] history, byte[][] channels, bool littleEndian = false) {
    var block = new byte[80 + channels.Sum(static c => c.Length)];
    Number(0, 4, channels[0].Length);
    Number(4, 4, samples);
    for (var c = 0; c < channels.Length; ++c) {
      for (var i = 0; i < coefficients.Length; ++i)
        Number(8 + 32 * c + 2 * i, 2, coefficients[i]);
      Number(72 + 4 * c, 2, history[c].Last);
      Number(74 + 4 * c, 2, history[c].BeforeLast);
      channels[c].CopyTo(block, 80 + c * channels[0].Length);
    }
    return block;

    void Number(int at, int size, int value) {
      for (var i = 0; i < size; ++i)
        block[at + (littleEndian ? i : size - 1 - i)] = (byte)(value >> (8 * i));
    }
  }

  /// <summary>A block of noise, the same for a seed.</summary>
  internal static byte[] Noise(int seed, int channels, int frames, bool littleEndian = false) {
    var random = new Random(seed);
    var data = Enumerable.Range(0, channels).Select(_ => {
      var bytes = new byte[frames * 8];
      random.NextBytes(bytes);
      for (var i = 0; i < bytes.Length; i += 8)
        bytes[i] = (byte)(random.Next(8) << 4 | random.Next(8));
      return bytes;
    }).ToArray();
    return Block(frames * 14, [.. Enumerable.Range(0, 8).SelectMany(static i => new[] { (short)(i * 400), (short)(i * -150) })],
      [.. Enumerable.Range(0, channels).Select(static c => ((short)(100 + c), (short)-50))], data, littleEndian);
  }
}
