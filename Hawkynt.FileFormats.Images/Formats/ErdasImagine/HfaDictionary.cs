using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.ErdasImagine;

/// <summary>The type dictionary every HFA file carries, and the decoder it drives.</summary>
/// <remarks>
/// Converted from GDAL's <c>frmts/hfa/hfadictionary.cpp</c>, <c>hfatype.cpp</c> and
/// <c>hfafield.cpp</c> (MIT, see <c>THIRD-PARTY-NOTICE.GDAL.txt</c>). GDAL answers one field path at
/// a time by walking the bytes again; this decodes a node once into an <see cref="HfaRecord"/>, which
/// carries the same values. The grammar is GDAL's: a type is <c>{field,field,...}Name,</c>, a field
/// is <c>count:[p|*]type[objectType,|enumNames]name,</c>, and the dictionary ends with <c>.</c>.
/// </remarks>
internal sealed class HfaDictionary {

  /// <summary>Types GDAL knows even when a file's own dictionary forgets them, copied verbatim.</summary>
  private static readonly (string Name, string Definition)[] _DEFAULT_DEFINITIONS = [
    ("Edsc_Table", "{1:lnumrows,}Edsc_Table"),
    ("Edsc_Column", "{1:lnumRows,1:LcolumnDataPtr,1:e4:integer,real,complex,string,dataType,1:lmaxNumChars,}Edsc_Column"),
    ("Eprj_Size", "{1:dwidth,1:dheight,}Eprj_Size"),
    ("Eprj_Coordinate", "{1:dx,1:dy,}Eprj_Coordinate"),
    ("Eprj_MapInfo", "{0:pcproName,1:*oEprj_Coordinate,upperLeftCenter,1:*oEprj_Coordinate,lowerRightCenter,1:*oEprj_Size,pixelSize,0:pcunits,}Eprj_MapInfo"),
    ("Eimg_StatisticsParameters830", "{0:poEmif_String,LayerNames,1:*bExcludedValues,1:oEmif_String,AOIname,1:lSkipFactorX,1:lSkipFactorY,1:*oEdsc_BinFunction,BinFunction,}Eimg_StatisticsParameters830"),
    ("Esta_Statistics", "{1:dminimum,1:dmaximum,1:dmean,1:dmedian,1:dmode,1:dstddev,}Esta_Statistics"),
    ("Edsc_BinFunction", "{1:lnumBins,1:e4:direct,linear,logarithmic,explicit,binFunctionType,1:dminLimit,1:dmaxLimit,1:*bbinLimits,}Edsc_BinFunction"),
    ("Eimg_NonInitializedValue", "{1:*bvalueBD,}Eimg_NonInitializedValue"),
    ("Eprj_MapProjection842", "{1:x{1:x{0:pcstring,}Emif_String,type,1:x{0:pcstring,}Emif_String,MIFDictionary,0:pCMIFObject,}Emif_MIFObject,projection,1:x{0:pcstring,}Emif_String,title,}Eprj_MapProjection842"),
    ("Emif_MIFObject", "{1:x{0:pcstring,}Emif_String,type,1:x{0:pcstring,}Emif_String,MIFDictionary,0:pCMIFObject,}Emif_MIFObject"),
    ("Eprj_ProParameters", "{1:e2:EPRJ_INTERNAL,EPRJ_EXTERNAL,proType,1:lproNumber,0:pcproExeName,0:pcproName,1:lproZone,0:pdproParams,1:*oEprj_Spheroid,proSpheroid,}Eprj_ProParameters"),
    ("Eprj_Datum", "{0:pcdatumname,1:e3:EPRJ_DATUM_PARAMETRIC,EPRJ_DATUM_GRID,EPRJ_DATUM_REGRESSION,type,0:pdparams,0:pcgridname,}Eprj_Datum"),
    ("Eprj_Spheroid", "{0:pcsphereName,1:da,1:db,1:deSquared,1:dradius,}Eprj_Spheroid"),
  ];

  private readonly Dictionary<string, HfaType> _types = new(StringComparer.Ordinal);

  public HfaDictionary(string text) {
    var position = 0;
    while (position < text.Length && text[position] != '.') {
      var type = HfaType.Parse(text, ref position, this);
      if (type == null)
        break;

      this._types.TryAdd(type.Name, type);
    }

    foreach (var type in new List<HfaType>(this._types.Values))
      type.Complete(this);
  }

