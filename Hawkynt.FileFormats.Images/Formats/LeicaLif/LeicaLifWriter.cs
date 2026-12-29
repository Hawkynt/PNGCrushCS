using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Linq;

namespace FileFormat.LeicaLif;

/// <summary>Writes LIF containers, LOF files and projects.</summary>
/// <remarks>
/// A file that was read is written with its own header, so all that the microscope noted stays. Otherwise the header is
/// made from the images, each with the description it was read with, if any.
/// </remarks>
public static class LeicaLifWriter {

  /// <summary>The memory block of the root element, which holds no data.</summary>
  private const string _ROOT_BLOCK = "MemBlock_0";

  /// <summary>Writes a file: a LIF or LOF as a whole, of a project the XML of the file that is opened.</summary>
  public static byte[] ToBytes(LeicaLifFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Kind is LeicaLifKind.Folder or LeicaLifKind.Description)
      return file.Source?[..] ?? (file.Header.Length > 0 ? Encoding.UTF8.GetBytes(file.Header) : throw new ArgumentException($"The XML of a Leica project is made by {nameof(ToProject)}.", nameof(file)));
    if (file.Images.Count == 0)
      throw new ArgumentException("Leica LIF file needs at least one image.", nameof(file));

    using var output = new MemoryStream();
    if (file.Kind == LeicaLifKind.ObjectFile) {
      if (file.Images is not [var image])
        throw new ArgumentException($"A Leica LOF file holds one image, not {file.Images.Count}.", nameof(file));

      _Text(output, LeicaLifReader.ObjectFileTag);
      _ObjectBlock(output, image.Memory);
      _Text(output, file.Header.Length > 0 ? file.Header : _Header(_Element(image, _FirstId(image))));
      return output.ToArray();
    }

    if (file.Header.Length > 0 && file.Blocks.Count > 0) {
      _Text(output, file.Header);
      foreach (var (id, data) in file.Blocks)
        _Block(output, id, data, file.Version);
      return output.ToArray();
    }

    var children = new XElement("Children");
    for (var i = 0; i < file.Images.Count; ++i)
      children.Add(_Element(file.Images[i], $"MemBlock_{i + 1}"));

    _Text(output, _Header(_Folder("Collection", children)));
    _Block(output, _ROOT_BLOCK, [], 2);
    for (var i = 0; i < file.Images.Count; ++i)
      _Block(output, $"MemBlock_{i + 1}", file.Images[i].Memory, 2);

