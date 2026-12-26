using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.Xisf;

/// <summary>Writes monolithic XISF 1.0 files: little-endian attached blocks, optionally compressed and checksummed.</summary>
public static class XisfWriter {

  private static readonly XNamespace _Xisf = "http://www.pixinsight.com/xisf";
  private static readonly XNamespace _Xsi = "http://www.w3.org/2001/XMLSchema-instance";

  /// <summary>Attachments start on this boundary.</summary>
  private const int _ALIGNMENT = 16;

  public static byte[] ToBytes(XisfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Images.Count == 0)
      throw new ArgumentException("An XISF unit needs at least one image.", nameof(file));

    // Every attachment is encoded once; only its position changes while the header settles.
    var attachments = new List<(XElement Holder, byte[] Stored)>();
    var root = new XElement(_Xisf + "xisf",
      new XAttribute("version", "1.0"),
      new XAttribute(XNamespace.Xmlns + "xsi", _Xsi),
      new XAttribute(_Xsi + "schemaLocation", "http://www.pixinsight.com/xisf http://pixinsight.com/xisf/xisf-1.0.xsd"));

    foreach (var image in file.Images)
      root.Add(_Image("Image", image, file, attachments));

    var metadata = new XElement(_Xisf + "Metadata");
    var hasTime = false;
    var hasCreator = false;
    foreach (var property in file.UnitProperties) {
      hasTime |= property.Id == "XISF:CreationTime";
      hasCreator |= property.Id == "XISF:CreatorApplication";
      metadata.Add(_Property(property));
    }

    if (!hasTime)
      metadata.Add(_Property(new("XISF:CreationTime", "TimePoint") { Value = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) }));
    if (!hasCreator)
      metadata.Add(_Property(new("XISF:CreatorApplication", "String") { Value = "Hawkynt.FileFormats.Images" }));
    root.Add(metadata);

    var reserved = 4096;
    while (true) {
      var position = _Align(XisfReader.PreambleSize + reserved);
      foreach (var (holder, stored) in attachments) {
        holder.SetAttributeValue("location", $"attachment:{position.ToString(CultureInfo.InvariantCulture)}:{stored.Length.ToString(CultureInfo.InvariantCulture)}");
        position = _Align(position + stored.Length);
      }

      var header = _Serialize(root);
      if (header.Length > reserved) {
        reserved = _Align(header.Length + 1024);
        continue;
      }

      var output = new byte[position];
      "XISF0100"u8.CopyTo(output);
      BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8), (uint)header.Length);
      header.CopyTo(output, XisfReader.PreambleSize);
      position = _Align(XisfReader.PreambleSize + reserved);
      foreach (var (_, stored) in attachments) {
        stored.CopyTo(output, position);
        position = _Align(position + stored.Length);
      }

      return output;
    }
  }

  private static int _Align(int value) => checked((value + _ALIGNMENT - 1) / _ALIGNMENT * _ALIGNMENT);

  private static byte[] _Serialize(XElement root) {
    using var buffer = new MemoryStream();
    using (var writer = XmlWriter.Create(buffer, new() { Encoding = new UTF8Encoding(false), Indent = true, IndentChars = " " }))
      new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
    return buffer.ToArray();
  }

  private static XElement _Image(string name, XisfImage image, XisfFile file, List<(XElement, byte[])> attachments) {
    var expected = (long)image.Channels * image.SampleSize;
    foreach (var d in image.Dimensions)
      expected *= d;
    if (image.Samples.LongLength != expected)
      throw new ArgumentException($"XISF image holds {image.Samples.LongLength} sample bytes where its geometry needs {expected}.", nameof(image));

    var geometry = new StringBuilder();
    foreach (var d in image.Dimensions)
      geometry.Append(d.ToString(CultureInfo.InvariantCulture)).Append(':');
    geometry.Append(image.Channels.ToString(CultureInfo.InvariantCulture));

    var element = new XElement(_Xisf + name,
      new XAttribute("geometry", geometry.ToString()),
      new XAttribute("sampleFormat", image.SampleFormat.ToString()));
    if (name == "Thumbnail" && image.SampleFormat is not (XisfSampleFormat.UInt8 or XisfSampleFormat.UInt16))
      throw new ArgumentException("An XISF thumbnail must be UInt8 or UInt16.", nameof(image));
    if (name == "Image" && image.Bounds is { } bounds)
      element.Add(new XAttribute("bounds", $"{_Number(bounds.Lower)}:{_Number(bounds.Upper)}"));
    element.Add(new XAttribute("colorSpace", image.ColorSpace.ToString()));
    if (image.PixelStorage == XisfPixelStorage.Normal)
      element.Add(new XAttribute("pixelStorage", "Normal"));
    if (image.ImageType != null)
      element.Add(new XAttribute("imageType", image.ImageType));
    if (image.Offset is { } offset)
      element.Add(new XAttribute("offset", _Number(offset)));
    if (image.Orientation != null)
      element.Add(new XAttribute("orientation", image.Orientation));
    if (image.Id != null)
      element.Add(new XAttribute("id", image.Id));
    if (image.Uuid != null)
      element.Add(new XAttribute("uuid", image.Uuid));

    _Attach(element, image.Samples, file.Compression, XisfImage.WordSize(image.SampleFormat), file.WriteChecksums, attachments);

    foreach (var property in image.Properties)
      element.Add(_Property(property));
    foreach (var keyword in image.FitsKeywords)
      element.Add(new XElement(_Xisf + "FITSKeyword",
        new XAttribute("name", keyword.Name),
        new XAttribute("value", keyword.Value),
        new XAttribute("comment", keyword.Comment)));
    if (image.IccProfile is { Length: > 0 } icc) {
      var profile = new XElement(_Xisf + "ICCProfile");
      _Attach(profile, icc, XisfCompression.None, 1, file.WriteChecksums, attachments);
      element.Add(profile);
    }

    if (image.Thumbnail != null && name == "Image")
      element.Add(_Image("Thumbnail", image.Thumbnail, file, attachments));

    return element;
  }

  private static void _Attach(XElement element, byte[] data, XisfCompression compression, int itemSize, bool checksum, List<(XElement, byte[])> attachments) {
    var (stored, attribute) = XisfDataBlock.Encode(data, compression, itemSize);
    element.SetAttributeValue("location", "attachment:0:0");
    if (attribute != null)
      element.Add(new XAttribute("compression", attribute));
    if (checksum)
      element.Add(new XAttribute("checksum", XisfDataBlock.Checksum(stored)));
    attachments.Add((element, stored));
  }

  private static XElement _Property(XisfProperty property) {
    var element = new XElement(_Xisf + "Property", new XAttribute("id", property.Id), new XAttribute("type", property.Type));
    if (property.Format != null)
      element.Add(new XAttribute("format", property.Format));
    if (property.Comment != null)
      element.Add(new XAttribute("comment", property.Comment));

    if (property.IsVector || property.IsMatrix) {
      if (property.IsVector)
        element.Add(new XAttribute("length", property.Length.ToString(CultureInfo.InvariantCulture)));
      else {
        element.Add(new XAttribute("rows", property.Rows.ToString(CultureInfo.InvariantCulture)));
        element.Add(new XAttribute("columns", property.Columns.ToString(CultureInfo.InvariantCulture)));
      }

      element.Add(new XAttribute("location", "inline:base64"));
      element.Value = Convert.ToBase64String(property.Data ?? []);
    } else if (property.Type == "String")
      element.Value = property.Value ?? string.Empty;
    else
      element.Add(new XAttribute("value", property.Value ?? string.Empty));

    return element;
  }

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
