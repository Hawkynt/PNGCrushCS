using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace FileFormat.Visio;

/// <summary>The part that knows the records.</summary>
internal sealed partial class VisioBinary {

  private const uint _ShapeGroup = 0x47, _ShapeShape = 0x48, _ShapeForeign = 0x4E;

  /// <summary>Marks a number in a formula that is a double; others are whole.</summary>
  private const byte _FormulaDouble = 0x20, _FormulaEnd = 0x81, _FormulaWord = 0x62;

  /// <summary>The cells of a style sheet or of a shape, whichever is being read.</summary>
  private VisioCells _Cells => (this._isInStyles ? this._sheet?.Cells : this._shape?.Shape.Cells) ?? new VisioCells();

  private int _Id(VisioCursor input) => this._version == 5 ? (short)input.Word() : input.Integer();

  private static int? _Sheet(int id) => id < 0 ? null : id;

  private void _Read(VisioCursor input, Chunk chunk, int depth) {
    var shape = this._shape;
    switch (chunk.Type) {
      case 0x0C:
        shape?.Data.Clear();
        shape?.Data.Add(input.Bytes(chunk.Length).ToArray());
        break;
      case _Page:
        var below = this._version == 5 ? this._Id(input) : input.Skip(8).Integer();
        if (this._page is { } page && !input.IsOver && below >= 0)
          page.Background = below;
        break;
      case 0x0E when shape != null:
        // Eight bytes that tell nothing go before the characters.
        var characters = input.Skip(8).Bytes(chunk.Length - 8);
        shape.Shape.Text = this._version == 11 ? new(this._Text(characters), false) : new(this._version == 5 ? _WithoutFormats(Encoding.Latin1.GetString(characters), shape.Formats) : Encoding.Latin1.GetString(characters), true);
        break;
      case _Colours:
        int count = input.Skip(2).Byte();
        input.Skip(1);
        this._colours.Clear();
        for (var i = 0; i < count && input.Remaining >= 4; ++i)
          this._colours.Add(_Colour(input).Colour);
        break;
      case 0x19:
        this._Font(input, chunk);
        break;
      case 0xD7:
        this._fonts[chunk.Id] = (Encoding.Unicode.GetString(input.Skip(4).Bytes(64)) is var face && face.IndexOf('\0') is >= 0 and var end ? face[..end] : face, 0);
        break;
      case 0x1F when shape != null:
        shape.Data.Add(input.Bytes(chunk.Length).ToArray());
        shape.IsObject = true;
        break;
      case 0x2C:
        shape?.Names.Clear();
        break;
      case 0x2D when shape != null:
        shape.Names[chunk.Id] = this._Text(input.Bytes(chunk.Length)).TrimEnd('\0');
        break;
      case _NameList:
        this._names.Clear();
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        break;
      case 0x33:
        this._Id(input);
        this._names[chunk.Id] = this._ZeroTerminated(input);
        break;
      case _OldNameIndex or _NameIndex:
        this._NamesOfLevel(input, chunk);
        break;
      case 0x46:
        this._EndShape();
        break;
      case _ShapeGroup or _ShapeShape or _ShapeForeign:
        this._Shape(input, chunk);
        break;
      case 0x4A when this._isInStyles:
        this._sheet = this._document.Sheets[chunk.Id] = new();
        var (line, fill, text) = this._version == 5
          ? (this._Id(input.Skip(10)), this._Id(input), this._Id(input))
          : (input.Skip(0x22).Integer(), input.Skip(4).Integer(), input.Skip(4).Integer());
        (this._sheet.LineSheet, this._sheet.FillSheet, this._sheet.TextSheet) = (_Sheet(line), _Sheet(fill), _Sheet(text));
        break;
      case 0x65:
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        else if (shape != null)
          shape.ChildOrder = this._Order(input, chunk);
        else
          this._pageOrder = this._Order(input, chunk);
        break;
      case 0x66:
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        else if (shape != null)
          shape.FieldOrder = this._Order(input, chunk);
        break;
      case 0x69:
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        else if (shape != null)
          shape.CharacterOrder = this._Order(input, chunk);
        break;
      case 0x6A:
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        else if (shape != null)
          shape.ParagraphOrder = this._Order(input, chunk);
        break;
      case 0x68 or 0x6B or 0x6F when this._version == 5:
        this._OldList(input, chunk, depth);
        break;
      case 0x6C when shape != null:
        shape.Sections.Add(new(chunk.Id, this._Order(input, chunk)));
        if (this._version == 5)
          this._OldList(input, chunk, depth);
        break;
      case 0x83:
        (shape == null ? this._pageChildren : shape.Children)[chunk.Id] = this._Id(input);
        break;
      case 0x85:
        this._Line(input);
        break;
      case 0x86:
        this._Fill(input);
        break;
      case 0x87:
        this._TextBlock(input);
        break;
      case 0x88 or 0x96 or 0x97 when shape != null:
        this._Tabs(input, chunk, shape.Shape);
        break;
      case 0x89 when shape?.Sections is [.., var section]:
        int flags = input.Byte();
        section.Cells = new VisioCells().Set(VisioCell.NoFill, flags & 1).Set(VisioCell.NoLine, flags >> 1 & 1).Set(VisioCell.NoShow, flags >> 2 & 1);
        break;
      case >= 0x8A and <= 0x90 or 0xA5 or 0xA6 or 0xC1 or 0xC3 when shape?.Sections is [.., var current]:
        if (this._Step(input, chunk) is { } step && !input.IsOver)
          current.Steps[chunk.Id] = step;
        break;
      case 0x92:
        this._PageProperties(input);
        break;
      case 0x94:
        this._Characters(input, chunk);
        break;
      case 0x95:
        this._Paragraph(input, chunk);
        break;
      case 0x98 when shape != null:
        Place(VisioCell.ImgOffsetX, VisioCell.ImgOffsetY, VisioCell.ImgWidth, VisioCell.ImgHeight);
        shape.HasPicture = true;
        shape.IsObject |= input.Word() == 2;
        break;
      case 0x9B when shape != null:
        Place(VisioCell.PinX, VisioCell.PinY, VisioCell.Width, VisioCell.Height, VisioCell.LocPinX, VisioCell.LocPinY, VisioCell.Angle);
        shape.Shape.Cells.Set(VisioCell.FlipX, input.Byte()).Set(VisioCell.FlipY, input.Byte());
        break;
      case 0x9C when shape != null:
        Place(VisioCell.TxtPinX, VisioCell.TxtPinY, VisioCell.TxtWidth, VisioCell.TxtHeight, VisioCell.TxtLocPinX, VisioCell.TxtLocPinY, VisioCell.TxtAngle);
        break;
      case 0xA1 when shape != null:
        if (this._Field(input, chunk) is { } field)
          shape.Fields.TryAdd(chunk.Id, field);
        break;
      case 0xA4 when shape != null:
        shape.Shape.Cells.Set(VisioCell.HideText, input.Byte() >> 5 & 1);
        break;
      case 0xA7 when shape != null:
        var length = input.Skip(13).Byte();
        shape.Shape.Cells.Set(VisioCell.LayerMember, 0, this._Text(input.Bytes(this._version == 11 ? 2 * length : length)).TrimEnd('\0'));
        break;
      case 0xA8 when this._page != null:
        var layer = this._page.Layers[chunk.Id] = new();
        var hasColour = input.Skip(8).Byte() != 0xFF;
        var (colour, _) = _Colour(input);
        if (hasColour)
          layer.Set(VisioCell.Color, colour);
        layer.Set(VisioCell.Visible, input.Skip(1).Byte()).Set(VisioCell.Print, input.Byte());
        break;
      case 0xD1 when shape != null:
        if (_Curve(input) is { } curve)
          shape.Curves[chunk.Id] = curve;
        break;
    }

    void Place(params ReadOnlySpan<VisioCell> cells) {
      foreach (var cell in cells)
        shape!.Shape.Cells.Set(cell, input.Cell());
    }
  }