    return output.ToArray();
  }

  /// <summary>Makes a project: a file for each image with its samples (LOF), one with its description (XLIF), and one that names all of these.</summary>
  /// <param name="images">What the project holds.</param>
  /// <param name="name">
  /// What the file that is opened is called: <c>.xlef</c> or <c>.xlcf</c> for a folder of images, or <c>.xlif</c> for a
  /// single one. All others are called like it.
  /// </param>
  public static LeicaLifFile ToProject(IReadOnlyList<LeicaLifImage> images, string name) {
    ArgumentNullException.ThrowIfNull(images);
    ArgumentException.ThrowIfNullOrEmpty(name);
    var isDescription = Path.GetExtension(name).Equals(".xlif", StringComparison.OrdinalIgnoreCase);
    if (images.Count == 0 || isDescription && images.Count > 1)
      throw new ArgumentException($"This Leica project cannot hold {images.Count} images.", nameof(images));

    var stem = Path.GetFileNameWithoutExtension(name);
    var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    var references = new XElement("Children");
    var header = string.Empty;
    for (var i = 0; i < images.Count; ++i) {
      var image = images[i];
      var own = images.Count == 1 ? stem : $"{stem}_{i + 1}";
      files.Add(own + ".lof", ToBytes(new() { Kind = LeicaLifKind.ObjectFile, Images = [image] }));

      var element = _Element(image, _FirstId(image));
      element.Element("Memory")!.Add(new XElement("Block",
        new XAttribute("File", Uri.EscapeDataString(own + ".lof")), new XAttribute("Offset", 0), new XAttribute("Size", image.Memory.Length)));
      header = _DECLARATION + _Header(element);
      if (isDescription)
        break;

      files.Add(own + ".xlif", Encoding.UTF8.GetBytes(header));
      references.Add(new XElement("Reference", new XAttribute("File", Uri.EscapeDataString(own + ".xlif"))));
    }

    if (!isDescription)
      header = _DECLARATION + _Header(_Folder(name, references));

    return new() {
      Kind = isDescription ? LeicaLifKind.Description : LeicaLifKind.Folder,
      Header = header,
      Images = images,
      Files = files,
    };
  }

  /// <summary>Writes the other files of a project beside the one that is opened.</summary>
  public static void WriteCompanions(LeicaLifFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    foreach (var name in file.Files.Keys)
      if (LeicaLifProject.Resolve(string.Empty, name) != name || name.StartsWith("../", StringComparison.Ordinal) || name.Equals(target.Name, StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException($"This Leica project has samples in {name}, which cannot be written below the folder of {target.Name}.");

    foreach (var (name, data) in file.Files) {
      var path = Path.Combine(target.DirectoryName!, name);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllBytes(path, data);
    }
  }

  private const string _DECLARATION = "<?xml version=\"1.0\" encoding=\"utf-8\"?>";

  private static string _Header(XElement element)
    => new XElement("LMSDataContainerHeader", new XAttribute("Version", 2), element).ToString(SaveOptions.DisableFormatting);

  private static XElement _Folder(string name, XElement children)
    => new("Element", new XAttribute("Name", name), new XAttribute("Visibility", 1), new XAttribute("CopyOption", 1),
      new XElement("Data", new XElement("Experiment", new XAttribute("IsSavedFlag", 1))),
      _Memory(0, _ROOT_BLOCK),
      children);

  private static XElement _Memory(int size, string id) => new("Memory", new XAttribute("Size", size), new XAttribute("MemoryBlockID", id));

  private static string _FirstId(LeicaLifImage image) => image.MemoryBlockId.Length > 0 ? image.MemoryBlockId : "MemBlock_1";

  private static XElement _Element(LeicaLifImage image, string id) {
    if (image.Description.Length > 0) {
      var read = XElement.Parse(image.Description, LoadOptions.PreserveWhitespace);
      read.Element("Memory")?.Remove();
      read.Add(_Memory(image.Memory.Length, id), new XElement("Children"));
      return read;
    }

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
        new XAttribute("BitInc", 0),
        channel.DyeName.Length > 0 ? new XElement("ChannelProperty", new XElement("Key", "DyeName"), new XElement("Value", channel.DyeName)) : null));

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
      _Memory(image.Memory.Length, id),
      new XElement("Children"));
  }

  private static string _Number(double value) => value.ToString("0.0###############e+000", CultureInfo.InvariantCulture);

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

  /// <summary>The memory block of a LOF: 0x2A and version 2 twice, 0x2A, the 64-bit data size, the data.</summary>
  private static void _ObjectBlock(Stream output, byte[] data) {
    Span<byte> head = stackalloc byte[19];
    for (var at = 0; at <= 10; at += 5)
      head[at] = LeicaLifReader.Marker;
    BinaryPrimitives.WriteUInt32LittleEndian(head[1..], 2);
    BinaryPrimitives.WriteUInt32LittleEndian(head[6..], 2);
    BinaryPrimitives.WriteUInt64LittleEndian(head[11..], (ulong)data.Length);
    output.Write(head);
    output.Write(data);
  }

  /// <summary>A memory block: 0x70, a 32-bit size, 0x2A, the data size (64 bits since version 2), 0x2A, the id's length and UTF-16LE text, the data.</summary>
  private static void _Block(Stream output, string id, byte[] data, int version) {
    var name = Encoding.Unicode.GetBytes(id);
    var wide = version == 1 ? 4 : 8;
    Span<byte> head = stackalloc byte[14 + wide];
    BinaryPrimitives.WriteUInt32LittleEndian(head, LeicaLifReader.BlockMagic);
    // LAS X fills the 32-bit field with the length of the rest of the block header: 14 bytes plus the id (36 for MemBlock_72).
    BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)(name.Length + 6 + wide));
    head[8] = LeicaLifReader.Marker;
    if (version == 1)
      BinaryPrimitives.WriteUInt32LittleEndian(head[9..], (uint)data.Length);
    else
      BinaryPrimitives.WriteUInt64LittleEndian(head[9..], (ulong)data.Length);
    head[9 + wide] = LeicaLifReader.Marker;
    BinaryPrimitives.WriteUInt32LittleEndian(head[(10 + wide)..], (uint)id.Length);
    output.Write(head);
    output.Write(name);
    output.Write(data);
  }
}
