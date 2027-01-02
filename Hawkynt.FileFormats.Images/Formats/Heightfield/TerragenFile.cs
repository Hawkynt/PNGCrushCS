using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.DatumShiftGrid;

namespace FileFormat.Heightfield;

/// <summary>A terrain of Planetside Terragen (.ter): heights in steps of sixteen bits.</summary>
/// <remarks>Built from Planetside's format description, its library <c>tgter</c> (MIT) and GDAL's <c>terragendataset.cpp</c> (MIT); see <c>SPEC.md</c> beside this file.</remarks>
[VerifiedBy(ConformanceOracle.Gdal)]
[FormatMagicBytes([0x54, 0x45, 0x52, 0x52, 0x41, 0x47, 0x45, 0x4E, 0x54, 0x45, 0x52, 0x52, 0x41, 0x49, 0x4E, 0x20])]
public sealed class TerragenFile :
    IImageFormatReader<TerragenFile>, IImageToRawImage<TerragenFile>,
    IImageFromRawImage<TerragenFile>, IImageFormatWriter<TerragenFile>,
    IImageInfoReader<TerragenFile> {

  private const string _PREFIX = "Terragen.";

  /// <summary>A step of the elevations is the height scale divided by this.</summary>
  private const double _STEPS = 65536;

  /// <summary>With this height scale four steps are one terrain unit, by which grey samples are stored as they are.</summary>
  private const short _SAMPLE_HEIGHT_SCALE = 16384;

  /// <summary>Lifts the elevation -32768 to height 0 under the height scale of samples.</summary>
  private const short _DEEP_BASE_HEIGHT = 8192;

  /// <summary>Grey samples to a terrain unit, and so the metres that make a sample one metre high.</summary>
  private const int _SAMPLES_PER_UNIT = 4;

  private static ReadOnlySpan<byte> _Magic => "TERRAGENTERRAIN "u8;

  static string IImageFormatMetadata<TerragenFile>.PrimaryExtension => ".ter";
  static string[] IImageFormatMetadata<TerragenFile>.FileExtensions => [".ter"];
  static TerragenFile IImageFormatReader<TerragenFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<TerragenFile>.ToBytes(TerragenFile file) => ToBytes(file);

  /// <summary>Points from west to east.</summary>
  public int Width { get; init; }

  /// <summary>Points from south to north.</summary>
  public int Height { get; init; }

  /// <summary>Metres in a terrain unit, which is also the distance of two points, from west to east.</summary>
  public float ScaleX { get; init; } = 30;

  /// <summary>Metres in a terrain unit from south to north.</summary>
  public float ScaleY { get; init; } = 30;

  /// <summary>Metres in a terrain unit of height.</summary>
  public float ScaleZ { get; init; } = 30;

  /// <summary>The radius of the planet in kilometres.</summary>
  public float PlanetRadius { get; init; } = 6370;

  /// <summary>0 for a flat terrain, 1 for one draped over the planet.</summary>
  public uint CurveMode { get; init; }

  /// <summary>The height in terrain units that 65536 steps make.</summary>
  public short HeightScale { get; init; } = 1;

  /// <summary>The height in terrain units of elevation 0.</summary>
  public short BaseHeight { get; init; }

  /// <summary>The elevations as the file holds them, northern row first, from west to east.</summary>
  public short[] Elevations { get; init; } = [];

  /// <summary>The heights in metres, northern row first.</summary>
  public double[] GetHeights() => this._Heights(this.ScaleZ);

  private double[] _Heights(double unit) => Array.ConvertAll(this.Elevations, e => (this.BaseHeight + e * (this.HeightScale / _STEPS)) * unit);

  /// <summary>Reads a terrain from bytes.</summary>
  public static TerragenFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads a terrain from bytes.</summary>
  public static TerragenFile FromSpan(ReadOnlySpan<byte> data) => _Read(data, false);

  /// <summary>Reads the size and depth; from the start of a file the depth is what the elevations so far need.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var terrain = _Read(header, true);
      return DatumShiftPicture.Describe(terrain.Width, terrain.Height, terrain._Heights(_SAMPLES_PER_UNIT), 1, DatumShiftPicture.WholeSteps, terrain._IsDeep);
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static TerragenFile _Read(ReadOnlySpan<byte> data, bool allowPartial) {
    if (!data.StartsWith(_Magic))
      throw new InvalidDataException("Not a Terragen terrain: it does not open with TERRAGENTERRAIN.");

    int? size = null, width = null, height = null;
    float scaleX = 30, scaleY = 30, scaleZ = 30, radius = 6370;
    var mode = 0u;

    // Chunks state no length, so one that is not known is passed over four bytes at a time, the unit all are aligned to.
    for (var at = _Magic.Length; data.Length - at >= 8; at += 4) {
      var marker = data.Slice(at, 4);
      var body = data[(at + 4)..];
      if (marker.SequenceEqual("SIZE"u8)) {
        size = BinaryPrimitives.ReadUInt16LittleEndian(body) + 1;
        at += 4;
      } else if (marker.SequenceEqual("XPTS"u8)) {
        width = BinaryPrimitives.ReadUInt16LittleEndian(body);
        at += 4;
      } else if (marker.SequenceEqual("YPTS"u8)) {
        height = BinaryPrimitives.ReadUInt16LittleEndian(body);
        at += 4;
      } else if (marker.SequenceEqual("CRAD"u8)) {
        radius = BinaryPrimitives.ReadSingleLittleEndian(body);
        at += 4;
      } else if (marker.SequenceEqual("CRVM"u8)) {
        mode = BinaryPrimitives.ReadUInt32LittleEndian(body);
        at += 4;
      } else if (marker.SequenceEqual("SCAL"u8)) {
        if (body.Length < 12)
          break;

        scaleX = BinaryPrimitives.ReadSingleLittleEndian(body);
        scaleY = BinaryPrimitives.ReadSingleLittleEndian(body[4..]);
        scaleZ = BinaryPrimitives.ReadSingleLittleEndian(body[8..]);
        at += 12;
      } else if (marker.SequenceEqual("ALTW"u8)) {
        if (size == null)
          throw new InvalidDataException("The Terragen terrain states no size before its elevations.");

        return new() {
          Width = width ?? size.Value, Height = height ?? size.Value, ScaleX = scaleX, ScaleY = scaleY, ScaleZ = scaleZ, PlanetRadius = radius, CurveMode = mode,
          HeightScale = BinaryPrimitives.ReadInt16LittleEndian(body), BaseHeight = BinaryPrimitives.ReadInt16LittleEndian(body[2..]),
          Elevations = _Elevations(body[4..], width ?? size.Value, height ?? size.Value, allowPartial),
        };
      }
    }

    throw new InvalidDataException("The Terragen terrain ends before its elevations.");
  }

  /// <summary>Takes the elevations, which a file has from the southern row on; the start of a file is only looked through for its range.</summary>
  private static short[] _Elevations(ReadOnlySpan<byte> cells, int width, int height, bool allowPartial) {
    var count = (long)width * height;
    if (count == 0)
      throw new InvalidDataException($"The Terragen terrain states {width}x{height} points.");

    var isWhole = cells.Length / sizeof(short) >= count;
    if (!isWhole && !allowPartial)
      throw new InvalidDataException($"The Terragen terrain states {width}x{height} points, more than the {cells.Length} bytes of elevations hold.");

    var elevations = new short[isWhole ? (int)count : cells.Length / sizeof(short)];
    for (var i = 0; i < elevations.Length; ++i)
      elevations[isWhole ? (height - 1 - i / width) * width + i % width : i] = BinaryPrimitives.ReadInt16LittleEndian(cells[(i * sizeof(short))..]);

    return elevations;
  }

  /// <summary>Writes a terrain with every chunk the format has.</summary>
  public static byte[] ToBytes(TerragenFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    using var stream = new MemoryStream(checked(96 + file.Elevations.Length * sizeof(short)));
    Span<byte> four = stackalloc byte[4];
    stream.Write(_Magic);

    void Number(ReadOnlySpan<byte> marker, uint value, Span<byte> buffer) {
      stream.Write(marker);
      BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
      stream.Write(buffer);
    }

    Number("SIZE"u8, (uint)Math.Min(file.Width, file.Height) - 1, four);
    Number("XPTS"u8, (uint)file.Width, four);
    Number("YPTS"u8, (uint)file.Height, four);
    Number("SCAL"u8, BitConverter.SingleToUInt32Bits(file.ScaleX), four);
    Number([], BitConverter.SingleToUInt32Bits(file.ScaleY), four);
    Number([], BitConverter.SingleToUInt32Bits(file.ScaleZ), four);
    Number("CRAD"u8, BitConverter.SingleToUInt32Bits(file.PlanetRadius), four);
    Number("CRVM"u8, file.CurveMode, four);
    Number("ALTW"u8, (ushort)file.HeightScale | (uint)(ushort)file.BaseHeight << 16, four);

    var row = new byte[file.Width * sizeof(short)];
    for (var y = file.Height - 1; y >= 0; --y) {
      for (var x = 0; x < file.Width; ++x)
        BinaryPrimitives.WriteInt16LittleEndian(row.AsSpan(x * sizeof(short)), file.Elevations[y * file.Width + x]);

      stream.Write(row);
    }

    if (file.Elevations.Length % 2 != 0)
      stream.Write("\0\0"u8);

    stream.Write("EOF "u8);
    return stream.ToArray();
  }

  private static void _CheckSize(TerragenFile file) {
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException($"A Terragen terrain has 1 to 65535 points to a side, not {file.Width}x{file.Height}.", nameof(file));
    if ((long)file.Width * file.Height != file.Elevations.Length)
      throw new ArgumentException($"The terrain holds {file.Elevations.Length} elevations for {file.Width}x{file.Height} points.", nameof(file));
  }

  /// <summary>Whether the elevations are grey samples of sixteen bits, however dark they are.</summary>
  private bool _IsDeep => this is { HeightScale: _SAMPLE_HEIGHT_SCALE, BaseHeight: _DEEP_BASE_HEIGHT };

  /// <summary>Draws the terrain in grey, north up.</summary>
  public static RawImage ToRawImage(TerragenFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _CheckSize(file);
    var entries = new List<(string, string)>();
    foreach (var (name, number) in new[] {
      (nameof(ScaleX), file.ScaleX), (nameof(ScaleY), file.ScaleY), (nameof(ScaleZ), file.ScaleZ), (nameof(PlanetRadius), file.PlanetRadius), (nameof(CurveMode), (double)file.CurveMode),
    })
      if (double.IsFinite(number))
        entries.Add((_PREFIX + name, DatumShiftPicture.Text(number)));

    return DatumShiftPicture.Draw(file.Width, file.Height, file._Heights(_SAMPLES_PER_UNIT), entries, DatumShiftPicture.WholeSteps, file._IsDeep);
  }

  /// <summary>Makes a terrain from a picture's grey samples, each a quarter of a terrain unit high; transparent points become height 0.</summary>
  public static TerragenFile FromRawImage(RawImage image) {
    var samples = DatumShiftPicture.Take(image, DatumShiftPicture.WholeSteps);
    var entries = DatumShiftPicture.Entries(image, _PREFIX);
    float Single(string name, float other) => DatumShiftPicture.Number(entries, name) is { } number && float.IsFinite((float)number) ? (float)number : other;

    var isDeep = DatumShiftPicture.IsDeep(image);
    return new() {
      Width = image.Width, Height = image.Height,
      ScaleX = Single(nameof(ScaleX), _SAMPLES_PER_UNIT), ScaleY = Single(nameof(ScaleY), _SAMPLES_PER_UNIT), ScaleZ = Single(nameof(ScaleZ), _SAMPLES_PER_UNIT),
      PlanetRadius = Single(nameof(PlanetRadius), 6370),
      CurveMode = DatumShiftPicture.Number(entries, nameof(CurveMode)) is >= 0 and <= uint.MaxValue and var mode ? (uint)mode : 0,
      HeightScale = _SAMPLE_HEIGHT_SCALE, BaseHeight = isDeep ? _DEEP_BASE_HEIGHT : (short)0,
      Elevations = Array.ConvertAll(samples, s => (short)((double.IsNaN(s) ? 0 : (int)s) + (isDeep ? short.MinValue : 0))),
    };
  }
}