  private void _Shape(VisioCursor input, Chunk chunk) {
    this._EndShape();
    List<int> order = [];
    if (chunk.HasList && this._version != 5) {
      var start = input.Position;
      order = this._Order(input, chunk);
      input.At(start);
    }

    // The sheet for areas and the one for lines changed places after version 5.
    var id = chunk.Id != -1 ? chunk.Id : this._shapeId;
    var parent = this._version == 5 ? this._Id(input.Skip(2)) : input.Skip(10).Integer();
    var (master, masterShape, line, fill, text) = (-1, -1, -1, -1, -1);
    if (this._version == 5)
      (master, masterShape, line, fill, text) = (this._Id(input.Skip(2)), this._Id(input), this._Id(input), this._Id(input), this._Id(input));
    else
      (master, masterShape, fill, line, text) = (input.Skip(4).Integer(), input.Skip(4).Integer(), input.Skip(4).Integer(), input.Skip(4).Integer(), input.Skip(4).Integer());

    var hasMaster = master >= 0 && masterShape >= 0;
    this._shapeId = -1;
    this._shape = new(new() {
      Id = id, Master = hasMaster ? master : null, MasterShape = hasMaster ? masterShape : null, LineSheet = _Sheet(line), FillSheet = _Sheet(fill), TextSheet = _Sheet(text)
    }, chunk.Level, parent) { Order = order };
  }

