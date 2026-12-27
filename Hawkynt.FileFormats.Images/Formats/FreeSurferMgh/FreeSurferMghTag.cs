using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.FreeSurferMgh;

/// <summary>What a tag in the footer is about. FreeSurfer has more; those not listed are kept all the same.</summary>
public enum FreeSurferMghTagId {

  /// <summary>The colours and names of a label volume. It states no length of its own.</summary>
  ColorTable = 1,

  /// <summary>A command the volume went through.</summary>
  CommandLine = 3,

  /// <summary>The path of the Talairach transform, in the form older files have it, with a 32-bit length.</summary>
  OldTransform = 30,

  /// <summary>The path of the Talairach transform.</summary>
  Transform = 31,

  /// <summary>The AutoAlign matrix as text.</summary>
  AutoAlign = 33,

  /// <summary>The phase-encoding direction: <c>ROW</c>, <c>COL</c> or <c>UNKNOWN</c>.</summary>
  PhaseEncodingDirection = 41,

  /// <summary>What each frame is, and how it was scanned.</summary>
  Frames = 42,

  /// <summary>The strength of the scanner's field in tesla.</summary>
  FieldStrength = 43,

  /// <summary>The matrix from the original volume's place to its voxels, as text.</summary>
  OriginalRasToVoxel = 44,
}

/// <summary>A tag in the footer.</summary>
/// <param name="Id">What it is about.</param>
/// <param name="Data">What it holds, as the file has it.</param>
public readonly record struct FreeSurferMghTag(FreeSurferMghTagId Id, byte[] Data) {

  /// <summary>What it holds as text, up to the first null.</summary>
  public string Text {
    get {
      var end = Array.IndexOf(this.Data, (byte)0);
      return Encoding.UTF8.GetString(this.Data, 0, end < 0 ? this.Data.Length : end);
    }
  }

  /// <summary>Takes the tags apart up to the end, or to one whose length cannot be told.</summary>
  /// <param name="data">What follows the scan parameters.</param>
  /// <param name="length">How much of it the tags take.</param>
  internal static List<FreeSurferMghTag> ReadAll(ReadOnlySpan<byte> data, out int length) {
    var result = new List<FreeSurferMghTag>();
    length = 0;
    while (length + sizeof(int) <= data.Length) {
      var rest = data[length..];
      var id = (FreeSurferMghTagId)BinaryPrimitives.ReadInt32BigEndian(rest);
      var head = _HeadOf(id);
      if (head < 0 || rest.Length < head)
        break;

      long size = id switch {
        FreeSurferMghTagId.ColorTable => FreeSurferMghColorTable.Read(rest[head..], out var taken) == null ? -1 : taken,
        FreeSurferMghTagId.OldTransform => BinaryPrimitives.ReadInt32BigEndian(rest[sizeof(int)..]),
        _ => BinaryPrimitives.ReadInt64BigEndian(rest[sizeof(int)..]),
      };
      if (size < 0 || size > rest.Length - head)
        break;

      result.Add(new(id, rest.Slice(head, (int)size).ToArray()));
      length += head + (int)size;
    }

    return result;
  }

  /// <summary>How many bytes the tag takes in a file.</summary>
  internal long Size => _HeadOf(this.Id) is >= 0 and var head
    ? (long)head + this.Data.Length
    : throw new ArgumentException($"Tag {(int)this.Id} states no length and its layout is not known, so it cannot be written as a tag.");

  /// <summary>Writes the tag and answers what is left of the target.</summary>
  internal Span<byte> WriteTo(Span<byte> target) {
    var head = _HeadOf(this.Id);
    BinaryPrimitives.WriteInt32BigEndian(target, (int)this.Id);
    if (head == 8)
      BinaryPrimitives.WriteInt32BigEndian(target[sizeof(int)..], this.Data.Length);
    else if (head == 12)
      BinaryPrimitives.WriteInt64BigEndian(target[sizeof(int)..], this.Data.Length);

    this.Data.CopyTo(target[head..]);
    return target[(head + this.Data.Length)..];
  }

  /// <summary>How many bytes come before the data, or -1 where nothing says how long the data is.</summary>
  private static int _HeadOf(FreeSurferMghTagId id) => (int)id switch {
    1 => 4,
    30 => 8,
    // The end of the tags; an old surface's flag and geometry; and a warp's geometry, type and labels.
    0 or 2 or 20 or 10 or 11 or 12 => -1,
    _ => 12,
  };
}

/// <summary>One label of a colour table.</summary>
/// <param name="Label">The voxel value the label stands for.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Red">Red, 0 to 255.</param>
/// <param name="Green">Green, 0 to 255.</param>
/// <param name="Blue">Blue, 0 to 255.</param>
/// <param name="Transparency">How transparent it is, where 0 is opaque.</param>
public readonly record struct FreeSurferMghLabel(int Label, string Name, int Red, int Green, int Blue, int Transparency);

/// <summary>The names and colours of the labels in a volume.</summary>
/// <param name="FileName">The lookup table it was made from.</param>
/// <param name="Labels">The labels in the order of the file.</param>
public sealed record FreeSurferMghColorTable(string FileName, IReadOnlyList<FreeSurferMghLabel> Labels) {

  /// <summary>Reads a table of either version, or answers <c>null</c> where there is none that is whole.</summary>
  internal static FreeSurferMghColorTable? Read(ReadOnlySpan<byte> data, out int length) {
    length = 0;
    var position = 0;
    // The first version opens with the number of labels, which are then numbered as they come; later ones with
    // their version, negated, and a number that only says how large a label can be.
    if (!_Int(data, ref position, out var first) || first is <= 0 and not -2)
      return null;

    var isNumbered = first < 0;
    if (isNumbered && (!_Int(data, ref position, out var limit) || limit < 0))
      return null;

    var count = first;
    if (!_Text(data, ref position, out var file) || isNumbered && !_Int(data, ref position, out count))
      return null;

    // A label takes at least its name's length and four numbers.
    if (count < 0 || count > (data.Length - position) / (5 * sizeof(int)))
      return null;

    var labels = new FreeSurferMghLabel[count];
    for (var i = 0; i < count; ++i) {
      var label = i;
      if (isNumbered && !_Int(data, ref position, out label)
          || !_Text(data, ref position, out var name)
          || !_Int(data, ref position, out var red)
          || !_Int(data, ref position, out var green)
          || !_Int(data, ref position, out var blue)
          || !_Int(data, ref position, out var transparency))
        return null;

      labels[i] = new(label, name, red, green, blue, transparency);
    }

    length = position;
    return new(file, labels);
  }

  private static bool _Int(ReadOnlySpan<byte> data, ref int position, out int value) {
    value = 0;
    if (data.Length - position < sizeof(int))
      return false;

    value = BinaryPrimitives.ReadInt32BigEndian(data[position..]);
    position += sizeof(int);
    return true;
  }

  private static bool _Text(ReadOnlySpan<byte> data, ref int position, out string value) {
    value = "";
    if (!_Int(data, ref position, out var size) || size < 0 || size > data.Length - position)
      return false;

    var text = data.Slice(position, size);
    var end = text.IndexOf((byte)0);
    value = Encoding.UTF8.GetString(end < 0 ? text : text[..end]);
    position += size;
    return true;
  }
}
