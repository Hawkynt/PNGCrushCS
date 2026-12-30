using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

/// <summary>Plays the plain records of a metafile.</summary>
/// <remarks>
/// A file with EMF+ records needs these as well: after a record that hands over the drawing, and
/// for the metafiles inside it. Lines are laid through the middle of the pixels their coordinates
/// name, areas from edge to edge, which is how GDI covers pixels.
/// </remarks>
internal sealed partial class EmfGdiPlayer {

  /// <summary>What a save keeps.</summary>
  private sealed record _State {
    public Matrix2D World { get; init; } = Matrix2D.Identity;
    public uint MapMode { get; init; } = 1;
    public (double X, double Y) WindowOrigin { get; init; }
    public (double X, double Y) WindowSize { get; init; } = (1, 1);
    public (double X, double Y) ViewOrigin { get; init; }
    public (double X, double Y) ViewSize { get; init; } = (1, 1);
    public (double X, double Y) BrushOrigin { get; init; }
    public (double X, double Y) Current { get; init; }
    public EmfGdiPen Pen { get; init; } = EmfGdiPen.Plain(_Black);
    public EmfGdiBrush Brush { get; init; } = EmfGdiBrush.Solid(_White);
    public EmfGdiFont Font { get; init; } = EmfGdiFont.Default;
    public EmfGdiPalette? Palette { get; init; }
    public Rgba32 TextColour { get; init; } = _Black;
    public Rgba32 BackColour { get; init; } = _White;
    public bool IsOpaque { get; init; } = true;
    public bool IsWinding { get; init; }
    public bool IsClockwise { get; init; }
    public bool IsNearest { get; init; } = true;
    public uint Rop2 { get; init; } = 13;
    public uint TextAlign { get; init; }
    public double MiterLimit { get; init; } = 10;
    public VectorMask? Meta { get; init; }
    public VectorMask? Clip { get; init; }
  }

  private const uint _StockObject = 0x80000000;
  private const int _MaximumStates = 4096;

  private static readonly Rgba32 _Black = new(0, 0, 0, 255);
  private static readonly Rgba32 _White = new(255, 255, 255, 255);

  private readonly EmfSurface _surface;
  private readonly EmfFrame _frame;
  private readonly Matrix2D _toSurface;
  private readonly Dictionary<uint, object> _objects = [];
  private readonly List<_State> _saved = [];
  private _State _state = new();
  private VectorMask? _confines;

  /// <summary>The path being recorded or waiting to be used, in coordinates of the surface.</summary>
  private EmfPath? _path;

  private bool _isRecording;
  private (VectorMask? Meta, VectorMask? Clip, VectorMask? Both)? _clip;

  public EmfGdiPlayer(EmfSurface surface, EmfFrame frame, Matrix2D toSurface, VectorMask? clip) {
    (this._surface, this._frame, this._toSurface) = (surface, frame, toSurface);
    this._confines = clip;
  }

  /// <summary>Whether anything was drawn.</summary>
  public bool HasDrawn { get; private set; }

  /// <summary>Sets the area outside of which nothing is drawn, whatever the records clip to.</summary>
  /// <remarks>EMF+ sets it each time it hands over the drawing. All else goes on as the last such records left it.</remarks>
  public void Confine(VectorMask? clip) => (this._confines, this._clip) = (clip, null);

  /// <summary>From the coordinates of the records to the surface.</summary>
  private Matrix2D _Map => this._state.World.Then(this._PageToDevice).Then(this._toSurface);

  private Matrix2D _PageToDevice {
    get {
      var state = this._state;
      var (scaleX, scaleY) = (state.ViewSize.X / state.WindowSize.X, state.ViewSize.Y / state.WindowSize.Y);
      return new(scaleX, 0, 0, scaleY, state.ViewOrigin.X - state.WindowOrigin.X * scaleX, state.ViewOrigin.Y - state.WindowOrigin.Y * scaleY);
    }
  }

  private VectorMask? _Clip {
    get {
      if (this._clip is not { } known || known.Meta != this._state.Meta || known.Clip != this._state.Clip)
        this._clip = known = (this._state.Meta, this._state.Clip, this._Within(this._confines, this._Within(this._state.Meta, this._state.Clip)));
      return known.Both;
    }
  }

  private VectorMask? _Within(VectorMask? outer, VectorMask? inner) => this._surface.Combine(outer, inner, EmfCombineMode.Intersect);

  /// <summary>Takes note of what a record makes or throws away, without letting it draw.</summary>
  public void Prepare(uint type, ReadOnlySpan<byte> record) {
    if (type is EmfRecord.CreatePen or EmfRecord.ExtCreatePen or EmfRecord.CreateBrushIndirect or EmfRecord.CreateMonoBrush
        or EmfRecord.CreateDIBPatternBrushPt or EmfRecord.ExtCreateFontIndirectW or EmfRecord.CreatePalette or EmfRecord.DeleteObject)
      this.Play(type, record);
  }