  /// <summary>Registers a type met inline (<c>x{...}Name</c>) unless the dictionary already has one.</summary>
  internal void AddInline(HfaType type) => this._types.TryAdd(type.Name, type);

  public HfaType? Find(string name) {
    if (this._types.TryGetValue(name, out var type))
      return type;

    foreach (var (defaultName, definition) in _DEFAULT_DEFINITIONS) {
      if (!string.Equals(defaultName, name, StringComparison.Ordinal))
        continue;

      var position = 0;
      var parsed = HfaType.Parse(definition, ref position, this);
      if (parsed == null || !parsed.Complete(this))
        return null;

      this._types[parsed.Name] = parsed;
      return parsed;
    }

    return null;
  }

  /// <summary>The size of one atomic item, as <c>HFADictionary::GetItemSize</c> has it.</summary>
  public static int ItemSize(char type) => type switch {
    '1' or '2' or '4' or 'c' or 'C' => 1,
    'e' or 's' or 'S' => 2,
    't' or 'l' or 'L' or 'f' => 4,
    'd' or 'm' => 8,
    'M' => 16,
    'b' => -1,
    _ => 0,
  };

  /// <summary>Reads the dictionary text that starts at <paramref name="offset"/>, up to its closing <c>,.</c>.</summary>
  public static string ReadText(ReadOnlySpan<byte> data, long offset) {
    if (offset < 0 || offset >= data.Length)
      throw new System.IO.InvalidDataException($"The HFA dictionary pointer {offset} lies outside the {data.Length}-byte file.");

    var start = (int)offset;
    var end = start;
    while (end < data.Length && data[end] != 0) {
      if (end - start > 2 && data[end - 2] == ',' && data[end - 1] == '.')
        break;
      ++end;
    }

    return Encoding.Latin1.GetString(data[start..end]);
  }
}

/// <summary>One type of the dictionary: a named, ordered list of fields.</summary>
internal sealed class HfaType {

  private bool _completing;

  public string Name { get; private set; } = "";
  public List<HfaField> Fields { get; } = [];

  /// <summary>Fixed size in bytes, or -1 when an instance's size depends on its contents.</summary>
  public int Bytes { get; private set; }

  internal static HfaType? Parse(string text, ref int position, HfaDictionary dictionary) {
    while (position < text.Length && text[position] != '{')
      ++position;
    if (position >= text.Length)
      return null;

    ++position;
    var type = new HfaType();
    while (position < text.Length && text[position] != '}') {
      var field = HfaField.Parse(text, ref position, dictionary);
      if (field == null)
        return null;

      type.Fields.Add(field);
    }

    if (position >= text.Length)
      return null;

    ++position;
    var comma = text.IndexOf(',', position);
    if (comma < 0) {
      type.Name = text[position..];
      position = text.Length;
      return type;
    }

    type.Name = text[position..comma];
    position = comma + 1;
    return type;
  }

  internal bool Complete(HfaDictionary dictionary) {
    if (this.Bytes != 0)
      return true;

    // A type that needs itself to know its own size is a malformed dictionary, not a deep one.
    if (this._completing)
      return false;

    this._completing = true;
    var ok = true;
    var bytes = 0;
    foreach (var field in this.Fields) {
      if (!field.Complete(dictionary)) {
        ok = false;
        break;
      }

      if (field.Bytes < 0 || bytes < 0 || bytes > int.MaxValue - field.Bytes)
        bytes = -1;
      else
        bytes += field.Bytes;
    }

    this.Bytes = bytes;
    this._completing = false;
    return ok;
  }

  /// <summary>How many bytes this instance takes, or -1 when the data cannot say.</summary>
  public int InstanceBytes(ReadOnlySpan<byte> data, int depth) {
    if (this.Bytes >= 0)
      return this.Bytes;
    if (depth > HfaRecord.MaxDepth)
      return -1;

    var total = 0;
    foreach (var field in this.Fields) {
      if (total >= data.Length)
        break;

      var bytes = field.InstanceBytes(data[total..], depth + 1);
      if (bytes <= 0 || total > int.MaxValue - bytes)
        return -1;

      total += bytes;
    }

    return total;
  }

