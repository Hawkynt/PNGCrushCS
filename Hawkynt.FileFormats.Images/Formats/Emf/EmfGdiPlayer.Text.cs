using System;
using System.IO;
using System.Text;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

internal sealed partial class EmfGdiPlayer {

  /// <summary>What a text record asks for beyond the text.</summary>
  [Flags]
  private enum _TextOptions : uint {
    FillsBox = 0x2,
    IsClipped = 0x4,
    IsGlyphs = 0x10,
    HasNoBox = 0x100,
    IsBytes = 0x200,
    HasPairs = 0x2000
  }

  private void _DrawText(uint type, ref EmfCursor data, ReadOnlySpan<byte> record) {
    switch (type) {
      case EmfRecord.ExtTextOutA:
      case EmfRecord.ExtTextOutW:
      case EmfRecord.PolyTextOutA:
      case EmfRecord.PolyTextOutW: {
        data.Skip(16);
        var isCompatible = data.U32() == 1;
        data.Skip(8);
        var count = type is EmfRecord.PolyTextOutA or EmfRecord.PolyTextOutW ? data.U32() : 1;
        var isBytes = type is EmfRecord.ExtTextOutA or EmfRecord.PolyTextOutA;
        for (var i = 0u; i < count; ++i)
          this._TextOut(ref data, record, isBytes, isCompatible);
        break;
      }

      case EmfRecord.SmallTextOut: {
        var place = data.Point();
        var count = data.I32();
        var options = (_TextOptions)data.U32();
        var isCompatible = data.U32() == 1;
        data.Skip(8);
        var box = (options & _TextOptions.HasNoBox) == 0 ? _Box(ref data) : null;
        var codes = (options & _TextOptions.IsBytes) != 0 ? EmfFace.Codes(this._state.Font.Decode(data.Bytes(count))) : _Codes(ref data, count, options);
        this._Text(place, codes, null, box, options, isCompatible);
        break;
      }
    }
  }

  private void _TextOut(ref EmfCursor data, ReadOnlySpan<byte> record, bool isBytes, bool isCompatible) {
    var place = data.Point();
    var (count, offset) = (data.I32(), data.U32());
    var options = (_TextOptions)data.U32();
    var box = _Box(ref data);
    var distances = data.U32();
    if (count < 0 || count > record.Length)
      throw new InvalidDataException($"A metafile record announces {count} characters of text and is too short for them.");

    var text = new EmfCursor(Part(record, offset, isBytes ? count : count * 2));
    int[] codes;
    var isOneByOne = true;
    if (isBytes) {
      codes = EmfFace.Codes(this._state.Font.Decode(text.Rest()));
      isOneByOne = codes.Length == count;
    } else
      codes = _Codes(ref text, count, options);

    double[]? steps = null;
    var values = (options & _TextOptions.HasPairs) != 0 ? 2 : 1;
    if (distances != 0 && isOneByOne && count > 0 && distances >= 8 && distances - 8 + (long)count * values * 4 <= record.Length) {
      var given = new EmfCursor(Part(record, distances, count * values * 4));
      steps = new double[count * 2];
      for (var i = 0; i < count; ++i)
        (steps[i * 2], steps[i * 2 + 1]) = (given.I32(), values == 2 ? given.I32() : 0);
    }

    this._Text(place, codes, steps, (options & _TextOptions.HasNoBox) == 0 ? box : null, options, isCompatible);
  }

  /// <summary>Reads text as one code for each of its 16-bit units, so that the distances still belong to them.</summary>
  /// <remarks>The first of two halves of a character takes the whole, and the second is left as nothing.</remarks>
  private static int[] _Codes(ref EmfCursor data, int count, _TextOptions options) {
    if (count < 0 || count > data.Remaining / 2)
      throw new InvalidDataException($"A metafile record announces {count} characters of text and is too short for them.");

    var codes = new int[count];
    for (var i = 0; i < count; ++i)
      codes[i] = data.U16();
    if ((options & _TextOptions.IsGlyphs) == 0)
      for (var i = 0; i + 1 < count; ++i)
        if (char.IsSurrogatePair((char)codes[i], (char)codes[i + 1]))
          (codes[i], codes[i + 1]) = (char.ConvertToUtf32((char)codes[i], (char)codes[++i]), _Missing);

    return codes;
  }

  private const int _Missing = -1;

