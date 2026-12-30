using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Visio.Tests;

/// <summary>The drawings the tests share.</summary>
internal static class VisioFixtures {

  public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "VisioFixtures");

  public static byte[] Bytes(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

  public static IEnumerable<string> Drawings => Directory.GetFiles(Folder).Select(path => Path.GetFileName(path)!).Where(name => Path.GetExtension(name) is not (".png" or ".txt")).Order(StringComparer.Ordinal);

  public static VisioFile Open(string name) => VisioReader.FromBytes(Bytes(name));

  /// <summary>A drawing in one XML file with a page of 4 by 2 inches, 384 by 192 pixels.</summary>
  public static byte[] Page(string shapes, string styles = "", string more = "", string page = "", string pages = "", string layers = "") => Encoding.UTF8.GetBytes($"""
    <?xml version="1.0" encoding="utf-8"?>
    <VisioDocument xmlns="http://schemas.microsoft.com/visio/2003/core">{more}
    <StyleSheets><StyleSheet ID="0" NameU="No Style"><Line><LineWeight>0.01</LineWeight><LineColor>0</LineColor><LinePattern>1</LinePattern></Line><Fill><FillForegnd>1</FillForegnd><FillPattern>1</FillPattern></Fill></StyleSheet>{styles}</StyleSheets>
    <Pages><Page ID="0" NameU="First" {page}><PageSheet><PageProps><PageWidth>4</PageWidth><PageHeight>2</PageHeight><PageScale>1</PageScale><DrawingScale>1</DrawingScale></PageProps>{layers}</PageSheet><Shapes>{shapes}</Shapes></Page>{pages}</Pages></VisioDocument>
    """);

  /// <summary>A shape without a line, whose middle lies at a place of the page, in inches from the lower left.</summary>
  public static string Shape(double x, double y, double width, double height, string geometry, string cells = "", string attributes = "", string place = "", int id = 1) => FormattableString.Invariant($"""
    <Shape ID="{id}" Type="Shape" LineStyle="0" FillStyle="0" TextStyle="0" {attributes}><XForm><PinX>{x}</PinX><PinY>{y}</PinY><Width>{width}</Width><Height>{height}</Height><LocPinX>{width / 2}</LocPinX><LocPinY>{height / 2}</LocPinY>{place}</XForm><Line><LinePattern>0</LinePattern></Line>{cells}<Geom IX="0">{geometry}</Geom></Shape>
    """);

  /// <summary>Straight lines from corner to corner.</summary>
  public static string Lines(params (double X, double Y)[] corners) => string.Concat(corners.Select((corner, i) => FormattableString.Invariant($"<{(i == 0 ? "MoveTo" : "LineTo")} IX=\"{i + 1}\"><X>{corner.X}</X><Y>{corner.Y}</Y></{(i == 0 ? "MoveTo" : "LineTo")}>")));

  public static string Box(double width, double height) => Lines((0, 0), (width, 0), (width, height), (0, height), (0, 0));

  public static string Red => "<Fill><FillForegnd>#cc0000</FillForegnd><FillPattern>1</FillPattern></Fill>";
}
