using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.Procreate;

/// <summary>The profile of pictures that bring none: sRGB, IEC 61966-2-1, as a small ICC profile of version 4.</summary>
internal static class ProcreateColorProfile {

  public const string Name = "sRGB IEC61966-2.1";

  private static readonly Lazy<byte[]> _Srgb = new(_Build);

  public static byte[] Srgb => _Srgb.Value;

  private static byte[] _Build() {
    // The colours of sRGB adapted to D50 by Bradford's matrix, and the curve of the standard.
    var red = _Fixed("XYZ ", 0.436065674, 0.222488403, 0.013916016);
    var green = _Fixed("XYZ ", 0.385147095, 0.716873169, 0.097076416);
    var blue = _Fixed("XYZ ", 0.143066406, 0.060607910, 0.714096069);
    var white = _Fixed("XYZ ", 0.964202881, 1, 0.824905396);
    var adaption = _Fixed("sf32", 1.047882080, 0.022918701, -0.050201416, 0.029586792, 0.990478516, -0.017059326, -0.009231567, 0.015075684, 0.751678467);
    var curve = _Fixed("para", 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);
    byte[] withKind = [.. curve.AsSpan(0, 8), 0, 3, 0, 0, .. curve.AsSpan(8)];
    (string Name, byte[] Data)[] tags = [
      ("desc", _Text(Name)), ("cprt", _Text("No copyright, use freely")), ("wtpt", white), ("chad", adaption),
      ("rXYZ", red), ("gXYZ", green), ("bXYZ", blue), ("rTRC", withKind), ("gTRC", withKind), ("bTRC", withKind)
    ];

    using var result = new MemoryStream();
    var header = new byte[128];
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), 0x04200000);
    "mntrRGB XYZ "u8.CopyTo(header.AsSpan(12));
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(24), 2026);
    header[27] = 1;
    header[29] = 1;
    "acsp"u8.CopyTo(header.AsSpan(36));
    white.AsSpan(8).CopyTo(header.AsSpan(68));
    result.Write(header);

    var table = new byte[4 + tags.Length * 12];
    BinaryPrimitives.WriteInt32BigEndian(table, tags.Length);
    var at = header.Length + table.Length;
    for (var i = 0; i < tags.Length; ++i) {
      var entry = table.AsSpan(4 + i * 12);
      Encoding.ASCII.GetBytes(tags[i].Name).CopyTo(entry);
      // All three curves are the one.
      var isShared = i > 0 && ReferenceEquals(tags[i].Data, tags[i - 1].Data);
      if (isShared)
        at -= tags[i].Data.Length;
      BinaryPrimitives.WriteInt32BigEndian(entry[4..], at);
      BinaryPrimitives.WriteInt32BigEndian(entry[8..], tags[i].Data.Length);
      at += tags[i].Data.Length;
    }

    result.Write(table);
    for (var i = 0; i < tags.Length; ++i)
      if (i == 0 || !ReferenceEquals(tags[i].Data, tags[i - 1].Data))
        result.Write(tags[i].Data);

    var profile = result.ToArray();
    BinaryPrimitives.WriteInt32BigEndian(profile, profile.Length);
    return profile;
  }

  private static byte[] _Fixed(string kind, params double[] values) {
    var result = new byte[8 + values.Length * 4];
    Encoding.ASCII.GetBytes(kind).CopyTo(result, 0);
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(8 + i * 4), (int)Math.Round(values[i] * 65536));
    return result;
  }

  private static byte[] _Text(string text) {
    var result = new byte[28 + text.Length * 2 + 3 & ~3];
    "mluc"u8.CopyTo(result);
    result[11] = 1;
    result[15] = 12;
    "enUS"u8.CopyTo(result.AsSpan(16));
    result[23] = (byte)(text.Length * 2);
    result[27] = 28;
    Encoding.BigEndianUnicode.GetBytes(text).CopyTo(result, 28);
    return result;
  }
}
