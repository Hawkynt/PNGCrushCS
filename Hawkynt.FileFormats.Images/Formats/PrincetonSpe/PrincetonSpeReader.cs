using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.PrincetonSpe;

/// <summary>Reads SPE 2.x and 3.0 files.</summary>
public static class PrincetonSpeReader {

  public static PrincetonSpeFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SPE file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PrincetonSpeFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PrincetonSpeFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return FromSpan(copy.ToArray());
  }

  public static PrincetonSpeFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < PrincetonSpeHeader.Size)
      throw new InvalidDataException($"An SPE file has a header of {PrincetonSpeHeader.Size} bytes; this one has {data.Length} bytes.");

    var header = data[..PrincetonSpeHeader.Size];
    var version = PrincetonSpeHeader.Float(header, PrincetonSpeHeader.FileHeaderVersion);
    if (!float.IsFinite(version) || version < 0)
      throw new InvalidDataException($"file_header_ver {version} is not an SPE version.");

    return version >= 3f ? _Version3(data, version) : _Version2(data, version);
  }

  private static PrincetonSpeFile _Version2(ReadOnlySpan<byte> data, float version) {
    var header = data[..PrincetonSpeHeader.Size];
    var type = _DataType(header);
    var width = PrincetonSpeHeader.UShort(header, PrincetonSpeHeader.XDim);
    var height = PrincetonSpeHeader.UShort(header, PrincetonSpeHeader.YDim);
    if (width < 1 || height < 1)
      throw new InvalidDataException($"An SPE frame needs at least one column and row, not {width} x {height}.");

    // Some software writes a wrong NumFrames: the frames there are count, as imageio counts them.
    var frameBytes = width * height * PrincetonSpeDataTypes.SizeOf(type);
    var present = (data.Length - PrincetonSpeHeader.Size) / frameBytes;
    var claimed = PrincetonSpeHeader.Int(header, PrincetonSpeHeader.NumFrames);
    var frames = claimed > 0 ? Math.Min(claimed, present) : present;
    if (frames < 1)
      throw new InvalidDataException($"An SPE file of {width} x {height} {type} frames needs {frameBytes} bytes after the header; there are {data.Length - PrincetonSpeHeader.Size}.");

    var end = PrincetonSpeHeader.Size + frames * frameBytes;
    return new() {
      Version = version,
      DataType = type,
      Regions = [new(width, height, frameBytes)],
      Frames = frames,
      FrameStride = frameBytes,
      Data = data[PrincetonSpeHeader.Size..end].ToArray(),
      Header = header.ToArray(),
      TrailingData = data[end..].ToArray(),
    };
  }

  private static PrincetonSpeFile _Version3(ReadOnlySpan<byte> data, float version) {
    var header = data[..PrincetonSpeHeader.Size];
    var offset = PrincetonSpeHeader.ULong(header, PrincetonSpeHeader.XmlFooterOffset);
    if (offset < PrincetonSpeHeader.Size || offset > (ulong)data.Length)
      throw new InvalidDataException($"The XML footer of an SPE {version:0.0} file of {data.Length} bytes cannot start at {offset}.");

    var footer = data[(int)offset..];
    var layout = ParseFooter(footer, header);
    var dataBytes = (long)layout.Frames * layout.FrameStride;
    if (dataBytes > (long)offset - PrincetonSpeHeader.Size)
      throw new InvalidDataException($"{layout.Frames} frames of {layout.FrameStride} bytes do not fit between the header and the footer at {offset}.");

    var end = PrincetonSpeHeader.Size + (int)dataBytes;
    return new() {
      Version = version,
      DataType = layout.Type,
      Regions = layout.Regions,
      Frames = layout.Frames,
      FrameStride = layout.FrameStride,
      Data = data[PrincetonSpeHeader.Size..end].ToArray(),
      Header = header.ToArray(),
      Footer = footer.ToArray(),
      TrailingData = data[end..(int)offset].ToArray(),
    };
  }

  /// <summary>The layout the <c>DataFormat</c> of an XML footer describes.</summary>
  internal sealed record Layout(PrincetonSpeDataType Type, IReadOnlyList<PrincetonSpeRegion> Regions, int Frames, int FrameStride);

  /// <summary>Reads the frame data block of an XML footer and its regions (Tables 5 and 7).</summary>
  internal static Layout ParseFooter(ReadOnlySpan<byte> footer, ReadOnlySpan<byte> header) {
    var document = Document(footer) ?? throw new InvalidDataException("The XML footer of the SPE file is not XML.");
    var root = document.Root;
    if (root is not { Name.LocalName: "SpeFormat" })
      throw new InvalidDataException($"The XML footer of an SPE file starts with SpeFormat, not {root?.Name.LocalName}.");

    var frame = root.Elements().Where(static e => e.Name.LocalName == "DataFormat").Elements()
      .FirstOrDefault(static e => e.Name.LocalName == "DataBlock" && (string?)e.Attribute("type") == "Frame")
      ?? throw new InvalidDataException("The XML footer of the SPE file has no frame data block.");

    var named = (string?)frame.Attribute("pixelFormat");
    var type = PrincetonSpeDataTypes.FromPixelFormat(named)
      ?? (named == null && Enum.IsDefined((PrincetonSpeDataType)PrincetonSpeHeader.Short(header, PrincetonSpeHeader.DataType))
        ? (PrincetonSpeDataType)PrincetonSpeHeader.Short(header, PrincetonSpeHeader.DataType)
        : throw new InvalidDataException($"pixelFormat {named} is not an SPE 3.0 pixel format."));
    var item = PrincetonSpeDataTypes.SizeOf(type);

    var frames = _Number(frame, "count", 1);
    var frameSize = _Number(frame, "size", 0);
    var frameStride = _Number(frame, "stride", 0);
    if (frameStride < frameSize)
      throw new InvalidDataException($"A frame stride of {frameStride} bytes is shorter than the frame of {frameSize}.");

    var regions = new List<PrincetonSpeRegion>();
    long sizes = 0;
    long strides = 0;
    foreach (var block in frame.Elements().Where(static e => e.Name.LocalName == "DataBlock")) {
      if ((string?)block.Attribute("type") != "Region")
        throw new InvalidDataException($"A frame holds regions, not {(string?)block.Attribute("type")} data blocks.");
      if (_Number(block, "count", 1) != 1)
        throw new InvalidDataException("A region data block of the SPE file describes more than one region.");

      var width = _Number(block, "width", 1);
      var height = _Number(block, "height", 1);
      var size = _Number(block, "size", 0);
      var stride = _Number(block, "stride", 0);
      if ((long)width * height * item != size || stride < size)
        throw new InvalidDataException($"A region of {width} x {height} {type} pixels takes {(long)width * height * item} bytes; the footer says {size}, with a stride of {stride}.");

      regions.Add(new(width, height, stride));
      sizes += size;
      strides += stride;
    }

    if (regions.Count == 0)
      throw new InvalidDataException("The frame data block of the SPE file has no regions.");
    if (sizes != frameSize || strides > frameStride)
      throw new InvalidDataException($"The regions take {sizes} bytes with strides of {strides}; the frame says {frameSize} and {frameStride}.");

    return new(type, regions, frames, frameStride);
  }

  /// <summary>The footer as an XML document, or <c>null</c>; no DTD, no outside entities.</summary>
  internal static XDocument? Document(ReadOnlySpan<byte> footer) {
    try {
      using var stream = new MemoryStream(footer.ToArray());
      using var reader = XmlReader.Create(stream, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      return XDocument.Load(reader);
    } catch (XmlException) {
      return null;
    }
  }

  private static int _Number(XElement element, string name, int least) {
    if (!int.TryParse((string?)element.Attribute(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < least)
      throw new InvalidDataException($"The {name} of a {(string?)element.Attribute("type")} data block is not a number of at least {least}.");

    return value;
  }

  private static PrincetonSpeDataType _DataType(ReadOnlySpan<byte> header) {
    var type = (PrincetonSpeDataType)PrincetonSpeHeader.Short(header, PrincetonSpeHeader.DataType);
    if (!PrincetonSpeDataTypes.IsKnown(type))
      throw new InvalidDataException($"Datatype {(short)type} is not an SPE datatype.");

    return type;
  }

  /// <summary>Whether the bytes look like an SPE file: a known datatype with the legacy fields, or an SPE 3.0 footer.</summary>
  internal static bool LooksLikeSpe(ReadOnlySpan<byte> data)
    => data.Length >= PrincetonSpeHeader.Size && TryReadLayout(data, out _, out _, out _);

  /// <summary>Reads what the header, or the footer when the bytes reach it, says about the frames.</summary>
  internal static bool TryReadLayout(ReadOnlySpan<byte> data, out PrincetonSpeDataType type, out IReadOnlyList<PrincetonSpeRegion> regions, out int frames) {
    type = default;
    regions = [];
    frames = 0;
    if (data.Length < PrincetonSpeHeader.Size)
      return false;

    var header = data[..PrincetonSpeHeader.Size];
    var version = PrincetonSpeHeader.Float(header, PrincetonSpeHeader.FileHeaderVersion);
    if (!float.IsFinite(version) || version is < 0 or > 100)
      return false;

    if (version >= 3f) {
      var offset = PrincetonSpeHeader.ULong(header, PrincetonSpeHeader.XmlFooterOffset);
      if (offset >= PrincetonSpeHeader.Size && offset < (ulong)data.Length && data[(int)offset..].TrimStart("\uFEFF\r\n\t "u8).StartsWith("<"u8))
        try {
          var layout = ParseFooter(data[(int)offset..], header);
          (type, regions, frames) = (layout.Type, layout.Regions, layout.Frames);
          return true;
        } catch (InvalidDataException) {
          return false;
        }
    }

    type = (PrincetonSpeDataType)PrincetonSpeHeader.Short(header, PrincetonSpeHeader.DataType);
    if (!PrincetonSpeDataTypes.IsKnown(type) || !PrincetonSpeHeader.HasLegacyFields(header))
      return false;

    var width = PrincetonSpeHeader.UShort(header, PrincetonSpeHeader.XDim);
    var height = PrincetonSpeHeader.UShort(header, PrincetonSpeHeader.YDim);
    regions = [new(width, height, width * height * PrincetonSpeDataTypes.SizeOf(type))];
    frames = Math.Max(1, PrincetonSpeHeader.Int(header, PrincetonSpeHeader.NumFrames));
    return true;
  }
}
