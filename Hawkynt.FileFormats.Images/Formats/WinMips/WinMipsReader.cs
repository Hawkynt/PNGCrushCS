using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.WinMips;

/// <summary>Reads WinMiPS and IRIS pictures.</summary>
/// <remarks>The layout of the header follows Siril's <c>_pic_read_header</c>, used as a description only (GPL); see SPEC.md.</remarks>
public static class WinMipsReader {

  public static WinMipsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WinMiPS picture not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static WinMipsFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static WinMipsFile FromBytes(byte[] data) => FromSpan(data);

  public static WinMipsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < WinMipsFile.HeaderSize)
      throw new InvalidDataException($"A WinMiPS picture has a header of {WinMipsFile.HeaderSize} bytes; this has {data.Length} bytes.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != WinMipsFile.Magic)
      throw new InvalidDataException("This is no WinMiPS picture: the magic number is wrong.");

    int width = BinaryPrimitives.ReadUInt16LittleEndian(data[68..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(data[70..]);
    int planes = BinaryPrimitives.ReadUInt16LittleEndian(data[92..]);
    if (width < 1 || height < 1)
      throw new InvalidDataException("The WinMiPS picture has no pixels.");
    if (planes is not (1 or 3))
      throw new InvalidDataException($"A WinMiPS picture has 1 or 3 planes, not {planes}.");

    var length = (long)width * height * planes * 2;
    if (data.Length - WinMipsFile.HeaderSize < length)
      throw new InvalidDataException($"The WinMiPS picture holds {data.Length - WinMipsFile.HeaderSize} bytes of samples where {length} are needed.");

    return new() {
      Width = width,
      Height = height,
      Planes = planes,
      Window = (BinaryPrimitives.ReadUInt16LittleEndian(data[80..]), BinaryPrimitives.ReadUInt16LittleEndian(data[82..]), BinaryPrimitives.ReadUInt16LittleEndian(data[84..]), BinaryPrimitives.ReadUInt16LittleEndian(data[86..])),
      BinningX = BinaryPrimitives.ReadUInt16LittleEndian(data[88..]),
      BinningY = BinaryPrimitives.ReadUInt16LittleEndian(data[90..]),
      Date = WinMipsFile._Text(data.Slice(94, 10)),
      Time = WinMipsFile._Text(data.Slice(104, 12)),
      High = BinaryPrimitives.ReadUInt16LittleEndian(data[118..]),
      Low = BinaryPrimitives.ReadUInt16LittleEndian(data[120..]),
      Samples = data.Slice(WinMipsFile.HeaderSize, (int)length).ToArray(),
      Header = data[..WinMipsFile.HeaderSize].ToArray(),
    };
  }
}
