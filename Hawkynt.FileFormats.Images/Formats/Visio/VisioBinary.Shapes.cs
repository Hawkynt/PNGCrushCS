using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileFormat.Visio;

/// <summary>The part that puts shapes, pages and style sheets together from their records.</summary>
internal sealed partial class VisioBinary {

  /// <summary>Stands for the curve of the same row of the master.</summary>
  private const int _CurveOfMaster = -2;

  /// <summary>A row of an outline before its curve is known.</summary>
  private sealed record Step(VisioRowType Type, VisioCells Cells, VisioCurve? Curve, int? CurveId);

  /// <summary>A section of an outline in the making.</summary>
  private sealed class Section(int id, List<int> order) {
    public int Id => id;
    public List<int> Order => order;
    public VisioCells? Cells { get; set; }
    public SortedDictionary<int, Step> Steps { get; } = [];
  }

  /// <summary>A shape in the making: what has an order of its own, or refers to what comes later.</summary>
  private sealed class Draft(VisioShape shape, int level, int parent) {
    public VisioShape Shape => shape;
    public int Level => level;
    public int Parent => parent;
    public List<int> Order { get; init; } = [];
    public List<int> CharacterOrder { get; set; } = [];
    public List<int> ParagraphOrder { get; set; } = [];
    public List<int> FieldOrder { get; set; } = [];
    public List<int> ChildOrder { get; set; } = [];
    public SortedDictionary<int, int> Children { get; } = [];
    public SortedDictionary<int, int> CharacterCounts { get; } = [];
    public SortedDictionary<int, int> ParagraphCounts { get; } = [];
    public SortedDictionary<int, VisioField> Fields { get; } = [];
    public Dictionary<int, string> Names { get; } = [];
    public Dictionary<int, VisioCurve> Curves { get; } = [];
    public List<Section> Sections { get; } = [];
    public List<byte[]> Data { get; } = [];
    public bool IsObject { get; set; }
    public bool HasPicture { get; set; }

    /// <summary>The formats that version 5 has in the text, one for each field.</summary>
    public List<int> Formats { get; } = [];

    /// <summary>The unit of the lengths in fields that do not say theirs.</summary>
    public int Unit { get; set; }
  }

  private readonly Dictionary<int, string> _names = [];
  private readonly Dictionary<int, Dictionary<int, string>> _namesOfLevel = [];
  private readonly Dictionary<int, (string Name, int CodePage)> _fonts = [];
  private readonly List<int> _colours = [];

  /// <summary>The finished shapes of the page, and those of all pages by the shape they became.</summary>
  private readonly List<Draft> _drafts = [];
  private readonly Dictionary<VisioShape, Draft> _all = new(ReferenceEqualityComparer.Instance);

  private readonly SortedDictionary<int, int> _pageChildren = [];
  private List<int> _pageOrder = [];
  private VisioPage? _page;
  private Draft? _shape;
  private VisioSheet? _sheet;
  private int _shapeId, _unit;
  private bool _isInStyles;

  private string _NameOf(int id, int level) => this._namesOfLevel.GetValueOrDefault(level)?.GetValueOrDefault(id) ?? "";

  /// <summary>What a number in the order of a list stands for; everything in its natural order where there is no such list.</summary>
  private static IEnumerable<int> _InOrder<T>(SortedDictionary<int, T> items, List<int> order) {
    var listed = order.Where(items.ContainsKey).Distinct().ToList();
    return listed.Count > 0 ? listed : items.Keys;
  }

  private void _EndLevel(int level) {
    if (this._shape is { } shape && level <= shape.Level)
      this._EndShape();
  }

  private void _EndShape() {
    if (this._shape is not { } draft)
      return;

    this._shape = null;
    var shape = draft.Shape;
    foreach (var id in _InOrder(draft.CharacterCounts, draft.CharacterOrder))
      shape.CharacterRuns.Add(new(draft.CharacterCounts[id], id));
    foreach (var id in _InOrder(draft.ParagraphCounts, draft.ParagraphOrder))
      shape.ParagraphRuns.Add(new(draft.ParagraphCounts[id], id));

    // Sections go by the list of the shape, not by their place in the file; those of masters are often back to front.
    var ranks = new Dictionary<int, int>();
    foreach (var id in draft.Order)
      ranks.TryAdd(id, ranks.Count);
    foreach (var section in draft.Sections.Where(section => section.Cells != null || section.Steps.Count > 0).OrderBy(section => ranks.GetValueOrDefault(section.Id, int.MaxValue))) {
      var geometry = new VisioGeometry();
      geometry.Cells.Lay(section.Cells);
      foreach (var id in _InOrder(section.Steps, section.Order)) {
        var step = section.Steps[id];
        geometry.Rows[geometry.Rows.Count] = new(step.Type, step.Cells) {
          Id = id,
          Curve = step.Curve ?? (step.CurveId is { } number ? draft.Curves.GetValueOrDefault(number) : null),
          IsCurveOfMaster = step.CurveId == _CurveOfMaster
        };
      }

      shape.Geometries[shape.Geometries.Count] = geometry;
    }

    if (draft.Data.Count > 0)
      shape.Foreign = VisioPictures.Of(draft.Data.Count == 1 ? draft.Data[0] : [.. draft.Data.SelectMany(part => part)], draft.IsObject);
    else if (draft.HasPicture)
      shape.Foreign = new([], draft.IsObject);

    draft.Unit = this._unit;
    this._drafts.Add(draft);
    this._all[shape] = draft;
  }