  private void _PageProperties(VisioCursor input) {
    if (this._page is not { } page)
      return;

    var (width, height) = (input.Cell(), input.Cell());
    if (width > 0 && height > 0)
      page.Cells.Set(VisioCell.PageWidth, width).Set(VisioCell.PageHeight, height);
    page.Cells.Set(VisioCell.ShdwOffsetX, input.Cell()).Set(VisioCell.ShdwOffsetY, input.Cell()).Set(VisioCell.PageScale, input.Cell());
    this._unit = input.Byte();
    var scale = input.Double();
    page.Cells.Set(VisioCell.DrawingScale, Math.Abs(scale) < 1e-6 ? 1 : scale);
  }

  #region names and typefaces

  private string _ZeroTerminated(VisioCursor input) {
    var size = this._version == 11 ? 2 : 1;
    var bytes = new List<byte>();
    while (input.Bytes(size) is var character && character.Length == size && character.ContainsAnyExcept((byte)0))
      foreach (var value in character)
        bytes.Add(value);
    return this._Text(bytes.ToArray());
  }

  private void _NamesOfLevel(VisioCursor input, Chunk chunk) {
    var names = this._namesOfLevel[chunk.Level] = [];
    if (chunk.Type == _OldNameIndex) {
      // Pairs to the end, without a number of them.
      var end = input.Position + (long)(uint)chunk.Length;
      while (input.Position < end && input.Remaining >= 4)
        Take(this._Id(input), this._Id(input));
      return;
    }

    var count = this._version == 5 ? input.Word() : (uint)input.Integer();
    for (var i = 0; i < count && input.Remaining >= 4; ++i) {
      var name = this._Id(input);
      if (this._version != 5)
        input.Skip(4);
      Take(name, this._Id(input));
      if (this._version != 5)
        input.Skip(1);
    }

    void Take(int name, int element) {
      if (this._names.TryGetValue(name, out var found))
        names[element] = found;
    }
  }

  /// <summary>What names of typefaces end in to say which code page they are for.</summary>
  private static readonly (string Ending, int CodePage)[] _Endings = [
    (" CE", 1250), (" Cyrillic", 1251), (" Cyr", 1251), (" CYR", 1251), (" Baltic", 1257), (" Greek", 1253), (" Tur", 1254), (" TUR", 1254), (" Hebrew", 1255), (" Arabic", 1256), (" Thai", 874)
  ];

