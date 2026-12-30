using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Core.Vector;
using FileFormat.Emf;

namespace FileFormat.OpenDocumentDrawing;

internal sealed partial class OdgRenderer {

  /// <summary>How far, in hundredths of a millimetre, a picture may miss the page's edges and still fill it; programs round.</summary>
  private const double _Tolerance = 2;

  /// <summary>The picture of a page that is nothing but one picture, as the file has it.</summary>
  /// <returns>The picture, or null where the page has to be drawn.</returns>
  public static RawImage? WholePicture(OdgDocument document, int index) {
    var page = document.Pages[index];
    var master = document.MasterOf(page);
    if (master?.Children.Any(_IsShape) == true || _HasGround(document.PageStyles, page) || master != null && _HasGround(document.MasterStyles, master))
      return null;

    if (page.Children.Where(_IsShape).ToArray() is not [{ Name: "draw:frame" or "draw:image" } frame] || frame["draw:transform"] != null || document.IsHidden(frame["draw:layer"]))
      return null;

    var parts = frame.Name == "draw:image" ? [frame] : frame.Children.Where(part => part.Name is not ("" or "svg:title" or "svg:desc")).ToArray();
    if (parts is not [{ Name: "draw:image" } image, ..] || !string.IsNullOrWhiteSpace(image.AllTextBut("office:binary-data")))
      return null;

    var (width, height, _, _, _, _) = document.LayoutOf(page);
    if (Misses("svg:x", 0) || Misses("svg:y", 0) || Misses("svg:width", width) || Misses("svg:height", height))
      return null;

    var style = document.PageStyles.Resolve("graphic", frame["draw:style-name"]);
    var graphic = style.Graphic;
    var isPlain = graphic.GetValueOrDefault("draw:fill") is null or "none"
      && graphic.GetValueOrDefault("draw:stroke") is null or "none"
      && graphic.GetValueOrDefault("draw:shadow") is null or "hidden"
      && graphic.GetValueOrDefault("style:mirror") is null or "none"
      && !_CutsOff(graphic.GetValueOrDefault("fo:clip"))
      && OdgUnits.Percent(graphic.GetValueOrDefault("draw:image-opacity"), 1) >= 1
      && OdgUnits.Percent(graphic.GetValueOrDefault("draw:transparency"), 0) <= 0
      && OdgUnits.Length(graphic.GetValueOrDefault("loext:glow-radius"), 0) <= 0
      && OdgUnits.Length(graphic.GetValueOrDefault("loext:softedge-radius"), 0) <= 0
      && OdgPicture.KeepsColours(style);
    return isPlain && document.DataOf(image) is { } data ? OdgPicture.Read(data) : null;

    bool Misses(string attribute, double expected) => Math.Abs(OdgUnits.Length(frame[attribute], attribute is "svg:x" or "svg:y" ? 0 : -1) - expected) > _Tolerance;
  }

  private static bool _IsShape(OdgNode node) => node.Name.StartsWith("draw:", StringComparison.Ordinal) || node.Name == "dr3d:scene";

  private static bool _HasGround(OdgStyles styles, OdgNode page) => styles.Resolve("drawing-page", page["draw:style-name"]).Page.GetValueOrDefault("draw:fill") is not (null or "none");

  private static bool _CutsOff(string? clip) => clip is not (null or "auto") && clip.Any(character => character is >= '1' and <= '9');

  /// <summary>Lays the small preview of the first page over an empty page of it.</summary>
  public static RawImage Preview(OdgDocument document, RawImage thumbnail) {
    var page = document.Pages[0];
    var (pixelWidth, pixelHeight) = document.SizeOf(page);
    var layout = document.LayoutOf(page);
    var surface = new EmfSurface(pixelWidth, pixelHeight, new(255, 255, 255, 0));
    var painter = new OdgPainter(surface, Matrix2D.Scaling(pixelWidth / layout.Width, pixelHeight / layout.Height));
    painter.Picture(PixelConverter.Convert(thumbnail, PixelFormat.Rgba32), layout.Width, layout.Height, (0, 0, thumbnail.Width, thumbnail.Height), Matrix2D.Identity, 1);
    return surface.ToRawImage();
  }
}