  /// <summary>Decodes one instance; a field the data runs out before is left absent, as GDAL leaves it unread.</summary>
  public HfaRecord Decode(ReadOnlySpan<byte> data, int depth) {
    var record = new HfaRecord(this.Name);
    if (depth > HfaRecord.MaxDepth)
      return record;

    var offset = 0;
    foreach (var field in this.Fields) {
      if (offset >= data.Length)
        break;

      var remaining = data[offset..];
      var bytes = field.InstanceBytes(remaining, depth + 1);
      if (bytes <= 0)
        break;

      record.Set(field.Name, field.Decode(remaining[..Math.Min(bytes, remaining.Length)], depth + 1));
      if (offset > int.MaxValue - bytes)
        break;

      offset += bytes;
    }

    return record;
  }
}

/// <summary>One field of a dictionary type.</summary>
internal sealed class HfaField {

  public int ItemCount { get; private set; }

  /// <summary><c>'\0'</c> for inline data, <c>'p'</c> or <c>'*'</c> where a count and an offset precede it.</summary>
  public char Pointer { get; private set; }

  public char ItemType { get; private set; }
  public string? ObjectTypeName { get; private set; }
  public HfaType? ObjectType { get; private set; }
  public string[]? EnumNames { get; private set; }
  public string Name { get; private set; } = "";
  public int Bytes { get; private set; }

  internal static HfaField? Parse(string text, ref int position, HfaDictionary dictionary) {
    var colon = text.IndexOf(':', position);
    if (colon < 0 || !int.TryParse(text.AsSpan(position, colon - position), out var count) || count < 0)
      return null;

    var field = new HfaField { ItemCount = count };
    position = colon + 1;
    if (position < text.Length && text[position] is 'p' or '*')
      field.Pointer = text[position++];

    if (position >= text.Length)
      return null;

    field.ItemType = text[position++];
    if ("124cCesStlLfdmMbox".IndexOf(field.ItemType) < 0)
      return null;

    if (field.ItemType == 'o') {
      var comma = text.IndexOf(',', position);
      if (comma < 0)
        return null;

      field.ObjectTypeName = text[position..comma];
      position = comma + 1;
    }

    // An inline definition: x{...}Name. GDAL skips the definition and hopes the dictionary has the
    // type elsewhere; parsing it as well costs nothing and reads files whose dictionary does not.
    if (field.ItemType == 'x' && position < text.Length && text[position] == '{') {
      var inline = HfaType.Parse(text, ref position, dictionary);
      if (inline == null)
        return null;

      dictionary.AddInline(inline);
      field.ItemType = 'o';
      field.ObjectTypeName = inline.Name;
    }

    if (field.ItemType == 'e') {
      var enumColon = text.IndexOf(':', position);
      if (enumColon < 0 || !int.TryParse(text.AsSpan(position, enumColon - position), out var names) || names is < 0 or > 100000)
        return null;

      position = enumColon + 1;
      var enumNames = new string[names];
      for (var i = 0; i < names; ++i) {
        var comma = text.IndexOf(',', position);
        if (comma < 0)
          return null;

        enumNames[i] = text[position..comma];
        position = comma + 1;
      }

      field.EnumNames = enumNames;
    }

    var end = text.IndexOf(',', position);
    if (end < 0)
      return null;

    field.Name = text[position..end];
    position = end + 1;
    return field;
  }

  internal bool Complete(HfaDictionary dictionary) {
    if (this.ObjectTypeName != null)
      this.ObjectType = dictionary.Find(this.ObjectTypeName);

    if (this.Pointer == 'p') {
      this.Bytes = -1;
    } else if (this.ObjectType != null) {
      if (!this.ObjectType.Complete(dictionary))
        return false;

      var size = this.ObjectType.Bytes;
      this.Bytes = size == -1 || (size != 0 && this.ItemCount > int.MaxValue / size) ? -1 : size * this.ItemCount;
      if (this.Pointer == '*' && this.Bytes != -1)
        this.Bytes = this.Bytes > int.MaxValue - 8 ? -1 : this.Bytes + 8;
    } else {
      var size = HfaDictionary.ItemSize(this.ItemType);
      this.Bytes = size != 0 && this.ItemCount > int.MaxValue / Math.Abs(size) ? -1 : size * this.ItemCount;
    }

    return true;
  }