  public void Play(uint type, ReadOnlySpan<byte> record) {
    this._surface.CountRecord();
    var data = new EmfCursor(record);
    switch (type) {
      case EmfRecord.SetWindowOrgEx:
        this._state = this._state with { WindowOrigin = data.Point() };
        break;
      case EmfRecord.SetViewportOrgEx:
        this._state = this._state with { ViewOrigin = data.Point() };
        break;
      case EmfRecord.SetWindowExtEx when this._state.MapMode is 7 or 8:
        this._SetSizes(data.Point(), this._state.ViewSize);
        break;
      case EmfRecord.SetViewportExtEx when this._state.MapMode is 7 or 8:
        this._SetSizes(this._state.WindowSize, data.Point());
        break;
      case EmfRecord.ScaleWindowExtEx when this._state.MapMode is 7 or 8:
        this._SetSizes(_Scaled(this._state.WindowSize, ref data), this._state.ViewSize);
        break;
      case EmfRecord.ScaleViewportExtEx when this._state.MapMode is 7 or 8:
        this._SetSizes(this._state.WindowSize, _Scaled(this._state.ViewSize, ref data));
        break;
      case EmfRecord.SetMapMode:
        this._SetMapMode(data.U32());
        break;
      case EmfRecord.SetWorldTransform:
        this._state = this._state with { World = data.Matrix() };
        break;
      case EmfRecord.ModifyWorldTransform: {
        var matrix = data.Matrix();
        this._state = this._state with {
          World = data.U32() switch {
            1 => Matrix2D.Identity,
            2 => matrix.Then(this._state.World),
            3 => this._state.World.Then(matrix),
            4 => matrix,
            var mode => throw new InvalidDataException($"A transform of the metafile is joined in way {mode}, which does not exist.")
          }
        };
        break;
      }

      case EmfRecord.SaveDC:
        if (this._saved.Count >= _MaximumStates)
          throw new InvalidDataException($"The metafile saves its state more than {_MaximumStates} times without restoring it.");
        this._saved.Add(this._state);
        break;
      case EmfRecord.RestoreDC: {
        var number = data.I32();
        var index = number < 0 ? this._saved.Count + (long)number : number - 1L;
        if (index < 0 || index >= this._saved.Count)
          break;
        this._state = this._saved[(int)index];
        this._saved.RemoveRange((int)index, this._saved.Count - (int)index);
        break;
      }

      case EmfRecord.SetBrushOrgEx:
        this._state = this._state with { BrushOrigin = data.Point() };
        break;
      case EmfRecord.SetBkMode:
        this._state = this._state with { IsOpaque = data.U32() == 2 };
        break;
      case EmfRecord.SetPolyFillMode:
        this._state = this._state with { IsWinding = data.U32() == 2 };
        break;
      case EmfRecord.SetRop2:
        this._state = this._state with { Rop2 = data.U32() };
        break;
      case EmfRecord.SetStretchBltMode:
        this._state = this._state with { IsNearest = data.U32() != 4 };
        break;
      case EmfRecord.SetTextAlign:
        this._state = this._state with { TextAlign = data.U32() };
        break;
      case EmfRecord.SetTextColor:
        this._state = this._state with { TextColour = data.ColorRef() };
        break;
      case EmfRecord.SetBkColor:
        this._state = this._state with { BackColour = data.ColorRef() };
        break;
      case EmfRecord.SetArcDirection:
        this._state = this._state with { IsClockwise = data.U32() == 2 };
        break;
      case EmfRecord.SetMiterLimit: {
        // The structure Windows fills in holds a floating number, the published description a whole one.
        var limit = data.U32();
        var value = limit > 0xFFFF ? BitConverter.UInt32BitsToSingle(limit) : limit;
        this._state = this._state with { MiterLimit = value >= 1 ? value : 10 };
        break;
      }

      case EmfRecord.SelectObject:
        this._Select(data.U32());
        break;
      case EmfRecord.SelectPalette:
        if (this._objects.GetValueOrDefault(data.U32()) is EmfGdiPalette palette)
          this._state = this._state with { Palette = palette };
        break;
      case EmfRecord.DeleteObject:
        this._objects.Remove(data.U32());
        break;
      case EmfRecord.CreatePen:
        this._objects[data.U32()] = EmfGdiPen.Read(ref data);
        break;
      case EmfRecord.ExtCreatePen:
        this._objects[data.U32()] = EmfGdiPen.ReadExtended(ref data, record);
        break;
      case EmfRecord.CreateBrushIndirect:
        this._objects[data.U32()] = EmfGdiBrush.Read(ref data);
        break;
      case EmfRecord.CreateMonoBrush:
      case EmfRecord.CreateDIBPatternBrushPt: {
        var number = data.U32();
        this._objects[number] = EmfGdiBrush.Pattern(this._Picture(ref data, record, data.U32()), type == EmfRecord.CreateMonoBrush);
        break;
      }
      case EmfRecord.ExtCreateFontIndirectW:
        this._objects[data.U32()] = EmfGdiFont.Read(ref data);
        break;
      case EmfRecord.CreatePalette:
        this._objects[data.U32()] = EmfGdiPalette.Read(ref data);
        break;
      case EmfRecord.SetPaletteEntries:
        (this._objects.GetValueOrDefault(data.U32()) as EmfGdiPalette)?.Set(ref data);
        break;
      case EmfRecord.ResizePalette:
        (this._objects.GetValueOrDefault(data.U32()) as EmfGdiPalette)?.Resize(data.U32());
        break;

      case EmfRecord.SetMetaRgn:
        this._state = this._state with { Meta = this._Within(this._state.Meta, this._state.Clip), Clip = null };
        break;
      case EmfRecord.IntersectClipRect:
        this._CombineClip(this._MaskOf(_Box(ref data)), EmfCombineMode.Intersect);
        break;
      case EmfRecord.ExcludeClipRect:
        this._CombineClip(this._MaskOf(_Box(ref data)), EmfCombineMode.Exclude);
        break;
      case EmfRecord.OffsetClipRgn: {
        var (dx, dy) = data.Point();
        (dx, dy) = this._Map.ApplyVector(dx, dy);
        this._state = this._state with { Clip = this._surface.Move(this._state.Clip, dx, dy) };
        break;
      }
      case EmfRecord.ExtSelectClipRgn: {
        var size = data.I32();
        var mode = _RegionMode(data.U32());
        if (size == 0) {
          if (mode == EmfCombineMode.Replace)
            this._state = this._state with { Clip = null };
        } else
          this._CombineClip(this._surface.MaskOf(_Region(data.Bytes(size)).Flatten(this._toSurface), FillRule.NonZero), mode);
        break;
      }
      case EmfRecord.SelectClipPath: {
        var mode = _RegionMode(data.U32());
        if (this._path is { } path)
          this._CombineClip(this._surface.MaskOf(path.Flatten(Matrix2D.Identity), this._FillRule), mode);
        (this._path, this._isRecording) = (null, false);
        break;
      }

      default:
        this._Draw(type, ref data, record);
        break;
    }
  }