  private void _Font(VisioCursor input, Chunk chunk) {
    var start = input.Position;
    var set = this._Id(input.Skip(2)) & 0xFF;
    var bytes = input.Bytes(chunk.Length - (input.Position - start));
    var name = Encoding.Latin1.GetString(bytes);
    if (name.IndexOf('\0') is >= 0 and var end)
      name = name[..end];

    var codePage = VisioCodePages.OfCharacterSet(set);
    if (set == 0)
      if (name.StartsWith("GOST", StringComparison.Ordinal))
        codePage = 1251;
      else if (_Endings.FirstOrDefault(one => name.Length > one.Ending.Length && name.EndsWith(one.Ending, StringComparison.Ordinal)) is { Ending: { } ending } known)
        (name, codePage) = (name[..^ending.Length], known.CodePage);
    this._fonts[chunk.Id] = (VisioCodePages.Decode(name, codePage == VisioCodePages.Symbol ? 0 : codePage), codePage);
  }

  #endregion

  #region looks

  /// <summary>Red, green, blue, and how much shines through.</summary>
  private static (int Colour, double Transparency) _Colour(VisioCursor input) {
    var (red, green, blue, alpha) = (input.Byte(), input.Byte(), input.Byte(), input.Byte());
    return (red << 16 | green << 8 | blue, alpha / 255.0);
  }

  private int _ColourAt(int index) => index >= 0 && index < this._colours.Count ? this._colours[index] : 0;

  /// <summary>Two colours with their numbers in the list of colours, which count where neither colour is written.</summary>
  private ((int Colour, double Transparency) First, (int Colour, double Transparency) Second) _Pair(VisioCursor input) {
    var (firstIndex, first, secondIndex, second) = (input.Byte(), _Colour(input), input.Byte(), _Colour(input));
    return first == default && second == default ? ((this._ColourAt(firstIndex), 0), (this._ColourAt(secondIndex), 0)) : (first, second);
  }

  private void _Line(VisioCursor input) {
    var cells = this._Cells.Set(VisioCell.LineWeight, input.Cell());
    int index = input.Byte();
    var (colour, transparency) = this._version == 5 ? (this._ColourAt(index), 0) : _Colour(input);
    cells.Set(VisioCell.LineColor, colour).Set(VisioCell.LineColorTrans, transparency).Set(VisioCell.LinePattern, input.Byte()).Set(VisioCell.Rounding, input.Cell())
      .Set(VisioCell.BeginArrow, input.Skip(1).Byte()).Set(VisioCell.EndArrow, input.Byte()).Set(VisioCell.LineCap, input.Byte());
  }

  private void _Fill(VisioCursor input) {
    var cells = this._Cells;
    if (this._version == 5) {
      cells.Set(VisioCell.FillForegnd, this._ColourAt(input.Byte())).Set(VisioCell.FillBkgnd, this._ColourAt(input.Byte())).Set(VisioCell.FillPattern, input.Byte())
        .Set(VisioCell.FillForegndTrans, 0).Set(VisioCell.FillBkgndTrans, 0)
        .Set(VisioCell.ShdwForegnd, this._ColourAt(input.Byte())).Set(VisioCell.ShdwPattern, input.Skip(1).Byte());
      return;
    }

    var (fore, back) = this._Pair(input);
    cells.Set(VisioCell.FillForegnd, fore.Colour).Set(VisioCell.FillForegndTrans, fore.Transparency).Set(VisioCell.FillBkgnd, back.Colour).Set(VisioCell.FillBkgndTrans, back.Transparency)
      .Set(VisioCell.FillPattern, input.Byte());
    var (shadow, _) = this._Pair(input);
    cells.Set(VisioCell.ShdwForegnd, shadow.Colour).Set(VisioCell.ShdwForegndTrans, shadow.Transparency).Set(VisioCell.ShdwPattern, input.Byte());
    if (this._version == 11)
      cells.Set(VisioCell.ShapeShdwOffsetX, input.Skip(1).Cell()).Set(VisioCell.ShapeShdwOffsetY, input.Cell());
  }

