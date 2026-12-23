using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Fuif.Codec;

namespace FileFormat.Fuif;

/// <summary>Reads FUIF and FUAF files.</summary>
public static class FuifReader {

  public static FuifFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("FUIF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static FuifFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static FuifFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static FuifFile FromSpan(ReadOnlySpan<byte> data) {
    FuifHeader header;
    FuifImage image;
    string[] transforms;
    try {
      (header, image, transforms) = FuifDecoder.Decode(data.ToArray());
    } catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException) {
      throw new InvalidDataException("FUIF data is corrupt.", ex);
    }

    var colorModel = header.ColorModel >> 4 & 3;
    var real = header.Channels;
    var w = header.Width;
    var h = header.Height / header.Frames;
    if (image.Channels.Count < real)
      throw new InvalidDataException("FUIF transforms left fewer channels than the picture has.");

    foreach (var ch in image.Channels[..real])
      if (ch.Width < w || ch.Height < h || ch.Data.Length < ch.Width * ch.Height)
        throw new InvalidDataException("FUIF channel does not cover the picture.");

    // CMYK(+alpha) becomes RGB(A); otherwise grey, grey+alpha, RGB, RGBA (extra channels dropped).
    int Sample(int c, int x, int y) => image.Channels[c].Data[y * image.Channels[c].Width + x];
    var max = (1 << header.BitDepth) - 1;
    var cmyk = colorModel == 1 && real >= 4;
    var channels = cmyk ? real >= 5 ? 4 : 3 : Math.Min(real, 4);
    var deep = header.BitDepth > 8;
    var bytes = deep ? 2 : 1;
    var pixels = new byte[(long)w * h * channels * bytes];
    var o = 0;
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x)
        for (var c = 0; c < channels; ++c) {
          int v;
          if (cmyk) {
            var k = Sample(3, x, y);
            v = c < 3 ? (max - Sample(c, x, y)) * (max - k) / max : Sample(4, x, y);
          } else
            v = Sample(c, x, y);

          if (deep) {
            pixels[o++] = (byte)(v >> 8);
            pixels[o++] = (byte)v;
          } else
            pixels[o++] = (byte)v;
        }

    return new() {
      Width = w,
      Height = h,
      Channels = channels,
      BitDepth = header.BitDepth,
      FrameCount = header.Frames,
      Transforms = transforms,
      PixelData = pixels,
    };
  }
}
