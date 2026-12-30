using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Hdf5;
using FileFormat.NetCdf;

namespace FileFormat.Minc;

/// <summary>Writes MINC volumes.</summary>
public static class MincWriter {

  private const string _VERSION_1 = "MINC Version    1.0";
  private const string _VERSION_2 = "MINC Version    2.0";
  private const string _GROUP = "group________";
  private const string _DIMENSION = "dimension____";
  private const string _ATTRIBUTE = "var_attribute";

  /// <summary>Writes a file with everything that was in it when it was read.</summary>
  public static byte[] ToBytes(MincFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var data = file.NetCdf is { } classic ? NetCdfWriter.ToBytes(classic) : Hdf5Writer.ToBytes(file.Hdf5!);
    if (!file.IsCompressed)
      return data;

    using var result = new MemoryStream();
    using (var gzip = new GZipStream(result, CompressionLevel.Optimal, true))
      gzip.Write(data);

    return result.ToArray();
  }

  /// <summary>A volume to be written: whole numbers over all of their type, or fractions.</summary>
  /// <param name="Dimensions">The dimensions, the last varying fastest.</param>
  /// <param name="Type"><see cref="NetCdfType.Byte"/> and <see cref="NetCdfType.Short"/> without a sign, <see cref="NetCdfType.Int"/> with one, or <see cref="NetCdfType.Float"/>.</param>
  /// <param name="Values">The stored numbers.</param>
  /// <param name="ValidRange">The numbers that count.</param>
  /// <param name="RealRange">What the ends of the valid range stand for.</param>
  internal sealed record Volume(IReadOnlyList<MincDimension> Dimensions, NetCdfType Type, double[] Values, (double Lowest, double Highest) ValidRange, (double Lowest, double Highest) RealRange);

  private static string _CommentOn(string name) => name switch {
    MincDimension.X => "X increases from patient left to right",
    MincDimension.Y => "Y increases from patient posterior to anterior",
    _ => "Z increases from patient inferior to superior",
  };

  private static (string Name, string Text)[] _Standard(string kind, string version) => [("varid", MincReader.StandardVariable), ("vartype", kind), ("version", version)];

  private static (string Name, string Text)[] _TextsOf(MincDimension dimension, string version) => [
    .. _Standard(_DIMENSION, version), ("comments", _CommentOn(dimension.Name)), ("spacing", "regular__"), ("alignment", "centre"), ("units", dimension.Units ?? "mm"),
  ];

  /// <summary>Lays a volume out as MINC 1. The parts of a vector have a dimension but no variable, as libminc has it.</summary>
  internal static NetCdfFile ToNetCdf(Volume volume) {
    static NetCdfAttribute[] Texts((string Name, string Text)[] texts) => [.. texts.Select(static t => NetCdfAttribute.Of(t.Name, t.Text))];

    var variables = new List<NetCdfVariable>();
    foreach (var dimension in volume.Dimensions.Where(static d => d.WorldAxis >= 0))
      variables.Add(new() {
        Name = dimension.Name, Type = NetCdfType.Int, Data = new byte[4],
        Attributes = [
          .. Texts(_TextsOf(dimension, _VERSION_1)), NetCdfAttribute.Of("step", NetCdfType.Double, dimension.Step), NetCdfAttribute.Of("start", NetCdfType.Double, dimension.Start),
          NetCdfAttribute.Of("direction_cosines", NetCdfType.Double, [.. dimension.DirectionCosines]),
        ],
      });

    foreach (var (name, value) in new[] { (MincReader.ImageMax, volume.RealRange.Highest), (MincReader.ImageMin, volume.RealRange.Lowest) })
      variables.Add(new() { Name = name, Type = NetCdfType.Double, Data = NetCdfNumbers.ToBytes(NetCdfType.Double, [value]), Attributes = Texts(_Standard(_ATTRIBUTE, _VERSION_1)) });

    NetCdfAttribute[] sign = volume.Type == NetCdfType.Float ? [] : [NetCdfAttribute.Of("signtype", volume.Type == NetCdfType.Int ? "signed__" : MincReader.Unsigned)];
    variables.Add(new() {
      Name = MincReader.Image, Type = volume.Type, DimensionIds = [.. Enumerable.Range(0, volume.Dimensions.Count)], Data = NetCdfNumbers.ToBytes(volume.Type, volume.Values),
      Attributes = [
        .. Texts(_Standard(_GROUP, _VERSION_1)), NetCdfAttribute.Of("complete", "true_"), .. sign,
        NetCdfAttribute.Of("valid_range", NetCdfType.Double, volume.ValidRange.Lowest, volume.ValidRange.Highest),
      ],
    });

    return new() { Dimensions = [.. volume.Dimensions.Select(static d => new NetCdfDimension(d.Name, d.Length))], Variables = variables };
  }