  private void _TextBlock(VisioCursor input) {
    var cells = this._Cells.Set(VisioCell.LeftMargin, input.Cell()).Set(VisioCell.RightMargin, input.Cell()).Set(VisioCell.TopMargin, input.Cell()).Set(VisioCell.BottomMargin, input.Cell())
      .Set(VisioCell.VerticalAlign, input.Byte());

    // Nought and 255 are no ground at all, and the others count from one.
    int ground = input.Byte();
    cells.Set(VisioCell.TextBkgnd, ground is 0 or 255 ? -1 : this._ColourAt(ground - 1));
    if (this._version != 5)
      cells.Set(VisioCell.DefaultTabStop, input.Skip(4).Cell()).Set(VisioCell.TextDirection, input.Skip(12).Byte());
  }

  private void _Characters(VisioCursor input, Chunk chunk) {
    var count = this._version == 5 ? input.Word() : input.Integer();
    var (font, codePage) = this._fonts.GetValueOrDefault(input.Word(), ("", 0));
    int index = input.Byte();
    var (colour, transparency) = this._version == 5 ? (this._ColourAt(index), 0) : _Colour(input);
    var cells = new VisioCells().Set(VisioCell.Color, colour).Set(VisioCell.ColorTrans, transparency).Set(VisioCell.CodePage, codePage)
      .Set(VisioCell.Style, input.Byte() & 15).Set(VisioCell.Case, input.Byte() & 3).Set(VisioCell.Pos, input.Byte() & 3)
      .Set(VisioCell.FontScale, input.Word() / 10000.0).Set(VisioCell.Size, input.Skip(2).Double());
    if (font != "")
      cells.Set(VisioCell.Font, 0, font);
    if (this._version != 5) {
      int more = input.Byte();
      cells.Set(VisioCell.DblUnderline, more & 1).Set(VisioCell.Strikethru, more >> 2 & 1).Set(VisioCell.DoubleStrikethrough, more >> 5 & 1);
    }

    if (this._isInStyles)
      this._sheet?.Characters.Lay(cells);
    else if (this._shape is { } shape)
      (shape.Shape.Characters[chunk.Id], shape.CharacterCounts[chunk.Id]) = (cells, count);
  }

  private void _Paragraph(VisioCursor input, Chunk chunk) {
    var start = input.Position;
    var count = this._version == 5 ? input.Word() : input.Integer();
    var cells = new VisioCells();
    foreach (var cell in (ReadOnlySpan<VisioCell>)[VisioCell.IndFirst, VisioCell.IndLeft, VisioCell.IndRight, VisioCell.SpLine, VisioCell.SpBefore, VisioCell.SpAfter])
      cells.Set(cell, input.Cell());
    cells.Set(VisioCell.HorzAlign, input.Byte());
    if (this._version != 5) {
      cells.Set(VisioCell.Bullet, input.Byte());
      input.Skip(4);
      if (this._version == 11) {
        if (this._fonts.TryGetValue(input.Word(), out var font) && font.Name != "")
          cells.Set(VisioCell.BulletFont, 0, font.Name);
        cells.Set(VisioCell.BulletFontSize, input.Skip(2).Double()).Set(VisioCell.TextPosAfterBullet, input.Cell()).Set(VisioCell.Flags, input.Integer());
        input.Skip(34);
      } else {
        cells.Set(VisioCell.Flags, input.Integer());
        input.Skip(5);
      }

      if (this._Formula(input, input.Position, start + (long)(uint)chunk.Length, 8, 2)) {
        var length = input.Skip(1).Byte();
        cells.Set(VisioCell.BulletStr, 0, this._Text(input.Bytes(this._version == 11 ? 2 * length : length)).TrimEnd('\0'));
      }
    }

    if (this._isInStyles)
      this._sheet?.Paragraphs.Lay(cells);
    else if (this._shape is { } shape)
      (shape.Shape.Paragraphs[chunk.Id], shape.ParagraphCounts[chunk.Id]) = (cells, count);
  }