  // ---------------------------------------------------------------------------------------------
  // coordinates
  // ---------------------------------------------------------------------------------------------

  private static (double X, double Y) _Scaled((double X, double Y) size, ref EmfCursor data) {
    var (timesX, byX, timesY, byY) = (data.I32(), data.I32(), data.I32(), data.I32());
    return byX == 0 || byY == 0 ? size : (Math.Truncate(size.X * timesX / byX), Math.Truncate(size.Y * timesY / byY));
  }

  private void _SetMapMode(uint mode) {
    // How many units there are to an inch. In all of these y points up.
    var units = mode switch { 2 or 7 => 254, 3 => 2540, 4 => 100, 5 => 1000, 6 => 1440, _ => 0 };
    if (mode is 0 or > 8)
      return;

    this._state = this._state with { MapMode = mode };
    if (mode == 1)
      this._state = this._state with { WindowSize = (1, 1), ViewSize = (1, 1) };
    else if (units != 0)
      this._state = this._state with { WindowSize = (units, units), ViewSize = (this._frame.DpiX, -this._frame.DpiY) };
  }

  private void _SetSizes((double X, double Y) window, (double X, double Y) view) {
    if (window.X == 0 || window.Y == 0 || view.X == 0 || view.Y == 0)
      return;

    if (this._state.MapMode == 7) {
      // Kept in proportion, the larger of the two scales gives way.
      var across = Math.Abs(view.X / window.X) / this._frame.DpiX;
      var down = Math.Abs(view.Y / window.Y) / this._frame.DpiY;
      view = across > down ? (view.X * down / across, view.Y) : (view.X, view.Y * across / down);
    }

    this._state = this._state with { WindowSize = window, ViewSize = view };
  }

  // ---------------------------------------------------------------------------------------------
  // objects
  // ---------------------------------------------------------------------------------------------

  private void _Select(uint number) {
    var chosen = (number & _StockObject) != 0 ? _Stock(number & ~_StockObject) : this._objects.GetValueOrDefault(number);
    this._state = chosen switch {
      EmfGdiPen pen => this._state with { Pen = pen },
      EmfGdiBrush brush => this._state with { Brush = brush },
      EmfGdiFont font => this._state with { Font = font },
      _ => this._state
    };
  }

