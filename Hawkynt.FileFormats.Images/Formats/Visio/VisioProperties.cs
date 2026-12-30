using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Visio;

/// <summary>Reads titles and names from the property set of a binary file, [MS-OLEPS].</summary>
internal static class VisioProperties {

  private const int _FirstSection = 44, _CodePage = 1, _Created = 12, _Unicode = 1200, _Western = 1252;
  private const int _Word = 2, _Characters = 30, _WideCharacters = 31, _Time = 64;

  private static string? _NameOf(int property) => property switch {
    2 => "Title", 3 => "Subject", 4 => "Author", 5 => "Keywords", 6 => "Description", _Created => "Creation Time", 18 => "Software", _ => null
  };

  public static IEnumerable<TextMetadataEntry> Read(byte[] data) {
    var input = new VisioCursor(data);
    if (input.Word() != 0xFFFE)
      return [];

    long section = (uint)input.At(_FirstSection).Integer();
    var count = input.At(section + 4).Integer();
    var places = new List<(int Id, long At)>();
    for (var i = 0; i < count && input.Remaining >= 8; ++i)
      places.Add((input.Integer(), section + (uint)input.Integer()));

    var page = places.FirstOrDefault(place => place.Id == _CodePage) is { Id: _CodePage } own && input.At(own.At).Integer() == _Word ? input.Word() : _Western;
    var result = new List<TextMetadataEntry>();
    foreach (var (id, at) in places)
      if (_NameOf(id) is { } name && Value(at) is { Length: > 0 } value)
        result.Add(new(name, value));
    return result;

    string? Value(long at) {
      switch (input.At(at).Integer() & 0xFFFF) {
        case _Characters:
          var bytes = input.Bytes(input.Integer());
          return (page == _Unicode ? Encoding.Unicode : CodePagesEncodingProvider.Instance.GetEncoding(page) ?? Encoding.UTF8).GetString(bytes).TrimEnd('\0').Trim();
        case _WideCharacters:
          return Encoding.Unicode.GetString(input.Bytes((int)Math.Min(2L * (uint)input.Integer(), input.Length))).TrimEnd('\0').Trim();
        case _Time:
          long ticks = (uint)input.Integer() | (long)input.Integer() << 32;
          return ticks > 0 && ticks < DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks ? DateTime.FromFileTimeUtc(ticks).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : null;
        default:
          return null;
      }
    }
  }
}