  /// <summary>Puts the shapes of a page into one another.</summary>
  private void _EndPage() {
    if (this._page is not { } page)
      return;

    var byId = new Dictionary<int, Draft>();
    foreach (var draft in this._drafts)
      byId.TryAdd(draft.Shape.Id, draft);

    var children = this._drafts.ToLookup(draft => draft.Parent != draft.Shape.Id && byId.GetValueOrDefault(draft.Parent) is { } parent && !IsBelow(parent, draft) ? parent : null);
    foreach (var draft in this._drafts)
      draft.Shape.Children.AddRange(Sorted(children[draft], draft.Children, draft.ChildOrder));
    page.Shapes.AddRange(Sorted(children[null], this._pageChildren, this._pageOrder));

    this._drafts.Clear();
    this._pageChildren.Clear();
    this._pageOrder = [];
    this._page = null;
    this._unit = 0;

    static IEnumerable<VisioShape> Sorted(IEnumerable<Draft> shapes, SortedDictionary<int, int> ids, List<int> order) {
      var ranks = new Dictionary<int, int>();
      foreach (var number in _InOrder(ids, order))
        ranks.TryAdd(ids[number], ranks.Count);
      return shapes.Select(draft => draft.Shape).OrderBy(shape => ranks.GetValueOrDefault(shape.Id, int.MaxValue));
    }

    // Shapes that are in one another in a ring stay on the page.
    bool IsBelow(Draft candidate, Draft shape) {
      for (var steps = 0; steps < _MaximumDepth; ++steps) {
        if (ReferenceEquals(candidate, shape))
          return true;
        if (byId.GetValueOrDefault(candidate.Parent) is not { } next || ReferenceEquals(next, candidate))
          return false;
        candidate = next;
      }

      return true;
    }
  }

  /// <summary>Writes out the fields, which take from the master what they do not have.</summary>
  private void _Finish() {
    var masters = this._document.Masters.ToDictionary(master => master.Key, master => _Flat(master.Value.Shapes).ToLookup(shape => shape.Id));
    foreach (var draft in this._all.Values) {
      var shape = draft.Shape;
      var below = shape is { Master: { } master, MasterShape: { } number } && masters.GetValueOrDefault(master)?[number].FirstOrDefault() is { } found && !ReferenceEquals(found, shape) ? this._all.GetValueOrDefault(found) : null;
      VisioField[] fallbacks = below == null ? [] : [.. _InOrder(below.Fields, below.FieldOrder).Select(id => below.Fields[id])];
      foreach (var id in _InOrder(draft.Fields, draft.FieldOrder)) {
        var (field, index) = (draft.Fields[id], shape.Fields.Count);
        if (index < draft.Formats.Count)
          field = field with { Format = draft.Formats[index] };
        shape.Fields.Add(field.Show(draft.Names, index < fallbacks.Length ? fallbacks[index] : null, below?.Names, draft.Unit));
      }
    }
  }

  private static IEnumerable<VisioShape> _Flat(List<VisioShape> shapes) => shapes.SelectMany(shape => _Flat(shape.Children).Prepend(shape));

  /// <summary>Takes the formats of fields out of the characters of version 5.</summary>
  /// <remarks>
  /// Three characters follow each mark, the last of them the format counted from the space. That is not
  /// written down anywhere; it holds in all of the files at hand, where the names of the formats say the same.
  /// </remarks>
  private static string _WithoutFormats(string characters, List<int> formats) {
    const int following = 3;
    formats.Clear();
    var result = characters.ToCharArray();
    for (var i = 0; i + following < result.Length; ++i)
      if (result[i] == VisioText.OldField) {
        formats.Add(result[i + following] - ' ');

        // They stay as nothing, because the runs count them.
        result.AsSpan(i + 1, following).Clear();
        i += following;
      }

    return new(result);
  }

  private string _Text(ReadOnlySpan<byte> bytes, int codePage = 0) => this._version == 11 ? Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]) : VisioCodePages.Decode(bytes, codePage);
}
