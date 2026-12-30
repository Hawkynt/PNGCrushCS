using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Emf;

internal sealed partial class EmfGdiPlayer {

  private void _DrawTextOrRaster(uint type, ref EmfCursor data, ReadOnlySpan<byte> record) {
    switch (type) {
      case EmfRecord.BitBlt:
      case EmfRecord.StretchBlt:
      case EmfRecord.MaskBlt:
      case EmfRecord.AlphaBlend:
      case EmfRecord.TransparentBlt:
        this._Blit(ref data, record, type);
        break;
      case EmfRecord.PlgBlt:
        this._BlitSkewed(ref data, record);
        break;

      case EmfRecord.StretchDIBits: {
        data.Skip(16);
        var ((x, y), (sourceX, sourceY), (sourceWidth, sourceHeight)) = (data.Point(), data.Point(), data.Point());
        var picture = data;
        data.Skip(16);
        var usage = data.U32();
        var operation = (byte)(data.U32() >> 16);
        var (width, height) = data.Point();
        var image = _HasPicture(picture) ? this._Picture(ref picture, record, usage) : null;

        // The part of a picture stored from the bottom up is counted from there.
        if (image != null && _IsBottomUp(record, 40))
          sourceY = image.Height - sourceY - sourceHeight;
        this._Raster(image, (sourceX, sourceY, sourceWidth, sourceHeight), _Corners(x, y, width, height), operation);
        break;
      }
      case EmfRecord.SetDIBitsToDevice: {
        data.Skip(16);
        var ((x, y), (sourceX, sourceY), (width, height)) = (data.Point(), data.Point(), data.Point());
        var picture = data;
        data.Skip(16);
        var usage = data.U32();
        var (first, count) = (data.U32(), data.U32());
        if (!_HasPicture(picture))
          break;

        var image = this._Lines(ref picture, record, usage, first, count);
        if (_IsBottomUp(record, 40))
          sourceY = image.Height - sourceY - height;

        // The place is mapped, the size is one pixel of the device for each of the picture.
        (x, y) = this._state.World.Then(this._PageToDevice).Apply(x, y);
        var corners = _Corners(Math.Round(x), Math.Round(y), width, height);
        this._Raster(image, (sourceX, sourceY, width, height), corners, EmfRasterPaint.SourceCopy, this._toSurface);
        break;
      }

      case EmfRecord.GradientFill:
        this._Gradient(ref data);
        break;

      default:
        this._DrawText(type, ref data, record);
        break;
    }
  }

  private static bool _HasPicture(EmfCursor fields) {
    fields.Skip(4);
    return fields.I32() != 0;
  }

  /// <summary>Whether a picture's height is above nought, which means that its last row comes first.</summary>
  private static bool _IsBottomUp(ReadOnlySpan<byte> record, int at) {
    var fields = new EmfCursor(record[at..]);
    var header = new EmfCursor(Part(record, fields.U32(), fields.I32()));
    if (header.I32() == 12)
      return true;

    header.Skip(4);
    return header.I32() > 0;
  }

  /// <summary>Reads a picture of which the record holds only some rows.</summary>
  private RawImage _Lines(ref EmfCursor picture, ReadOnlySpan<byte> record, uint usage, uint first, uint count) {
    var fields = picture;
    var header = Part(record, fields.U32(), fields.I32()).ToArray();
    var bits = Part(record, fields.U32(), fields.I32());
    var size = new EmfCursor(header);
    if (header.Length < 40 || size.I32() < 40)
      return this._Picture(ref picture, record, usage);

    size.Skip(4);
    var height = size.I32();
    var rows = Math.Abs((long)height);
    if (first == 0 && count >= rows)
      return this._Picture(ref picture, record, usage);

    if (count == 0 || first + (long)count > rows)
      throw new InvalidDataException($"The metafile draws rows {first} to {first + (long)count} of a picture of {rows}.");

    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height < 0 ? -(int)count : (int)count);
    var part = EmfBitmaps.Decode(header, bits, usage == 1 ? this._state.Palette?.Colours ?? _DefaultPalette : null);
    if (rows * part.Width > EmfPlayer.MaximumPixels)
      throw new InvalidDataException($"The metafile states a picture of {part.Width}x{rows}.");

