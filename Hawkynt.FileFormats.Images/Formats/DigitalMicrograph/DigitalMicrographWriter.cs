using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.DigitalMicrograph;

/// <summary>Writes DM3 or DM4 tag files, little-endian, from a tag tree.</summary>
public static class DigitalMicrographWriter {

  /// <summary>Serialises <see cref="DigitalMicrographFile.Root"/> in the file's <see cref="DigitalMicrographFile.Version"/>.</summary>
  public static byte[] ToBytes(DigitalMicrographFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Version is not (3 or 4))
      throw new ArgumentException($"DigitalMicrograph version {file.Version} is not 3 or 4.", nameof(file));

    var dm4 = file.Version == 4;
    using var body = new MemoryStream();
    _WriteGroupBody(body, file.Root, dm4);
    body.Write(new byte[8]); // the end-of-file marker

    var headerSize = dm4 ? 16 : 12;
    var output = new byte[headerSize + body.Length];
    BinaryPrimitives.WriteInt32BigEndian(output, file.Version);
    if (dm4) {
      BinaryPrimitives.WriteInt64BigEndian(output.AsSpan(4), output.Length - 24);
      BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(12), 1);
    } else {
      BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), checked((uint)(output.Length - 16)));
      BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(8), 1);
    }

    body.ToArray().CopyTo(output, headerSize);
    return output;
  }

  /// <summary>The minimal tag tree for a list of images: <c>ImageList</c> entries with data, type, dimensions and calibrations.</summary>
  public static DigitalMicrographTag BuildTree(IReadOnlyList<DigitalMicrographImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    var list = DigitalMicrographTag.Group("ImageList");
    foreach (var image in images) {
      var bytesPerPixel = DigitalMicrographImage.BytesPerPixel(image.DataType);
      if (bytesPerPixel == 0 || image.DataType is 27 or 28)
        throw new NotSupportedException($"DigitalMicrograph image data type {DigitalMicrographImage.NameOf(image.DataType)} cannot be written.");

      var dimensions = DigitalMicrographTag.Group("Dimensions");
      foreach (var d in image.Dimensions)
        dimensions.Children.Add(DigitalMicrographTag.UInt(string.Empty, (uint)d));

      var axes = DigitalMicrographTag.Group("Dimension");
      for (var i = 0; i < image.Dimensions.Length; ++i) {
        var calibration = i < image.Calibrations.Count ? image.Calibrations[i] : new(0, 1, string.Empty);
        axes.Children.Add(_Calibration(string.Empty, calibration));
      }

      var calibrations = DigitalMicrographTag.Group("Calibrations",
        _Calibration("Brightness", image.Brightness ?? new(0, 1, string.Empty)),
        axes,
        DigitalMicrographTag.Value("DisplayCalibratedUnits", DigitalMicrographTag.Boolean, [1]));

      var imageData = DigitalMicrographTag.Group("ImageData",
        calibrations,
        DigitalMicrographTag.ArrayOf("Data", DigitalMicrographImage.ElementType(image.DataType), image.Samples),
        DigitalMicrographTag.Int("DataType", image.DataType),
        dimensions,
        DigitalMicrographTag.UInt("PixelDepth", (uint)bytesPerPixel));

      var entry = DigitalMicrographTag.Group(string.Empty, imageData, DigitalMicrographTag.Group("ImageTags"));
      if (image.Name != null)
        entry.Children.Add(DigitalMicrographTag.Text("Name", image.Name));
      list.Children.Add(entry);
    }

    return DigitalMicrographTag.Group(string.Empty, list);
  }

  private static DigitalMicrographTag _Calibration(string name, DigitalMicrographCalibration calibration)
    => DigitalMicrographTag.Group(name,
      DigitalMicrographTag.Float("Origin", (float)calibration.Origin),
      DigitalMicrographTag.Float("Scale", (float)calibration.Scale),
      DigitalMicrographTag.Text("Units", calibration.Units));

  private static void _WriteGroupBody(Stream output, DigitalMicrographTag group, bool dm4) {
    output.WriteByte(group.Sorted ? (byte)1 : (byte)0);
    output.WriteByte(group.Open ? (byte)1 : (byte)0);
    _WriteCount(output, group.Children.Count, dm4);
    Span<byte> length = stackalloc byte[2];
    foreach (var child in group.Children) {
      var name = Encoding.Latin1.GetBytes(child.Name);
      if (name.Length > ushort.MaxValue)
        throw new ArgumentException($"DigitalMicrograph tag name '{child.Name}' is too long.");

      output.WriteByte(child.IsGroup ? (byte)0x14 : (byte)0x15);
      BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)name.Length);
      output.Write(length);
      output.Write(name);

      using var content = new MemoryStream();
      if (child.IsGroup)
        _WriteGroupBody(content, child, dm4);
      else
        _WriteValue(content, child, dm4);

      if (dm4)
        _WriteCount(output, content.Length, true);
      content.Position = 0;
      content.CopyTo(output);
    }
  }

  private static void _WriteValue(Stream output, DigitalMicrographTag tag, bool dm4) {
    var (fields, count) = DigitalMicrographTag.Layout(tag.Info);
    long elementSize = 0;
    foreach (var field in fields)
      elementSize += DigitalMicrographTag.SizeOf(field);
    if (elementSize * count != tag.Data.LongLength)
      throw new ArgumentException($"DigitalMicrograph tag '{tag.Name}' holds {tag.Data.LongLength} bytes where its information array describes {elementSize * count}.");

    output.Write("%%%%"u8);
    _WriteCount(output, tag.Info.Length, dm4);
    foreach (var value in tag.Info)
      _WriteCount(output, value, dm4);
    output.Write(tag.Data);
  }

  private static void _WriteCount(Stream output, long value, bool dm4) {
    Span<byte> buffer = stackalloc byte[8];
    if (dm4) {
      BinaryPrimitives.WriteInt64BigEndian(buffer, value);
      output.Write(buffer);
    } else {
      BinaryPrimitives.WriteUInt32BigEndian(buffer, checked((uint)value));
      output.Write(buffer[..4]);
    }
  }
}
