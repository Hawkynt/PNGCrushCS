using System;
using System.IO;

namespace FileFormat.Sai2;

/// <summary>Reads PaintTool SAI 2 documents (<c>.sai2</c>) from bytes, streams, or file paths.</summary>
public static class Sai2Reader {

  public static Sai2File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PaintTool SAI 2 document not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static Sai2File FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static Sai2File FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static Sai2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var container = new Sai2Container(data);
    return new(data, container, Sai2LayerCodec.Read(container));
  }
}
