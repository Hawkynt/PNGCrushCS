using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace FileFormat.PrincetonSpe;

/// <summary>Writes SPE files: SPE 3.0 with the fields SPE 2.x readers need, or SPE 2.x for the types only it has.</summary>
public static class PrincetonSpeWriter {

  /// <summary>The namespace of every SPE element of the footer.</summary>
  internal static readonly XNamespace Namespace = "http://www.princetoninstruments.com/spe/2009";

  public static byte[] ToBytes(PrincetonSpeFile file) {
    ArgumentNullException.ThrowIfNull(file);
    file.Validate();

    var footer = file.HasFooter ? _Footer(file) : [];
    var footerAt = (long)PrincetonSpeHeader.Size + file.Data.Length + file.TrailingData.Length;
    var result = new byte[checked(footerAt + footer.Length)];
    var header = result.AsSpan(0, PrincetonSpeHeader.Size);
    file.Header?.CopyTo(header);
    var isNew = file.Header == null;

    BinaryPrimitives.WriteSingleLittleEndian(header[PrincetonSpeHeader.FileHeaderVersion..], file.Version);
    BinaryPrimitives.WriteInt16LittleEndian(header[PrincetonSpeHeader.DataType..], (short)file.DataType);
    if (file.HasFooter)
      BinaryPrimitives.WriteUInt64LittleEndian(header[PrincetonSpeHeader.XmlFooterOffset..], (ulong)footerAt);

    // The fields of Table 3, where SPE 2.x readers can read the frames: always for a new file, else where the header had them.
    var first = file.Regions[0];
    var fits = first.Width <= ushort.MaxValue && first.Height <= ushort.MaxValue;
    if (fits && (isNew || !file.HasFooter || PrincetonSpeHeader.HasLegacyFields(file.Header))) {
      BinaryPrimitives.WriteUInt16LittleEndian(header[PrincetonSpeHeader.XDim..], (ushort)first.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(header[PrincetonSpeHeader.YDim..], (ushort)first.Height);
      BinaryPrimitives.WriteInt32LittleEndian(header[PrincetonSpeHeader.NumFrames..], file.Frames);
      if (isNew) {
        BinaryPrimitives.WriteUInt16LittleEndian(header[PrincetonSpeHeader.XDimDet..], (ushort)first.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[PrincetonSpeHeader.YDimDet..], (ushort)first.Height);
        BinaryPrimitives.WriteInt16LittleEndian(header[PrincetonSpeHeader.NoScan..], -1);
        BinaryPrimitives.WriteInt32LittleEndian(header[PrincetonSpeHeader.LNoScan..], -1);
        BinaryPrimitives.WriteInt16LittleEndian(header[PrincetonSpeHeader.Scramble..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[PrincetonSpeHeader.WinViewId..], PrincetonSpeHeader.WinViewIdValue);
        BinaryPrimitives.WriteInt16LittleEndian(header[PrincetonSpeHeader.LastValue..], PrincetonSpeHeader.LastValueValue);
        // The date and local and UTC times of the experiment as WinSpec writes them: "27Dec2026", "120000".
        var now = DateTimeOffset.Now;
        Encoding.ASCII.GetBytes(now.ToString("ddMMMyyyy", CultureInfo.InvariantCulture)).CopyTo(header[PrincetonSpeHeader.Date..]);
        Encoding.ASCII.GetBytes(now.ToString("HHmmss", CultureInfo.InvariantCulture)).CopyTo(header[PrincetonSpeHeader.TimeLocal..]);
        Encoding.ASCII.GetBytes(now.UtcDateTime.ToString("HHmmss", CultureInfo.InvariantCulture)).CopyTo(header[PrincetonSpeHeader.TimeUtc..]);
      }
    }

    file.Data.CopyTo(result, PrincetonSpeHeader.Size);
    file.TrailingData.CopyTo(result, PrincetonSpeHeader.Size + file.Data.Length);
    footer.CopyTo(result, footerAt);
    return result;
  }

  /// <summary>
  /// The footer the file came with where it still describes the frames; else that footer with a new <c>DataFormat</c>,
  /// or for a new file the least footer Figure 5 asks for, with where the region lies on the sensor as LightField has it.
  /// </summary>
  private static byte[] _Footer(PrincetonSpeFile file) {
    var kept = file.Footer.Length > 0 ? PrincetonSpeReader.Document(file.Footer) : null;
    if (kept != null && _Describes(file))
      return file.Footer;

    var dataFormat = _DataFormat(file);
    XDocument document;
    if (kept?.Root is { Name.LocalName: "SpeFormat" } root) {
      root.Elements().Where(static e => e.Name.LocalName == "DataFormat").Remove();
      root.AddFirst(dataFormat);
      document = kept;
    } else {
      var widest = file.Regions.Max(static r => r.Width);
      var high = file.Regions.Sum(static r => r.Height);
      var calibrations = new XElement(Namespace + "Calibrations",
        new XElement(Namespace + "SensorInformation", new XAttribute("id", 1), new XAttribute("orientation", "Normal"),
          new XAttribute("width", widest), new XAttribute("height", high)),
        file.Regions.Select((r, k) => new XElement(Namespace + "SensorMapping", new XAttribute("id", k + 2),
          new XAttribute("x", 0), new XAttribute("y", file.Regions.Take(k).Sum(static p => p.Height)),
          new XAttribute("width", r.Width), new XAttribute("height", r.Height),
          new XAttribute("xBinning", 1), new XAttribute("yBinning", 1))));
      document = new(new XDeclaration("1.0", "utf-8", null),
        new XElement(Namespace + "SpeFormat", new XAttribute("version", file.Version.ToString("0.0", CultureInfo.InvariantCulture)), dataFormat, calibrations));
    }

    using var stream = new MemoryStream();
    using (var writer = System.Xml.XmlWriter.Create(stream, new() { Encoding = new UTF8Encoding(false), Indent = false }))
      document.Save(writer);
    return stream.ToArray();
  }

  /// <summary>Whether the footer the file came with describes the frames as they are.</summary>
  private static bool _Describes(PrincetonSpeFile file) {
    try {
      var layout = PrincetonSpeReader.ParseFooter(file.Footer, file.Header ?? new byte[PrincetonSpeHeader.Size]);
      return layout.Type == file.DataType && layout.Frames == file.Frames && layout.FrameStride == file.FrameStride
        && layout.Regions.SequenceEqual(file.Regions);
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static XElement _DataFormat(PrincetonSpeFile file) {
    var item = PrincetonSpeDataTypes.SizeOf(file.DataType);
    var regions = file.Regions.Select((r, k) => new XElement(Namespace + "DataBlock",
      new XAttribute("type", "Region"), new XAttribute("calibrations", k + 2), new XAttribute("count", 1),
      new XAttribute("width", r.Width), new XAttribute("height", r.Height),
      new XAttribute("size", r.Width * r.Height * item), new XAttribute("stride", r.Stride)));
    return new(Namespace + "DataFormat",
      new XElement(Namespace + "DataBlock",
        new XAttribute("type", "Frame"), new XAttribute("count", file.Frames),
        new XAttribute("pixelFormat", PrincetonSpeDataTypes.PixelFormat(file.DataType)!),
        new XAttribute("size", file.Regions.Sum(r => r.Width * r.Height * item)), new XAttribute("stride", file.FrameStride),
        regions));
  }
}