  private void _Tabs(VisioCursor input, Chunk chunk, VisioShape shape) {
    var count = this._Id(input);
    var stops = new VisioTab[input.Byte()];
    for (var i = 0; i < stops.Length; ++i) {
      stops[i] = new(input.Cell(), input.Byte());
      input.Skip(1);
    }

    if (input.IsOver)
      return;

    shape.Tabs[chunk.Id] = stops;
    shape.TabRuns.Add(new(count, chunk.Id));
  }

  #endregion

  #region outlines

  /// <summary>Looks through the formulas at the end of a record for that of a cell.</summary>
  /// <param name="input">The data, which is behind the head of the formula if there is one.</param>
  /// <param name="from">Where the first formula begins.</param>
  /// <param name="end">Where the record ends.</param>
  /// <param name="cell">The number of the cell.</param>
  /// <param name="kind">The number in front of it, or null for any.</param>
  private bool _Formula(VisioCursor input, long from, long end, int cell, int? kind = null) {
    end = Math.Min(end, input.Length);
    while (from + 6 <= end) {
      long length = (uint)input.At(from).Integer();
      if (length < 6)
        return false;

      var found = input.Byte();
      if (input.Byte() == cell && (kind == null || kind == found))
        return true;
      from += length;
    }

    return false;
  }

  private Step? _Step(VisioCursor input, Chunk chunk) {
    var start = input.Position;
    return chunk.Type switch {
      0x8A => Of(VisioRowType.MoveTo, VisioCell.X, VisioCell.Y),
      0x8B => Of(VisioRowType.LineTo, VisioCell.X, VisioCell.Y),
      0x8C => Of(VisioRowType.ArcTo, VisioCell.X, VisioCell.Y, VisioCell.A),
      0x8D => Of(VisioRowType.InfiniteLine, VisioCell.X, VisioCell.Y, VisioCell.A, VisioCell.B),
      0x8F => Of(VisioRowType.Ellipse, VisioCell.X, VisioCell.Y, VisioCell.A, VisioCell.B, VisioCell.C, VisioCell.D),
      0x90 => Of(VisioRowType.EllipticalArcTo, VisioCell.X, VisioCell.Y, VisioCell.A, VisioCell.B, VisioCell.C, VisioCell.D),
      0xA5 => WithNumbers(Of(VisioRowType.SplineStart, VisioCell.X, VisioCell.Y), VisioCell.A, VisioCell.B, VisioCell.C, VisioCell.D),
      0xA6 => WithNumbers(Of(VisioRowType.SplineKnot, VisioCell.X, VisioCell.Y), VisioCell.A),
      0xC1 => Curved(Of(VisioRowType.PolylineTo, VisioCell.X, VisioCell.Y), 0x8B, 0x30, 2),
      0xC3 => Curved(WithNumbers(Of(VisioRowType.NURBSTo, VisioCell.X, VisioCell.Y), VisioCell.A, VisioCell.B, VisioCell.C, VisioCell.D), 0x8A, 0x50, 6),
      _ => null
    };

    Step Of(VisioRowType type, params ReadOnlySpan<VisioCell> cells) {
      var step = new Step(type, new(), null, null);
      foreach (var cell in cells)
        step.Cells.Set(cell, input.Cell());
      return step;
    }

    // Knots and weights have no unit in front; the degree is one byte.
    Step WithNumbers(Step step, params ReadOnlySpan<VisioCell> cells) {
      foreach (var cell in cells)
        step.Cells.Set(cell, step.Type == VisioRowType.SplineStart && cell == VisioCell.D ? input.Byte() : input.Double());
      return step;
    }

    // The points are in a record of their own, or in the formula of a cell.
    Step Curved(Step step, byte mark, int formulas, int cell) {
      if (input.Skip(1).Byte() == mark)
        return step with { CurveId = input.Skip(3).Integer() };

      // Offsets are counted with the head of the chunk, which is nineteen bytes long.
      var result = this._Formula(input, start + formulas - 19, start + (long)(uint)chunk.Length, cell) ? step with { Curve = _CurveOfFormula(input, cell == 6) } : step with { Type = VisioRowType.LineTo };
      return input.IsOver ? step with { Type = VisioRowType.LineTo } : result;
    }
  }

