using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.MotionWavelets;

/// <summary>Configuration and implicit band geometry shared by the reader and intra writer.</summary>
internal sealed class MotionWaveletsLayout {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MWV1");

  internal readonly record struct Size(int Width, int Height);
  internal readonly record struct Band(int Plane, int X, int Y, int Width, int Height, int Scale);
  internal sealed record PlaneLayout(Size[] Sizes);

  internal int Version { get; }
  internal Yuv420Packing Packing { get; }
  internal PlaneLayout[] Planes { get; }
  internal Band[] Bands { get; }

  internal static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  internal static MotionWaveletsLayout Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream does not identify MWV1 video.");

    var extra = stream.CodecPrivateData.Span;
    // AVI supplies the complete BITMAPINFOHEADER before the codec's own length-prefixed data.
    if (extra.Length >= 40 && BinaryPrimitives.ReadUInt32LittleEndian(extra) >= 40
      && BinaryPrimitives.ReadUInt32LittleEndian(extra) <= (uint)extra.Length
      && extra.Slice(16, 4).SequenceEqual("MWV1"u8))
      extra = extra[40..];

    if (extra.Length < 64 || _U32(extra) != (uint)extra.Length)
      throw new InvalidDataException("MWV1 configuration is truncated or its length disagrees with the data.");
    var version = _U32(extra[8..]);
    if (version is < 3 or > 5)
      throw new NotSupportedException($"MWV1 version {version} is not implemented.");
    if (_U32(extra[4..]) != 7)
      throw new NotSupportedException("MWV1 configuration marker other than 7 is not implemented.");
    if (_U32(extra[48..]) != 0)
      throw new NotSupportedException($"MWV1 configuration flags 0x{_U32(extra[48..]):X8} are not implemented.");
    var source = extra.Slice(24, 4);
    if (_U32(source) != 0 && !source.SequenceEqual("I420"u8) && !source.SequenceEqual("024I"u8))
      throw new NotSupportedException("MWV1 source layout is neither RGB nor I420.");

    var width = _U32(extra[12..]);
    var height = _U32(extra[16..]);
    if (width == 0 || height == 0 || width != stream.Width || height != stream.Height)
      throw new InvalidDataException("MWV1 configuration dimensions disagree with the video stream.");
    if (width > 4096 || height > 4096)
      throw new NotSupportedException("MWV1 dimensions exceed the decoder's 4096-pixel safety limit.");

    var packing = Yuv420Packing.For(stream, Yuv420Order.PlanarCbCr, "MWV1");
    var layouts = new PlaneLayout[3];
    for (var plane = 0; plane < layouts.Length; ++plane) {
      var vertical = BinaryPrimitives.ReadUInt16BigEndian(extra[(52 + 4 * plane)..]);
      var horizontal = BinaryPrimitives.ReadUInt16BigEndian(extra[(54 + 4 * plane)..]);
      if (vertical != horizontal || vertical is 0 or >= 8)
        throw new NotSupportedException("MWV1 asymmetric, zero or eight-plus transform depths are not implemented.");

      var divisor = plane == 0 ? 1 : 2;
      var sizes = new Size[vertical + 1];
      sizes[0] = new(stream.Width / divisor, stream.Height / divisor);
      for (var level = 1; level < sizes.Length; ++level) {
        var current = sizes[level - 1];
        if (current.Width < 3 || current.Height < 3)
          throw new NotSupportedException("MWV1 synthesis lengths below three are not implemented.");
        sizes[level] = new((current.Width + 1) / 2, (current.Height + 1) / 2);
      }
      layouts[plane] = new(sizes);
    }

    return new((int)version, packing, layouts);
  }

  private MotionWaveletsLayout(int version, Yuv420Packing packing, PlaneLayout[] planes) {
    this.Version = version;
    this.Packing = packing;
    this.Planes = planes;

    var bands = new List<Band>();
    for (var plane = 0; plane < planes.Length; ++plane) {
      var low = planes[plane].Sizes[^1];
      bands.Add(new(plane, 0, 0, low.Width, low.Height, 0));
    }
    for (var scale = 0; scale < 7; ++scale)
      for (var orientation = 1; orientation <= 3; ++orientation)
        for (var plane = 0; plane < planes.Length; ++plane) {
          var sizes = planes[plane].Sizes;
          var level = sizes.Length - 2 - scale;
          if (level < 0)
            continue;
          var full = sizes[level];
          var low = sizes[level + 1];
          var x = (orientation & 1) != 0 ? low.Width : 0;
          var y = (orientation & 2) != 0 ? low.Height : 0;
          bands.Add(new(plane, x, y, x == 0 ? low.Width : full.Width - low.Width,
            y == 0 ? low.Height : full.Height - low.Height, scale));
        }

    this.Bands = bands.ToArray();
  }

  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
}
