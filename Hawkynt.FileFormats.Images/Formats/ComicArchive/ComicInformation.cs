using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace FileFormat.ComicArchive;

/// <summary>What <c>ComicInfo.xml</c> tells about a comic book, by the schemas of the Anansi Project (MIT).</summary>
internal static class ComicInformation {

  public const string FileName = "ComicInfo.xml";

  private const string _PAGES = "Pages", _PAGE_COUNT = "PageCount";

  /// <summary>The fields of version 2.1 in the order its schema demands. The two about the pages are made from the pages.</summary>
  private static readonly string[] _fields = [
    "Title", "Series", "Number", "Count", "Volume", "AlternateSeries", "AlternateNumber", "AlternateCount", "Summary", "Notes", "Year", "Month", "Day",
    "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator", "Publisher", "Imprint", "Genre", "Tags", "Web", _PAGE_COUNT, "LanguageISO",
    "Format", "BlackAndWhite", "Manga", "Characters", "Teams", "Locations", "ScanInformation", "StoryArc", "StoryArcNumber", "SeriesGroup", "AgeRating",
    _PAGES, "CommunityRating", "MainCharacterOrTeam", "Review", "GTIN"
  ];

  /// <summary>Whether a file of the archive is this one: some programs write its name in small letters, and some put it into a folder.</summary>
  public static bool IsNamed(string member) => member[(member.LastIndexOf('/') + 1)..].Equals(FileName, StringComparison.OrdinalIgnoreCase);

  /// <summary>Reads the fields that have a text. A damaged file tells nothing; the pages can be read without it.</summary>
  public static IReadOnlyDictionary<string, string> Read(byte[] data) {
    try {
      using var reader = XmlReader.Create(new MemoryStream(data, false), new() { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1 << 24 });
      var root = XDocument.Load(reader).Root;
      return root?.Name.LocalName != "ComicInfo" ? new()
        : root.Elements().Where(static e => !e.HasElements && e.Value.Length > 0 && _fields.Contains(e.Name.LocalName))
          .GroupBy(static e => e.Name.LocalName).ToDictionary(static g => g.Key, static g => g.First().Value);
    } catch (XmlException) {
      return new Dictionary<string, string>();
    }
  }

  /// <summary>Writes the fields, and the size of every page.</summary>
  public static byte[] Write(IReadOnlyDictionary<string, string> fields, IReadOnlyList<(int Width, int Height, int Length)> pages) {
    var root = new XElement("ComicInfo");
    foreach (var field in _fields)
      if (field == _PAGE_COUNT)
        root.Add(new XElement(field, pages.Count));
      else if (field == _PAGES)
        root.Add(new XElement(field, pages.Select(static (p, i) => new XElement("Page", new XAttribute("Image", i), new XAttribute("ImageSize", p.Length), new XAttribute("ImageWidth", p.Width), new XAttribute("ImageHeight", p.Height)))));
      else if (fields.TryGetValue(field, out var value))
        root.Add(new XElement(field, string.Concat(value.Where(static c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)))));

    using var result = new MemoryStream();
    using (var writer = XmlWriter.Create(result, new() { Encoding = new System.Text.UTF8Encoding(false), Indent = true, NewLineChars = "\n", CheckCharacters = false }))
      new XDocument(root).Save(writer);
    return result.ToArray();
  }

  /// <summary>The name of a page: its number, with as many digits as the last one has, and at least three.</summary>
  public static string PageName(int index, int count, string extension)
    => (index + 1).ToString(new string('0', Math.Max(3, count.ToString(CultureInfo.InvariantCulture).Length)), CultureInfo.InvariantCulture) + extension;
}