  /// <summary>The number of bytes one instance takes, read from the data where the type cannot say.</summary>
  public int InstanceBytes(ReadOnlySpan<byte> data, int depth) {
    if (this.Bytes > -1)
      return this.Bytes;
    if (depth > HfaRecord.MaxDepth)
      return -1;

    var count = 1;
    var bytes = 0;
    if (this.Pointer != '\0') {
      if (data.Length < 8)
        return -1;

      count = BinaryPrimitives.ReadInt32LittleEndian(data);
      if (count < 0)
        return -1;

      data = data[8..];
      bytes = 8;
    }

    if (this.ItemType == 'b' && count != 0) {
      if (data.Length < 12)
        return -1;

      var rows = BinaryPrimitives.ReadInt32LittleEndian(data);
      var columns = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
      var baseType = BinaryPrimitives.ReadInt16LittleEndian(data[8..]);
      if (baseType is < 0 or > (short)ErdasImagineDataType.C128 || rows < 0 || columns < 0)
        return -1;

      var element = (HfaSamples.BitsOf((ErdasImagineDataType)baseType) + 7) / 8;
      var total = (long)element * rows * columns + 12 + bytes;
      return total > int.MaxValue ? -1 : (int)total;
    }

    if (this.ObjectType == null) {
      var size = HfaDictionary.ItemSize(this.ItemType);
      var total = (long)count * Math.Max(size, 0) + bytes;
      return total > int.MaxValue ? -1 : (int)total;
    }

    for (var i = 0; i < count && bytes < data.Length + 8; ++i) {
      var offset = bytes - (this.Pointer != '\0' ? 8 : 0);
      if (offset >= data.Length)
        break;

      var item = this.ObjectType.InstanceBytes(data[offset..], depth + 1);
      if (item <= 0 || bytes > int.MaxValue - item)
        return -1;

      bytes += item;
    }

    return bytes;
  }

  /// <summary>Decodes this field's value out of the bytes one instance occupies.</summary>
  public object? Decode(ReadOnlySpan<byte> data, int depth) {
    var count = this.ItemCount;
    if (this.Pointer != '\0') {
      if (data.Length < 8)
        return null;

      count = BinaryPrimitives.ReadInt32LittleEndian(data);
      data = data[8..];
      if (count < 0)
        return null;
    }

    switch (this.ItemType) {
      case 'c':
      case 'C': {
        if (this.Pointer == '\0' && count == 1)
          return data.Length < 1 ? null : (long)(this.ItemType == 'C' ? (sbyte)data[0] : data[0]);

        // Character arrays are kept as bytes: most are strings, but a MIF object is opaque data.
        var length = Math.Min(count, data.Length);
        return data[..length].ToArray();
      }
      case 'b':
        return count == 0 || data.Length < 12 ? null : HfaBaseData.Decode(data);
      case 'o': {
        if (this.ObjectType == null)
          return null;

        var records = new List<HfaRecord>();
        var offset = 0;
        for (var i = 0; i < count && offset < data.Length; ++i) {
          var bytes = this.ObjectType.InstanceBytes(data[offset..], depth + 1);
          if (bytes <= 0)
            break;

          records.Add(this.ObjectType.Decode(data[offset..Math.Min(data.Length, offset + bytes)], depth + 1));
          if (offset > int.MaxValue - bytes)
            break;

          offset += bytes;
        }

        // 'p' marks a variable-length list and stays one even with a single member.
        if (this.Pointer != 'p' && records.Count == 1)
          return records[0];

        return records.ToArray();
      }
      case 'e': {
        if (count == 1 && this.Pointer == '\0')
          return data.Length < 2 ? null : _Enum(BinaryPrimitives.ReadUInt16LittleEndian(data));

        var values = new long[Math.Min(count, data.Length / 2)];
        for (var i = 0; i < values.Length; ++i)
          values[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]);
        return values;
      }
      case 'd':
      case 'f':
      case 'm':
      case 'M': {
        var size = this.ItemType == 'f' ? 4 : 8;
        var values = new double[Math.Min(count * (this.ItemType is 'm' or 'M' ? 2 : 1), data.Length / size)];
        for (var i = 0; i < values.Length; ++i)
          values[i] = size == 4
            ? BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..])
            : BinaryPrimitives.ReadDoubleLittleEndian(data[(i * 8)..]);