  private static object? _Stock(uint number) => number switch {
    0 or 18 => EmfGdiBrush.Solid(_White),
    1 => EmfGdiBrush.Solid(new(192, 192, 192, 255)),
    2 => EmfGdiBrush.Solid(new(128, 128, 128, 255)),
    3 => EmfGdiBrush.Solid(new(64, 64, 64, 255)),
    4 => EmfGdiBrush.Solid(_Black),
    5 => EmfGdiBrush.None,
    6 => EmfGdiPen.Plain(_White),
    7 or 19 => EmfGdiPen.Plain(_Black),
    8 => EmfGdiPen.None,
    10 or 11 or 16 => EmfGdiFont.Default with { Height = 12, Kind = 0x30 },
    12 or 13 or 14 or 17 => EmfGdiFont.Default,
    _ => null
  };

  /// <summary>The part of a record that a pair of its fields points at, counted from the record's first byte.</summary>
  public static ReadOnlySpan<byte> Part(ReadOnlySpan<byte> record, uint offset, int size) {
    if (size == 0)
      return default;

    return size > 0 && offset >= 8 && offset - 8 <= (uint)record.Length && size <= record.Length - (int)(offset - 8)
      ? record.Slice((int)(offset - 8), size)
      : throw new InvalidDataException($"A metafile record points at {size} bytes from {offset} on, beyond its end.");
  }

  /// <summary>Reads the four fields that point at a picture's header and pixels, and the picture.</summary>
  private RawImage _Picture(ref EmfCursor data, ReadOnlySpan<byte> record, uint usage) {
    var header = Part(record, data.U32(), data.I32());
    var bits = Part(record, data.U32(), data.I32());
    return EmfBitmaps.Decode(header, bits, usage == 1 ? this._state.Palette?.Colours ?? _DefaultPalette : null);
  }

  /// <summary>The first and last colours of the palette in force where none is chosen.</summary>
  private static readonly Rgba32[] _DefaultPalette = [
    new(0, 0, 0, 255), new(128, 0, 0, 255), new(0, 128, 0, 255), new(128, 128, 0, 255), new(0, 0, 128, 255), new(128, 0, 128, 255), new(0, 128, 128, 255), new(192, 192, 192, 255),
    new(192, 220, 192, 255), new(166, 202, 240, 255), new(255, 251, 240, 255), new(160, 160, 164, 255),
    new(128, 128, 128, 255), new(255, 0, 0, 255), new(0, 255, 0, 255), new(255, 255, 0, 255), new(0, 0, 255, 255), new(255, 0, 255, 255), new(0, 255, 255, 255), new(255, 255, 255, 255)
  ];

  // ---------------------------------------------------------------------------------------------
  // areas
  // ---------------------------------------------------------------------------------------------

  private FillRule _FillRule => this._state.IsWinding ? FillRule.NonZero : FillRule.EvenOdd;

  private VectorMask _MaskOf(EmfPath path) => this._surface.MaskOf(path.Flatten(this._Map), FillRule.NonZero);

  private static EmfPath _Box(ref EmfCursor data) {
    var ((left, top), (right, bottom)) = (data.Point(), data.Point());
    var path = new EmfPath();
    path.AddRectangle(left, top, right - left, bottom - top);
    return path;
  }

  private void _CombineClip(VectorMask? area, EmfCombineMode mode) => this._state = this._state with { Clip = this._surface.Combine(this._state.Clip, area, mode) };

  private static EmfCombineMode _RegionMode(uint mode) => mode switch {
    1 => EmfCombineMode.Intersect,
    2 => EmfCombineMode.Union,
    3 => EmfCombineMode.Xor,
    4 => EmfCombineMode.Exclude,
    5 => EmfCombineMode.Replace,
    _ => throw new InvalidDataException($"The metafile joins clip areas in way {mode}, which does not exist.")
  };

  /// <summary>Reads a region, which is a list of rectangles.</summary>
  private static EmfPath _Region(ReadOnlySpan<byte> bytes) {
    var data = new EmfCursor(bytes);
    var header = data.I32();
    data.Skip(4);
    var count = data.U32();
    data.Skip(20);
    if (header > 32)
      data.Skip(header - 32);
    if (count > (uint)(data.Remaining / 16))
      throw new InvalidDataException($"A region announces {count} rectangles and is too short for them.");

    var path = new EmfPath();
    for (var i = 0u; i < count; ++i) {
      var ((left, top), (right, bottom)) = (data.Point(), data.Point());
      path.AddRectangle(left, top, right - left, bottom - top);
    }

    return path;
  }
}
