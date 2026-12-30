using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>An element of a document under the names of <see cref="OdgNames"/>, or a run of text.</summary>
/// <param name="Name">The element's name with its prefix; empty for text.</param>
/// <param name="Text">The characters of a run of text.</param>
internal sealed record OdgNode(string Name, string Text = "") {

  /// <summary>How deep elements may lie in one another; drawing walks them by recursion.</summary>
  private const int _MaximumDepth = 256;

  private const int _MaximumNodes = 8_000_000;

  private static readonly Dictionary<string, string> _NoAttributes = [];

  private Dictionary<string, string>? _attributes;
  private List<OdgNode>? _children;

  public IReadOnlyDictionary<string, string> Attributes => this._attributes ?? _NoAttributes;

  public IReadOnlyList<OdgNode> Children => this._children ?? (IReadOnlyList<OdgNode>)[];

  /// <summary>The value of an attribute, or null where the element has none.</summary>
  public string? this[string attribute] => this._attributes?.GetValueOrDefault(attribute);

  public OdgNode? Child(string name) {
    if (this._children != null)
      foreach (var child in this._children)
        if (child.Name == name)
          return child;

    return null;
  }

  /// <summary>The first element of that name anywhere below this one.</summary>
  public OdgNode? Find(string name) {
    if (this._children != null)
      foreach (var child in this._children)
        if ((child.Name == name ? child : child.Find(name)) is { } found)
          return found;

    return null;
  }

  /// <summary>All the characters below this element.</summary>
  public string AllText() => this.AllTextBut("");

  /// <summary>All the characters below this element, but for those in elements of one name.</summary>
  public string AllTextBut(string name) {
    var text = new StringBuilder();
    _Collect(this, name, text);
    return text.ToString();
  }

  private static void _Collect(OdgNode node, string leftOut, StringBuilder text) {
    text.Append(node.Text);
    foreach (var child in node.Children)
      if (child.Name == "" || child.Name != leftOut)
        _Collect(child, leftOut, text);
  }

  /// <summary>An element with its attributes and what is in it.</summary>
  public static OdgNode OfProperties(string name, Dictionary<string, string> attributes, params OdgNode[] children)
    => new(name) { _attributes = new(attributes, StringComparer.Ordinal), _children = [.. children] };

  /// <summary>An element with its attributes and what is in it.</summary>
  public static OdgNode Of(string name, ReadOnlySpan<(string Name, string Value)> attributes, params OdgNode[] children) {
    var own = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var (attribute, value) in attributes)
      own[attribute] = value;
    return new(name) { _attributes = own, _children = [.. children] };
  }

  /// <summary>An element with one paragraph of text.</summary>
  public static OdgNode OfParagraph(string text) => new("draw:text-box") { _children = [new("text:p") { _children = [new("", text)] }] };

  /// <summary>The same element with other text in some of the elements below it.</summary>
  /// <param name="name">The name of those elements.</param>
  /// <param name="textOf">The text of one of them, or null to leave it.</param>
  public OdgNode With(string name, Func<OdgNode, string?> textOf)
    => this.Name == name && textOf(this) is { } text ? this with { _children = [new("", text)] }
      : this._children == null ? this
      : this with { _children = [.. this._children.Select(child => child.With(name, textOf))] };

  /// <summary>Reads a document. Elements of unknown namespaces are left out with all that is in them.</summary>
  public static OdgNode Read(byte[] data, string part) {
    // StarOffice names a DTD it does not bring along; nothing outside the file is ever fetched.
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
    try {
      using var reader = XmlReader.Create(new MemoryStream(data, false), settings);
      var open = new Stack<OdgNode>();
      OdgNode? root = null;
      var count = 0;
      while (reader.Read())
        switch (reader.NodeType) {
          case XmlNodeType.Element: {
            if (++count > _MaximumNodes || open.Count >= _MaximumDepth)
              throw new InvalidDataException($"{part} has more elements, or deeper ones, than any drawing needs.");

            var isEmpty = reader.IsEmptyElement;
            var node = new OdgNode(OdgNames.Known(reader.NamespaceURI, reader.LocalName) ?? "?");
            while (reader.MoveToNextAttribute())
              if (OdgNames.Known(reader.NamespaceURI, reader.LocalName) is { } name)
                (node._attributes ??= [])[name] = reader.Value;

            if (open.TryPeek(out var parent) && node.Name != "?")
              (parent._children ??= []).Add(node);
            root ??= node;
            if (!isEmpty)
              open.Push(node);
            break;
          }
          case XmlNodeType.EndElement:
            open.Pop();
            break;
          case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
            if (open.TryPeek(out var holder) && ++count <= _MaximumNodes)
              (holder._children ??= []).Add(new("", reader.Value));
            break;
        }

      return root ?? throw new InvalidDataException($"{part} is empty.");
    } catch (XmlException failure) {
      throw new InvalidDataException($"{part} is not well-formed: {failure.Message}", failure);
    }
  }
}