        return count == 1 && this.Pointer == '\0' && this.ItemType is 'd' or 'f' && values.Length == 1 ? values[0] : values;
      }
      default: {
        var size = HfaDictionary.ItemSize(this.ItemType);
        if (size <= 0)
          return null;

        var values = new long[Math.Min(count, data.Length / size)];
        for (var i = 0; i < values.Length; ++i) {
          var at = data[(i * size)..];
          values[i] = this.ItemType switch {
            's' => BinaryPrimitives.ReadUInt16LittleEndian(at),
            'S' => BinaryPrimitives.ReadInt16LittleEndian(at),
            'l' or 't' => BinaryPrimitives.ReadUInt32LittleEndian(at),
            'L' => BinaryPrimitives.ReadInt32LittleEndian(at),
            _ => at[0],
          };
        }

        return count == 1 && this.Pointer == '\0' && values.Length == 1 ? values[0] : values;
      }
    }
  }

  private object _Enum(int value)
    => this.EnumNames != null && value < this.EnumNames.Length ? new HfaEnumValue(value, this.EnumNames[value]) : new HfaEnumValue(value, null);
}

/// <summary>An enumerated field: its number and, where the dictionary names it, its name.</summary>
internal readonly record struct HfaEnumValue(int Value, string? Name);

/// <summary>An <c>Egda_BaseData</c> array: rows by columns of one pixel type.</summary>
internal sealed record HfaBaseData(int Rows, int Columns, ErdasImagineDataType Type, byte[] Data) {

  public static HfaBaseData? Decode(ReadOnlySpan<byte> data) {
    var rows = BinaryPrimitives.ReadInt32LittleEndian(data);
    var columns = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    var type = BinaryPrimitives.ReadInt16LittleEndian(data[8..]);
    if (rows < 0 || columns < 0 || type is < 0 or > (short)ErdasImagineDataType.C128)
      return null;

    return new(rows, columns, (ErdasImagineDataType)type, data[12..].ToArray());
  }

  /// <summary>The <paramref name="index"/>th value as a number, the way <c>HFAField::ExtractInstValue</c> reads one.</summary>
  public double? Value(int index) {
    if (index < 0 || index >= (long)this.Rows * this.Columns)
      return null;

    var bits = HfaSamples.BitsOf(this.Type);
    var bit = (long)index * bits;
    if ((bit + bits + 7) / 8 > this.Data.Length)
      return null;

    return HfaSamples.ReadSample(this.Data, this.Type, index);
  }
}

/// <summary>A decoded node: field values by name.</summary>
internal sealed class HfaRecord(string typeName) {

  /// <summary>How deep types may nest before a dictionary is taken to be looping.</summary>
  public const int MaxDepth = 50;

  private readonly Dictionary<string, object?> _fields = new(StringComparer.OrdinalIgnoreCase);

  public string TypeName { get; } = typeName;

  public void Set(string name, object? value) => this._fields.TryAdd(name, value);

  public bool Has(string name) => this._fields.ContainsKey(name);

  public object? this[string name] => this._fields.GetValueOrDefault(name);

  public long? Long(string name) => this[name] switch {
    long value => value,
    double value => (long)value,
    HfaEnumValue value => value.Value,
    long[] { Length: > 0 } values => values[0],
    _ => null,
  };

  public double? Double(string name) => this[name] switch {
    double value => value,
    long value => value,
    double[] { Length: > 0 } values => values[0],
    long[] { Length: > 0 } values => values[0],
    HfaBaseData data => data.Value(0),
    _ => null,
  };

  public double[]? Doubles(string name) => this[name] switch {
    double[] values => values,
    double value => [value],
    long[] values => Array.ConvertAll(values, static v => (double)v),
    _ => null,
  };

  /// <summary>A character field as text, cut at its terminating NUL.</summary>
  public string? String(string name) => this[name] switch {
    byte[] bytes => HfaRecord.Text(bytes),
    HfaEnumValue { Name: { } enumName } => enumName,
    HfaRecord record => record.String("string"),
    _ => null,
  };

  public byte[]? Bytes(string name) => this[name] as byte[];

  public HfaRecord? Record(string name) => this[name] switch {
    HfaRecord record => record,
    HfaRecord[] { Length: > 0 } records => records[0],
    _ => null,
  };

  public HfaRecord[] Records(string name) => this[name] switch {
    HfaRecord[] records => records,
    HfaRecord record => [record],
    _ => [],
  };

  public HfaBaseData? BaseData(string name) => this[name] as HfaBaseData;

  public static string Text(ReadOnlySpan<byte> bytes) {
    var end = bytes.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]);
  }
}
