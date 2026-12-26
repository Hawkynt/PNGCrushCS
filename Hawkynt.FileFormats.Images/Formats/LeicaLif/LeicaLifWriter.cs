using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace FileFormat.LeicaLif;

/// <summary>Writes LIF version 2 containers: an XML header naming every image element, then one memory block each.</summary>
public static class LeicaLifWriter {

  /// <summary>The memory block of the root element, which holds no data.</summary>
  private const string _ROOT_BLOCK = "MemBlock_0";

  public static byte[] ToBytes(LeicaLifFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Images.Count == 0)
      throw new ArgumentException("Leica LIF file needs at least one image.", nameof(file));

    var ids = new string[file.Images.Count];
    var children = new XElement("Children");
    for (var i = 0; i < file.Images.Count; ++i) {
      var image = file.Images[i];
      ids[i] = $"MemBlock_{i + 1}";
      children.Add(_Element(image, ids[i]));
    }

    var root = new XElement("LMSDataContainerHeader", new XAttribute("Version", 2),
      new XElement("Element", new XAttribute("Name", "Collection"), new XAttribute("Visibility", 1), new XAttribute("CopyOption", 1),
        new XElement("Data", new XElement("Experiment", new XAttribute("IsSavedFlag", 1))),
        new XElement("Memory", new XAttribute("Size", 0), new XAttribute("MemoryBlockID", _ROOT_BLOCK)),
        children));

    using var output = new MemoryStream();
    _Text(output, root.ToString(SaveOptions.DisableFormatting));
    _Block(output, _ROOT_BLOCK, []);
    for (var i = 0; i < file.Images.Count; ++i)
      _Block(output, ids[i], file.Images[i].Memory);

    return output.ToArray();
  }

  private static XElement _Element(LeicaLifImage image, string id) {
    var channels = new XElement("Channels");
    foreach (var channel in image.Channels)
      channels.Add(new XElement("ChannelDescription",
        new XAttribute("DataType", channel.DataType),
        new XAttribute("ChannelTag", channel.ChannelTag),
        new XAttribute("Resolution", channel.Resolution),
        new XAttribute("NameOfMeasuredQuantity", string.Empty),
        new XAttribute("Min", _Number(0)),
        new XAttribute("Max", _Number(channel.DataType == 1 ? 1 : Math.Pow(2, channel.Resolution) - 1)),
        new XAttribute("Unit", string.Empty),
        new XAttribute("LUTName", channel.LutName),
        new XAttribute("IsLUTInverted", 0),
        new XAttribute("BytesInc", channel.BytesInc),
        new XAttribute("BitInc", 0)));

    var dimensions = new XElement("Dimensions");
    foreach (var dimension in image.Dimensions)
      dimensions.Add(new XElement("DimensionDescription",
        new XAttribute("DimID", dimension.DimId),
        new XAttribute("NumberOfElements", dimension.Count),
        new XAttribute("Origin", _Number(dimension.Origin)),
        new XAttribute("Length", _Number(dimension.Length)),
        new XAttribute("Unit", dimension.Unit),
        new XAttribute("BitInc", 0),
        new XAttribute("BytesInc", dimension.BytesInc)));

    var name = image.Name.Length > 0 ? image.Name : "Image";
    return new XElement("Element", new XAttribute("Name", name), new XAttribute("Visibility", 1), new XAttribute("CopyOption", 1),
      new XElement("Data", new XElement("Image", new XAttribute("TextDescription", string.Empty),
        new XElement("ImageDescription", channels, dimensions))),
      new XElement("Memory", new XAttribute("Size", image.Memory.Length), new XAttribute("MemoryBlockID", id)),
      new XElement("Children"));
  }

  private static string _Number(double value) => value.ToString("0.000000e+000", CultureInfo.InvariantCulture);

  /// <summary>The header block: 0x70, the size of what follows (2 * characters + 5), 0x2A, the character count, the UTF-16LE text.</summary>
  private static void _Text(Stream output, string text) {
    var bytes = Encoding.Unicode.GetBytes(text);
    Span<byte> head = stackalloc byte[13];
    BinaryPrimitives.WriteUInt32LittleEndian(head, LeicaLifReader.BlockMagic);
    BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)(bytes.Length + 5));
    head[8] = LeicaLifReader.Marker;
    BinaryPrimitives.WriteUInt32LittleEndian(head[9..], (uint)text.Length);
    output.Write(head);
    output.Write(bytes);
  }

  /// <summary>A version 2 memory block: 0x70, a 32-bit size, 0x2A, the 64-bit data size, 0x2A, the id's length and UTF-16LE text, the data.</summary>
  private static void _Block(Stream output, string id, byte[] data) {
    var name = Encoding.Unicode.GetBytes(id);
    Span<byte> head = stackalloc byte[22];
    BinaryPrimitives.WriteUInt32LittleEndian(head, LeicaLifReader.BlockMagic);
    // LAS X fills the 32-bit field with the length of the rest of the block header: 14 bytes plus the id (36 for MemBlock_72).
    BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)(name.Length + 14));
    head[8] = LeicaLifReader.Marker;
    BinaryPrimitives.WriteUInt64LittleEndian(head[9..], (ulong)data.Length);
    head[17] = LeicaLifReader.Marker;
    BinaryPrimitives.WriteUInt32LittleEndian(head[18..], (uint)id.Length);
    output.Write(head);
    output.Write(name);
    output.Write(data);
  }
}