  /// <summary>Lays a volume out as MINC 2, the voxels in chunks under Deflate unless there are few.</summary>
  internal static Hdf5File ToHdf5(Volume volume) {
    const int fewBytes = 4096;
    const int bytesPerChunk = 1 << 20;
    static Hdf5Attribute[] Texts((string Name, string Text)[] texts) => [.. texts.Select(static t => Hdf5Attribute.Of(t.Name, t.Text))];

    var real = Hdf5DataType.Float(8);
    var word = Hdf5DataType.Integer(4, true);
    Hdf5Attribute Length(MincDimension dimension) => Hdf5Attribute.Of("length", Hdf5DataType.Integer(4, false), dimension.Length);
    var dimensions = volume.Dimensions.Select(d => new Hdf5Link(d.Name, new Hdf5Dataset {
      Type = word, Data = new byte[4],
      Attributes = d.WorldAxis < 0 ? [Length(d)] : [
        .. Texts(_TextsOf(d, _VERSION_2)), Length(d), Hdf5Attribute.Of("step", real, d.Step), Hdf5Attribute.Of("start", real, d.Start),
        Hdf5Attribute.Of("direction_cosines", real, [.. d.DirectionCosines]),
      ],
    }));

    var type = volume.Type switch {
      NetCdfType.Byte => Hdf5DataType.Integer(1, false),
      NetCdfType.Short => Hdf5DataType.Integer(2, false),
      NetCdfType.Int => word,
      _ => Hdf5DataType.Float(4),
    };
    var data = Hdf5Numbers.ToBytes(type, volume.Values);
    long[] lengths = [.. volume.Dimensions.Select(static d => (long)d.Length)];
    long[]? chunk = data.Length < fewBytes ? null : [.. lengths];
    if (chunk != null)
      chunk[1] = Math.Clamp(bytesPerChunk / (data.Length / lengths[1]), 1, lengths[1]);

    var image = new Hdf5Dataset {
      Type = type, Dimensions = lengths, Data = data, ChunkDimensions = chunk,
      Filters = chunk == null ? [] : [.. type.Size > 1 ? [new Hdf5Filter(Hdf5Filter.Shuffle, "", [(uint)type.Size])] : Array.Empty<Hdf5Filter>(), new(Hdf5Filter.Deflate, "", [6])],
      Attributes = [
        .. Texts(_Standard(_GROUP, _VERSION_2)), Hdf5Attribute.Of("dimorder", string.Join(',', volume.Dimensions.Select(static d => d.Name))), Hdf5Attribute.Of("complete", "true_"),
        Hdf5Attribute.Of("valid_range", real, [volume.ValidRange.Lowest, volume.ValidRange.Highest]),
      ],
    };
    Hdf5Dataset Limit(double value) {
      var bytes = new byte[8];
      BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
      return new() { Type = real, Data = bytes, Attributes = Texts(_Standard(_ATTRIBUTE, _VERSION_2)) };
    }

    static Hdf5Group Group(params Hdf5Link[] links) => new() { Links = links };
    var root = Group(new Hdf5Link(MincReader.Root, new Hdf5Group {
      Attributes = [Hdf5Attribute.Of("class", MincReader.RealClass)],
      Links = [
        new("dimensions", Group([.. dimensions])),
        new(MincReader.Image, Group(new Hdf5Link("0", Group(new(MincReader.Image, image), new(MincReader.ImageMax, Limit(volume.RealRange.Highest)), new(MincReader.ImageMin, Limit(volume.RealRange.Lowest)))))),
        new("info", new Hdf5Group()),
      ],
    }));
    Hdf5Reader.NameAll(root);
    return new() { Root = root };
  }
}