    // Rows left out stay clear.
    var whole = new byte[part.Width * rows * 4];
    var top = height < 0 ? first : rows - first - count;
    part.PixelData.CopyTo(whole, top * part.Width * 4);
    return new() { Width = part.Width, Height = (int)rows, Format = PixelFormat.Rgba32, PixelData = whole };
  }

  private static (double X, double Y)[] _Corners(double x, double y, double width, double height) => [(x, y), (x + width, y), (x, y + height)];

  private void _Blit(ref EmfCursor data, ReadOnlySpan<byte> record, uint type) {
    data.Skip(16);
    var ((x, y), (width, height)) = (data.Point(), data.Point());
    var operation = data.U32();
    var (sourceX, sourceY) = data.Point();
    var transform = data.Matrix();
    data.Skip(4);
    var usage = data.U32();
    var picture = data;
    data.Skip(16);
    var (sourceWidth, sourceHeight) = type is EmfRecord.BitBlt or EmfRecord.MaskBlt ? (width, height) : data.Point();
    var corners = _Corners(x, y, width, height);
    var blends = type == EmfRecord.AlphaBlend;
    var premultiplied = blends && (operation >> 24 & 1) != 0;
    RawImage? image = null;
    if (_HasPicture(picture)) {
      var header = Part(record, picture.U32(), picture.I32());
      image = EmfBitmaps.Decode(header, Part(record, picture.U32(), picture.I32()), usage == 1 ? this._state.Palette?.Colours ?? _DefaultPalette : null, premultiplied);
      (sourceX, sourceY) = transform.Apply(sourceX, sourceY);
      (sourceWidth, sourceHeight) = transform.ApplyVector(sourceWidth, sourceHeight);
    }

    var source = (sourceX, sourceY, sourceWidth, sourceHeight);
    switch (type) {
      case EmfRecord.AlphaBlend:
        if (image != null)
          this._Raster(_Faded(image, (byte)(operation >> 16)), source, corners, null);
        break;
      case EmfRecord.TransparentBlt:
        if (image != null)
          this._Raster(_Without(image, new((byte)operation, (byte)(operation >> 8), (byte)(operation >> 16), 255)), source, corners, null);
        break;
      case EmfRecord.MaskBlt: {
        var (maskX, maskY) = data.Point();
        usage = data.U32();
        if (!_HasPicture(data)) {
          this._Raster(image, source, corners, (byte)(operation >> 16));
          break;
        }

        // Where the mask is set the lower of two operations is done, elsewhere the upper.
        var mask = this._Picture(ref data, record, usage);
        if (this._Placed(mask, (maskX, maskY, width, height), corners, this._Map, true) is { } chooser)
          this._PaintParallelogram(corners, this._Map, new EmfMaskedPaint(chooser, Operation((byte)(operation >> 16)), Operation((byte)(operation >> 24))));
        break;

        VectorPaint Operation(byte code) => new EmfRasterPaint(code, this._PlainPaintOf(this._state.Brush), image == null ? null : this._Placed(image, source, corners, this._Map, this._state.IsNearest));
      }
      default:
        this._Raster(image, source, corners, (byte)(operation >> 16));
        break;
    }
  }

  private void _BlitSkewed(ref EmfCursor data, ReadOnlySpan<byte> record) {
    data.Skip(16);
    (double X, double Y)[] corners = [data.Point(), data.Point(), data.Point()];
    var ((sourceX, sourceY), (width, height)) = (data.Point(), data.Point());
    data.Skip(28);
    var usage = data.U32();
    if (!_HasPicture(data))
      return;

    var image = this._Picture(ref data, record, usage);
    var (maskX, maskY) = data.Point();
    usage = data.U32();
    if (!_HasPicture(data)) {
      this._Raster(image, (sourceX, sourceY, width, height), corners, EmfRasterPaint.SourceCopy);
      return;
    }

    var mask = this._Picture(ref data, record, usage);
    if (this._Placed(mask, (maskX, maskY, width, height), corners, this._Map, true) is { } chooser
        && this._Placed(image, (sourceX, sourceY, width, height), corners, this._Map, this._state.IsNearest) is { } picture)
      this._PaintParallelogram(corners, this._Map, new EmfMaskedPaint(chooser, new EmfRasterPaint(EmfRasterPaint.SourceCopy, null, picture), new EmfRasterPaint(EmfRasterPaint.Nothing, null, null)));
  }

  /// <summary>Lays part of a picture over a parallelogram.</summary>
  /// <param name="image">The picture, or nothing where the operation needs none.</param>
  /// <param name="source">The part of it.</param>
  /// <param name="corners">Where its upper left, upper right and lower left corners go.</param>
  /// <param name="operation">How it is combined with brush and surface, or nothing to lay it over.</param>
  /// <param name="map">From the coordinates of the corners to the surface.</param>
  private void _Raster(RawImage? image, (double X, double Y, double Width, double Height) source, (double X, double Y)[] corners, byte? operation, Matrix2D? map = null) {
    var place = map ?? this._Map;
    VectorPaint? picture = null;
    if (image != null) {
      picture = this._Placed(image, source, corners, place, this._state.IsNearest);
      if (picture == null)
        return;
    }

    if (operation is not { } code || code == EmfRasterPaint.SourceCopy) {
      if (picture != null)
        this._PaintParallelogram(corners, place, picture);
      return;
    }

    // An operation whose result changes with the source cannot be done without one.
    if (picture == null && (code >> 2 & 0x33) != (code & 0x33) || code == EmfRasterPaint.Nothing)
      return;

    var brush = this._PlainPaintOf(this._state.Brush);
    if (brush == null && (code >> 4) != (code & 0xF))
      return;

    this._PaintParallelogram(corners, place, code == EmfRasterPaint.PatternCopy ? brush! : new EmfRasterPaint(code, brush, picture));
  }

  private VectorPaint? _Placed(RawImage image, (double X, double Y, double Width, double Height) source, (double X, double Y)[] corners, Matrix2D map, bool nearest) {
    if (source.Width == 0 || source.Height == 0)
      return null;

    var toCorners = new Matrix2D(
      (corners[1].X - corners[0].X) / source.Width, (corners[1].Y - corners[0].Y) / source.Width,
      (corners[2].X - corners[0].X) / source.Height, (corners[2].Y - corners[0].Y) / source.Height,
      corners[0].X, corners[0].Y
    );
    return Matrix2D.Translation(-source.X, -source.Y).Then(toCorners).Then(map).Inverse is { } inverse
      ? new EmfImagePaint(image, inverse, EmfWrapMode.Clamp, (source.X, source.Y, source.Width, source.Height), nearest)
      : null;
  }

  private void _PaintParallelogram((double X, double Y)[] corners, Matrix2D map, VectorPaint paint) {
    var path = new EmfPath();
    path.AddPolygon([corners[0], corners[1], (corners[1].X + corners[2].X - corners[0].X, corners[1].Y + corners[2].Y - corners[0].Y), corners[2]]);
    this._Paint(path.Flatten(map), FillRule.NonZero, paint);
  }

  private static RawImage _Faded(RawImage image, byte opacity) {
    if (opacity == 255)
      return image;

    var pixels = image.PixelData[..];
    for (var i = 3; i < pixels.Length; i += 4)
      pixels[i] = (byte)((pixels[i] * opacity + 127) / 255);
    return new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  private static RawImage _Without(RawImage image, Rgba32 colour) {
    var pixels = image.PixelData[..];
    for (var i = 0; i < pixels.Length; i += 4)
      if (pixels[i] == colour.R && pixels[i + 1] == colour.G && pixels[i + 2] == colour.B)
        pixels[i + 3] = 0;
    return new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  private void _Gradient(ref EmfCursor data) {
    data.Skip(16);
    var (corners, figures, mode) = (data.U32(), data.U32(), data.U32());
    if (corners > (uint)(data.Remaining / 16))
      throw new InvalidDataException($"A gradient announces {corners} corners and is too short for them.");

    var points = new ((double X, double Y) At, Rgba32 Colour)[corners];
    for (var i = 0; i < points.Length; ++i)
      points[i] = (data.Point(), new((byte)(data.U16() >> 8), (byte)(data.U16() >> 8), (byte)(data.U16() >> 8), (byte)(data.U16() | 255)));

    for (var i = 0u; i < figures; ++i) {
      var (a, b) = (Corner(ref data), Corner(ref data));
      var path = new EmfPath();
      Matrix2D shares;
      Rgba32 third;
      if (mode == 2) {
        var c = Corner(ref data);
        path.AddPolygon([a.At, b.At, c.At]);
        shares = new(b.At.X - a.At.X, b.At.Y - a.At.Y, c.At.X - a.At.X, c.At.Y - a.At.Y, a.At.X, a.At.Y);
        third = c.Colour;
      } else {
        // From side to side or from top to bottom.
        var (width, height) = (b.At.X - a.At.X, b.At.Y - a.At.Y);
        path.AddRectangle(a.At.X, a.At.Y, width, height);
        shares = mode == 0 ? new(width, 0, 0, height, a.At.X, a.At.Y) : new(0, height, width, 0, a.At.X, a.At.Y);
        if (shares.Then(this._Map).Inverse is { } along)
          this._Paint(path.Flatten(this._Map), FillRule.NonZero, new EmfLinearPaint(along, 0, 1, true, a.Colour, b.Colour, EmfRamp.Even, false));
        continue;
      }

      if (shares.Then(this._Map).Inverse is { } inverse)
        this._Paint(path.Flatten(this._Map), FillRule.NonZero, new EmfBlendPaint(inverse, a.Colour, b.Colour, third));
    }

    return;

    ((double X, double Y) At, Rgba32 Colour) Corner(ref EmfCursor from) {
      var index = from.U32();
      return index < (uint)points.Length ? points[index] : throw new InvalidDataException($"A gradient uses corner {index} of {points.Length}.");
    }
  }
}
