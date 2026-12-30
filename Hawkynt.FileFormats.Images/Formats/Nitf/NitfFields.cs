using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Nitf;

/// <summary>Reads the fields of a header one after the other: text of a fixed length, numbers in digits.</summary>
internal sealed class NitfFields(ReadOnlyMemory<byte> data, int position, int end) {

  public int Position { get; private set; } = position;

  /// <summary>How many bytes are left.</summary>
  public int Left => end - this.Position;

  public ReadOnlyMemory<byte> Bytes(int length) {
    if (length < 0 || length > this.Left)
      throw new InvalidDataException($"A header of the NITF file ends within a field of {length} bytes at {this.Position}.");

    var result = data.Slice(this.Position, length);
    this.Position += length;
    return result;
  }

  public void Skip(int length) => this.Bytes(length);

  /// <summary>Text without the spaces it is filled up with.</summary>
  public string Text(int length) => Encoding.Latin1.GetString(this.Bytes(length).Span).TrimEnd(' ', '\0');

  /// <summary>A number, or 0 where the field is blank.</summary>
  public long Number(int length) {
    var text = this.Text(length).Trim();
    if (text.Length == 0)
      return 0;

    return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result
      : throw new InvalidDataException($"The NITF file has {text} at {this.Position - length} where a number belongs.");
  }

  public int Int(int length) => (int)Math.Min(this.Number(length), int.MaxValue);

  /// <summary>A block of extensions, with its length in front.</summary>
  public void Extensions(List<NitfExtension> target) {
    var length = this.Int(5);
    if (length == 0)
      return;

    if (length < 3)
      throw new InvalidDataException($"The extensions of the NITF file cannot have {length} bytes.");

    // The first three digits name the segment that has what did not fit in here.
    this.Skip(3);
    var block = new NitfFields(this.Bytes(length - 3), 0, length - 3);
    while (block.Left >= 11) {
      var name = block.Text(6);
      var digits = block.Text(5);

      // One extension with a broken length must not cost the picture.
      if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size > block.Left)
        return;

      target.Add(new(name, block.Bytes(size)));
    }
  }
}
