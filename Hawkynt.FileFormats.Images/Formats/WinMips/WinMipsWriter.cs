using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.WinMips;

/// <summary>Writes WinMiPS and IRIS pictures.</summary>
public static class WinMipsWriter {

  public static byte[] ToBytes(WinMipsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException("A PIC picture is 1 to 65535 pixels wide and high.", nameof(file));
    if (file.Planes is not (1 or 3))
      throw new ArgumentException("A PIC picture has 1 or 3 planes.", nameof(file));

    var length = checked(file.Width * file.Height * file.Planes * 2);
    if (file.Samples.Length < length)
      throw new ArgumentException($"The picture holds {file.Samples.Length} bytes of samples where {length} are needed.", nameof(file));

    var result = new byte[WinMipsFile.HeaderSize + length];
    var header = result.AsSpan(0, WinMipsFile.HeaderSize);
    if (file.Header is { Length: WinMipsFile.HeaderSize } kept)
      kept.CopyTo(header);
    else
      _Template(header);

    BinaryPrimitives.WriteUInt32LittleEndian(header, WinMipsFile.Magic);
    BinaryPrimitives.WriteUInt16LittleEndian(header[68..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[70..], (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header[80..], file.Window.X1);
    BinaryPrimitives.WriteUInt16LittleEndian(header[82..], file.Window.Y1);
    BinaryPrimitives.WriteUInt16LittleEndian(header[84..], file.Window.X2);
    BinaryPrimitives.WriteUInt16LittleEndian(header[86..], file.Window.Y2);
    BinaryPrimitives.WriteUInt16LittleEndian(header[88..], file.BinningX);
    BinaryPrimitives.WriteUInt16LittleEndian(header[90..], file.BinningY);
    BinaryPrimitives.WriteUInt16LittleEndian(header[92..], (ushort)file.Planes);
    _Field(header.Slice(94, 10), file.Date);
    _Field(header.Slice(104, 12), file.Time);
    BinaryPrimitives.WriteUInt16LittleEndian(header[118..], file.High);
    BinaryPrimitives.WriteUInt16LittleEndian(header[120..], file.Low);
    file.Samples.AsSpan(0, length).CopyTo(result.AsSpan(WinMipsFile.HeaderSize));
    return result;
  }

  /// <summary>What the IRIS sample holds where the meaning of the bytes is not known.</summary>
  private static void _Template(Span<byte> header) {
    header[4..36].Fill((byte)'.');
    header[58..68].Fill((byte)'.');
    header[72] = 16;
    header[74] = 3;
    header[76] = 1;
    header[78] = 1;
    header[131..290].Fill((byte)' ');
    header[210] = 0;
  }

  /// <summary>A text field: the text, then zero bytes; a text that is as long as the field has none.</summary>
  private static void _Field(Span<byte> field, string text) {
    field.Clear();
    var bytes = Encoding.Latin1.GetBytes(text);
    bytes.AsSpan(0, Math.Min(bytes.Length, field.Length)).CopyTo(field);
  }
}