  /// <summary>The points as the arguments of <c>NURBS</c> or <c>POLYLINE</c>.</summary>
  private static VisioCurve _CurveOfFormula(VisioCursor input, bool hasKnots) {
    var points = new List<(double, double, double, double)>();
    var kind = input.Byte();
    if (hasKnots && kind == 0x8A)
      return _Knotted(input);

    var (last, degree) = (0.0, 0);
    if (hasKnots) {
      last = Number(kind);
      degree = input.Skip(1).Word();
      input.Skip(1);
    }

    int acrossType = input.Word();
    int upType = input.Skip(1).Word();
    for (var type = input.Byte(); type != _FormulaEnd && !input.IsOver; type = input.Byte())
      points.Add((Number(type), Number(input.Byte()), hasKnots ? Number(input.Byte(), true) : 0, hasKnots ? Number(input.Byte(), true) : 1));
    return new(acrossType == 0, upType == 0, points, last, degree);

    double Number(byte type, bool mayBeMissing = false) => type == _FormulaDouble ? input.Double() : !mayBeMissing || type == _FormulaWord ? input.Word() : 0;
  }

  private static VisioCurve _Knotted(VisioCursor input) {
    var (last, degree) = (input.Double(), input.Word());
    var (acrossType, upType) = (input.Byte(), input.Byte());
    var points = new (double, double, double, double)[Math.Clamp(input.Integer(), 0, input.Remaining / 32)];
    for (var i = 0; i < points.Length; ++i)
      points[i] = (input.Double(), input.Double(), input.Double(), input.Double());
    return new(acrossType == 0, upType == 0, points, last, degree);
  }

  /// <summary>The points of a record.</summary>
  private static VisioCurve? _Curve(VisioCursor input) {
    var type = input.Byte();
    input.Skip(15);
    if (type == 0x82)
      return _Knotted(input);
    if (type != 0x80)
      return null;

    var (acrossType, upType) = (input.Byte(), input.Byte());
    var points = new (double, double, double, double)[Math.Clamp(input.Integer(), 0, input.Remaining / 16)];
    for (var i = 0; i < points.Length; ++i)
      points[i] = (input.Double(), input.Double(), 0, 1);
    return new(acrossType == 0, upType == 0, points);
  }

  #endregion

  private VisioField? _Field(VisioCursor input, Chunk chunk) {
    const int text = 232;
    const int unknown = VisioField.UnknownFormat;
    if (this._version == 5) {
      var old = input.Skip(3).Byte();
      return old == text ? new(true, (short)input.Word(), 0, 0, unknown, -1) : new(false, -1, input.Double(), old, unknown, -1);
    }

    var start = input.Position;
    var type = input.Skip(7).Byte();
    if (type == text)
      return new(true, input.Integer(), 0, 0, unknown, input.Skip(6).Integer());

    var number = input.Double();
    var formatName = input.Skip(2).Integer();

    // The format is an argument of the formula, a number and then the function.
    var end = start + (long)(uint)chunk.Length + chunk.Trailer;
    for (long from = start + (this._version == 11 ? 0x36 : 0x24); this._Formula(input, from, end, 2);) {
      var at = input.Position - 6;
      int format = input.Skip(1).Word();
      if (input.Byte() == 0x80 && input.Byte() == 0xC2)
        return new(false, -1, number, type, format, formatName);
      from = at + (long)(uint)input.At(at).Integer();
    }

    return new(false, -1, number, type, unknown, formatName);
  }
}
