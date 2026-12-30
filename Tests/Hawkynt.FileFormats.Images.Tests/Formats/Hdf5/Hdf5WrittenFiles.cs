using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Hdf5.Tests;

/// <summary>Files this package writes. Each is committed as a fixture, and libhdf5 and GDAL have read it.</summary>
internal static class Hdf5WrittenFiles {

  internal const string Wgs84 = """GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]""";

  internal static RawImage Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample, params (string Name, string Text)[] texts) => new() {
    Width = width, Height = height, Format = format,
    PixelData = [.. Enumerable.Range(0, width * height * bytesPerPixel).Select(sample)],
    Metadata = new() { TextEntries = [.. texts.Select(static t => new TextMetadataEntry("HDF5." + t.Name, t.Text))] },
  };

  internal static RawImage Indexed(int width, int height, byte[]? opacity = null) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8,
    PixelData = [.. Enumerable.Range(0, width * height).Select(static i => (byte)(i % 5))],
    Palette = [10, 20, 30, 0, 0, 255, 255, 0, 0, 1, 2, 3, 250, 251, 252], PaletteCount = 5, AlphaTable = opacity,
  };

  internal static RawImage Fractions(int width, int height, PixelFormat format, int channels, Func<int, float> sample) {
    var result = Picture(width, height, format, channels * 4, static _ => 0);
    for (var i = 0; i < width * height * channels; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(result.PixelData.AsSpan(i * 4), sample(i));

    return result;
  }

  internal static byte Mixed(int i) => (byte)(i * 73 + 5);

  internal static readonly Dictionary<string, Func<RawImage>> Pictures = new() {
    ["written-gray8.h5"] = static () => Picture(13, 9, PixelFormat.Gray8, 1, Mixed),
    ["written-gray16.h5"] = static () => Picture(7, 5, PixelFormat.Gray16, 2, Mixed),
    ["written-gray8-gaps.h5"] = static () => Picture(5, 4, PixelFormat.GrayAlpha16, 2, static i => (i & 1) == 0 ? i % 6 == 0 ? (byte)0 : (byte)(i * 6) : i % 6 == 1 ? (byte)0 : (byte)255),
    ["written-gray-alpha.h5"] = static () => Picture(5, 4, PixelFormat.GrayAlpha16, 2, Mixed),
    ["written-gray-alpha32.h5"] = static () => Picture(5, 4, PixelFormat.GrayAlpha32, 4, Mixed),
    ["written-rgb24.h5"] = static () => Picture(7, 5, PixelFormat.Rgb24, 3, Mixed),
    ["written-rgb48.h5"] = static () => Picture(3, 4, PixelFormat.Rgb48, 6, Mixed),
    ["written-rgba32.h5"] = static () => Picture(7, 5, PixelFormat.Rgba32, 4, Mixed),
    ["written-rgba64.h5"] = static () => Picture(3, 2, PixelFormat.Rgba64, 8, Mixed),
    ["written-indexed.h5"] = static () => Indexed(7, 3),
    ["written-indexed-gap.h5"] = static () => Indexed(7, 3, [255, 255, 0, 255, 255]),
    ["written-1x1.h5"] = static () => Picture(1, 1, PixelFormat.Gray8, 1, static _ => 77),
    ["written-placed.h5"] = static () => Picture(4, 3, PixelFormat.Gray8, 1, Mixed, ("Variable", "/maps/of some/Höhe"), ("GeoTransform", "-80 0.25 0 43 0 -0.5"), ("spatial_ref", Wgs84), ("units", "K")),
  };

  private static Hdf5Dataset _Row(Hdf5DataType type, params double[] values) => new() { Type = type, Dimensions = [values.Length], Data = Hdf5Numbers.ToBytes(type, values) };

  internal static readonly Dictionary<string, Func<Hdf5File>> Files = new() {
    // Fractions, which a picture only gets back spread over sixteen bits.
    ["written-float32.h5"] = static () => Hdf5File.FromRawImage(Fractions(6, 5, PixelFormat.GrayF32, 1, static i => i * 1.25f - 7)),
    ["written-rgb-float32.h5"] = static () => Hdf5File.FromRawImage(Fractions(4, 3, PixelFormat.RgbaF32, 4, static i => i / 47f)),

    // Everything that is not a picture: types, kinds of links, attributes, a dataset that can grow, and a user block.
    ["written-tree.h5"] = static () => {
      var row = _Row(Hdf5DataType.Integer(2, true), -1, 0, 32767);
      var growing = new Hdf5Dataset {
        Type = Hdf5DataType.Float(8), Dimensions = [70, 1], MaximumDimensions = [-1, 1], ChunkDimensions = [1, 1],
        Data = Hdf5Numbers.ToBytes(Hdf5DataType.Float(8), [.. Enumerable.Range(0, 70).Select(static i => i / 4d)]),
        FillValue = BitConverter.GetBytes(-9d), Attributes = [Hdf5Attribute.Of("wide", Hdf5DataType.Integer(8, false), [1, 2, 3])],
      };
      var inner = new Hdf5Group { Links = [new("zeta", row), new("alpha", growing), new("again", row)], Attributes = [Hdf5Attribute.Of("title", "Größen"), Hdf5Attribute.Of("points", growing)] };
      return new() {
        UserBlock = [.. Enumerable.Range(0, 512).Select(static i => (byte)i)],
        Root = new() {
          Links = [
            new("inner", inner), new("none", new Hdf5Dataset { Type = Hdf5DataType.Integer(4, true), Dimensions = null }),
            new("empty", new Hdf5Dataset { Type = Hdf5DataType.Integer(1, false), Dimensions = [0, 3], MaximumDimensions = [-1, 3] }),
            new("single", _Row(Hdf5DataType.Float(4), 2.5)), new("soft", null, "/inner/zeta"), new("outside", null, "/x", "other.h5"),
          ],
        },
      };
    },
  };

  internal static IEnumerable<string> Names => Pictures.Keys.Concat(Files.Keys);

  internal static Hdf5File Make(string name) => Files.TryGetValue(name, out var file) ? file() : Hdf5File.FromRawImage(Pictures[name]());
}
