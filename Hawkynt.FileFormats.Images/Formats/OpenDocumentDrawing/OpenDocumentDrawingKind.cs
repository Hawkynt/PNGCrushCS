namespace FileFormat.OpenDocumentDrawing;

/// <summary>The kinds of drawing files, which differ in how the same content is packed and named.</summary>
public enum OpenDocumentDrawingKind {

  /// <summary>An OpenDocument drawing in a ZIP package (<c>.odg</c>).</summary>
  Drawing,

  /// <summary>A template for such drawings (<c>.otg</c>).</summary>
  Template,

  /// <summary>An OpenDocument drawing as one plain XML file (<c>.fodg</c>).</summary>
  Flat,

  /// <summary>A drawing of StarOffice 6 and OpenOffice.org 1.x (<c>.sxd</c>), or a template for one (<c>.std</c>).</summary>
  /// <remarks>The two only differ in the extension: LibreOffice refuses a file with the media type meant for templates.</remarks>
  StarOffice
}