  /// <summary>Sets a line of text.</summary>
  /// <param name="place">The point the alignment refers to.</param>
  /// <param name="codes">The characters or glyphs.</param>
  /// <param name="steps">How far each moves on, along the line and off it, or nothing for their own widths.</param>
  /// <param name="box">The box to be filled or to clip to.</param>
  /// <param name="options">What is to be done with it.</param>
  /// <param name="isCompatible">Whether the text stays upright whatever the mapping does.</param>
  private void _Text((double X, double Y) place, int[] codes, double[]? steps, EmfPath? box, _TextOptions options, bool isCompatible) {
    var font = this._state.Font;
    var face = font.Face(this._surface.Faces);
    var map = this._Map;
    var height = font.Height == 0 ? 16 : font.Height;
    var em = height < 0 ? -height : height / (face.Ascent + face.Descent);
    var stretch = font.Width > 0 ? font.Width / (face.MeanWidth * em) : 1;

    // The letters follow the mapping, but in the older mode it neither mirrors them nor squeezes them.
    var (rightX, rightY) = map.ApplyVector(1, 0);
    var (downX, downY) = map.ApplyVector(0, 1);
    var (across, down) = (Math.Sqrt(rightX * rightX + rightY * rightY), Math.Sqrt(downX * downX + downY * downY));
    if (across == 0 || down == 0)
      return;

    // It does turn them the other way round where the mapping mirrors one of the axes.
    var isMirrored = isCompatible && map.Determinant < 0;
    var isPlain = Math.Abs(this._state.World.B) + Math.Abs(this._state.World.C) < 1e-9;
    var letters = !isCompatible ? new Matrix2D(rightX, rightY, downX, downY, 0, 0)
      : isPlain ? Matrix2D.Scaling(down, down)
      : isMirrored ? new Matrix2D(rightX, rightY, -downX, -downY, 0, 0)
      : new Matrix2D(rightX, rightY, downX, downY, 0, 0);
    var unit = isCompatible && isPlain ? across / letters.A : 1;

    var turn = _Turn(isMirrored && isPlain ? -font.Escapement : font.Escapement);
    var line = turn.Then(letters);
    var shape = Matrix2D.Scaling(em * stretch, em).Then(isCompatible ? turn : _Turn(font.Orientation)).Then(letters);

    // The way from one letter to the next, in the units of the record.
    var isGlyphs = (options & _TextOptions.IsGlyphs) != 0;
    var places = new (double X, double Y)[codes.Length + 1];
    for (var i = 0; i < codes.Length; ++i) {
      var (dx, dy) = steps != null ? (steps[i * 2] * unit, -steps[i * 2 + 1])
        : codes[i] == _Missing || !isGlyphs && codes[i] < 32 ? default
        : ((isGlyphs ? face.GlyphAdvance(codes[i]) : face.Advance(codes[i])) * em * stretch, 0);
      places[i + 1] = (places[i].X + dx, places[i].Y + dy);
    }

    var align = this._state.TextAlign;
    if ((align & 1) != 0)
      place = this._state.Current;

    var width = places[^1].X;
    var left = (align & 6) switch { 6 => -width / 2, 2 => -width, _ => 0 };
    var baseline = (align & 24) switch { 24 => 0, 8 => -face.Descent * em, _ => face.Ascent * em };
    var (x, y) = map.Apply(place.X, place.Y);
    var (offsetX, offsetY) = line.ApplyVector(left, baseline);
    var start = Matrix2D.Translation(x + offsetX, y + offsetY);

    if ((align & 1) != 0 && (align & 6) != 6 && line.Then(Matrix2D.Translation(x, y)).Then(map.Inverse ?? Matrix2D.Identity) is var back)
      this._state = this._state with { Current = back.Apply((align & 6) == 2 ? -width : width, 0) };

    if (this._isRecording) {
      this._Letters(this._path!, face, codes, places, isGlyphs, shape, line, start);
      return;
    }

    var clip = box != null && (options & _TextOptions.IsClipped) != 0 ? this._MaskOf(box) : null;
    if (box != null && (options & _TextOptions.FillsBox) != 0)
      this._Paint(box.Flatten(map), FillRule.NonZero, VectorPaint.Solid(this._state.BackColour));
    if (this._state.IsOpaque && codes.Length > 0 && (options & _TextOptions.HasNoBox) == 0)
      this._Paint(_Band(0, width, -face.Ascent * em, face.Descent * em).Flatten(line.Then(start)), FillRule.NonZero, VectorPaint.Solid(this._state.BackColour), clip);

    if (codes.Length == 0)
      return;

    var path = new EmfPath();
    this._Letters(path, face, codes, places, isGlyphs, shape, line, start);
    if (font.Underline)
      path.Append(_Band(0, width, (EmfFace.Underline - EmfFace.LineWidth / 2) * em, (EmfFace.Underline + EmfFace.LineWidth / 2) * em), line.Then(start));
    if (font.StrikeOut)
      path.Append(_Band(0, width, (EmfFace.StrikeOut - EmfFace.LineWidth / 2) * em, (EmfFace.StrikeOut + EmfFace.LineWidth / 2) * em), line.Then(start));
    this._Paint(path.Flatten(Matrix2D.Identity), FillRule.NonZero, VectorPaint.Solid(this._state.TextColour), clip);
  }

  private void _Letters(EmfPath path, EmfFace face, int[] codes, (double X, double Y)[] places, bool isGlyphs, Matrix2D shape, Matrix2D line, Matrix2D start) {
    for (var i = 0; i < codes.Length; ++i) {
      if (codes[i] == _Missing || !isGlyphs && codes[i] < 32)
        continue;

      var (x, y) = line.ApplyVector(places[i].X, places[i].Y);
      var at = shape.Then(start).Then(Matrix2D.Translation(x, y));
      if (isGlyphs)
        face.DrawGlyph(path, codes[i], at);
      else
        face.Draw(path, codes[i], at);
    }
  }

  private static Matrix2D _Turn(double tenths) => Matrix2D.Rotation(-tenths * Math.PI / 1800);

  private static EmfPath _Band(double left, double right, double top, double bottom) {
    var path = new EmfPath();
    path.AddRectangle(left, top, right - left, bottom - top);
    return path;
  }
}
