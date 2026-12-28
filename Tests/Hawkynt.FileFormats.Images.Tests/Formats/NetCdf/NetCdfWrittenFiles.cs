using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.NetCdf.Tests;

/// <summary>Files this package writes. Each is committed as a fixture, and GDAL and the netCDF library have read it.</summary>
internal static class NetCdfWrittenFiles {

  internal const string Wgs84 = """GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]""";

  internal static RawImage Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample, params (string Name, string Text)[] texts) => new() {
    Width = width, Height = height, Format = format,
    PixelData = [.. Enumerable.Range(0, width * height * bytesPerPixel).Select(sample)],
    Metadata = new() { TextEntries = [.. texts.Select(static t => new TextMetadataEntry("netCDF." + t.Name, t.Text))] },
  };

  internal static RawImage Words(int width, int height, PixelFormat format, params ushort[] words) => new() {
    Width = width, Height = height, Format = format,
    PixelData = [.. words.SelectMany(static w => new[] { (byte)(w >> 8), (byte)w })],
  };

  private static byte _Mixed(int i) => (byte)(i * 73 + 5);

  internal static readonly Dictionary<string, Func<RawImage>> Pictures = new() {
    ["written-gray8.nc"] = static () => Picture(13, 9, PixelFormat.Gray8, 1, _Mixed),
    ["written-gray16.nc"] = static () => Picture(7, 5, PixelFormat.Gray16, 2, _Mixed),
    // 32769 is what a short nobody wrote looks like without its sign, and here it is a sample.
    ["written-gray16-fill.nc"] = static () => Words(3, 2, PixelFormat.Gray16, 0, 32769, 65535, 1, 2, 32768),
    ["written-gray8-gaps.nc"] = static () => Picture(5, 4, PixelFormat.GrayAlpha16, 2, static i => (i & 1) == 0 ? i % 6 == 0 ? (byte)0 : (byte)(i * 6) : i % 6 == 1 ? (byte)0 : (byte)255),
    ["written-gray16-gaps.nc"] = static () => Words(2, 2, PixelFormat.GrayAlpha32, 0, 0, 65535, 65535, 32769, 65535, 1, 65535),
    ["written-gray-alpha.nc"] = static () => Picture(5, 4, PixelFormat.GrayAlpha16, 2, _Mixed),
    ["written-rgb24.nc"] = static () => Picture(7, 5, PixelFormat.Rgb24, 3, _Mixed),
    ["written-rgb48.nc"] = static () => Picture(3, 4, PixelFormat.Rgb48, 6, _Mixed),
    ["written-rgba32.nc"] = static () => Picture(7, 5, PixelFormat.Rgba32, 4, _Mixed),
    ["written-rgba64.nc"] = static () => Picture(3, 2, PixelFormat.Rgba64, 8, _Mixed),
    ["written-1x1.nc"] = static () => Picture(1, 1, PixelFormat.Gray8, 1, static _ => 77),
    ["written-geographic.nc"] = static () => Picture(4, 3, PixelFormat.Gray8, 1, _Mixed, ("GeoTransform", "-80 0.25 0 43 0 -0.5"), ("spatial_ref", Wgs84), ("units", "K")),
    ["written-placed.nc"] = static () => Picture(4, 3, PixelFormat.Gray8, 1, _Mixed, ("GeoTransform", "440720 60 0 3751320 0 -60")),
    ["written-turned.nc"] = static () => Picture(4, 3, PixelFormat.Gray8, 1, _Mixed, ("GeoTransform", "100 2 0.5 200 0.25 -3"), ("spatial_ref", Wgs84)),
  };

  private static NetCdfVariable _Numbers(string name, NetCdfType type, int[] dimensions, int count, double first, double step, params NetCdfAttribute[] attributes) => new() {
    Name = name, Type = type, DimensionIds = dimensions, Attributes = attributes,
    Data = NetCdfNumbers.ToBytes(type, Enumerable.Range(0, count).Select(i => first + i * step).ToArray()),
  };

  private static NetCdfFile _Records(int version, NetCdfType[] types) => new() {
    Version = version,
    Dimensions = [new("time", 3, true), new("y", 3), new("x", 5)],
    Attributes = [NetCdfAttribute.Of("title", "Größen"), NetCdfAttribute.Of("history", "")],
    Variables = [
      .. types.Select(static t => _Numbers("v" + t, t, [0, 1, 2], 45, 1, 2, NetCdfAttribute.Of("some", t, 1, 2, 3))),
      _Numbers("still", NetCdfType.Short, [1, 2], 15, -7, 3),
      _Numbers("single", NetCdfType.Double, [], 1, 0.5, 0),
    ],
  };

  private static readonly NetCdfType[] _classic = [NetCdfType.Byte, NetCdfType.Short, NetCdfType.Int, NetCdfType.Float, NetCdfType.Double];

  internal static readonly Dictionary<string, Func<NetCdfFile>> Files = new() {
    ["written-cdf1-records.nc"] = static () => _Records(1, _classic),
    ["written-cdf2-records.nc"] = static () => _Records(2, _classic),
    ["written-cdf5-records.nc"] = static () => _Records(5, [.. Enum.GetValues<NetCdfType>().Where(static t => t != NetCdfType.Char)]),
    ["written-lone-record.nc"] = static () => _Records(1, [NetCdfType.Byte]),
    ["written-float32.nc"] = static () => {
      var picture = Picture(6, 5, PixelFormat.GrayF32, 4, static _ => 0);
      for (var i = 0; i < 30; ++i)
        BinaryPrimitives.WriteSingleLittleEndian(picture.PixelData.AsSpan(i * 4), i * 1.25f - 7);

      return NetCdfFile.FromRawImage(picture);
    },
  };

  internal static IEnumerable<string> Names => Pictures.Keys.Concat(Files.Keys);

  internal static NetCdfFile Make(string name) => Files.TryGetValue(name, out var file) ? file() : NetCdfFile.FromRawImage(Pictures[name]());
}
