using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Dng;

/// <summary>A float image the opcodes work on: one or more planes, interleaved, row-major.</summary>
internal sealed class DngStageImage(float[] pixels, int width, int height, int planes) {
  public float[] Pixels { get; set; } = pixels;
  public int Width { get; set; } = width;
  public int Height { get; set; } = height;
  public int Planes { get; } = planes;

  public ref float At(int x, int y, int plane) => ref this.Pixels[(y * this.Width + x) * this.Planes + plane];
}

/// <summary>Parses and applies DNG opcode lists (OpcodeList1, 2 and 3).</summary>
/// <remarks>
/// <para>
/// An opcode list is big-endian whatever the file's byte order: a count, then per opcode its id, the
/// DNG version that introduced it, flags, a byte length and its parameters. List 1 works on the raw
/// samples as stored, list 2 on the linearised image normalised to 0..1 over the active area, and
/// list 3 on the interpolated RGB image; each opcode's area is in the coordinates of its stage.
/// </para>
/// <para>
/// All thirteen opcodes of the specification are carried out: WarpRectilinear (1), WarpFisheye (2),
/// FixVignetteRadial (3), FixBadPixelsConstant (4), FixBadPixelsList (5), TrimBounds (6), MapTable (7),
/// MapPolynomial (8), GainMap (9), DeltaPerRow/Column (10, 11) and ScalePerRow/Column (12, 13). An
/// opcode this reader does not know is skipped when its flags mark it optional and refused by name
/// when they do not, as the specification requires.
/// </para>
/// <para>
/// Sourcing: rung 3, Adobe DNG Specification 1.7.1.0, chapter 7 "Opcode List Processing".
/// </para>
/// </remarks>
internal static class DngOpcodes {

  private const uint _FlagOptional = 1;

  /// <summary>Applies one opcode list to a stage image.</summary>
  /// <exception cref="InvalidDataException">The list is truncated.</exception>
  /// <exception cref="NotSupportedException">A non-optional opcode this reader does not know.</exception>
  public static void Apply(byte[] list, DngStageImage image) {
    if (list.Length < 4)
      return;

    var reader = new Reader(list);
    var count = reader.U32();
    for (var i = 0u; i < count; ++i) {
      var id = reader.U32();
      reader.U32(); // the DNG version that introduced it
      var flags = reader.U32();
      var size = (int)reader.U32();
      var parameters = new Reader(reader.Take(size));
      switch (id) {
        case 1: _WarpRectilinear(parameters, image); break;
        case 2: _WarpFisheye(parameters, image); break;
        case 3: _FixVignetteRadial(parameters, image); break;
        case 4: _FixBadPixelsConstant(parameters, image); break;
        case 5: _FixBadPixelsList(parameters, image); break;
        case 6: _TrimBounds(parameters, image); break;
        case 7: _MapTable(parameters, image); break;
        case 8: _MapPolynomial(parameters, image); break;
        case 9: _GainMap(parameters, image); break;
        case 10 or 11 or 12 or 13: _PerRowOrColumn(id, parameters, image); break;
        default:
          if ((flags & _FlagOptional) == 0)
            throw new NotSupportedException($"DNG opcode {id} is not optional and not one this reader knows.");
          break;
      }
    }
  }

  /// <summary>The ids in a list, for reporting.</summary>
  public static List<uint> Ids(byte[] list) {
    var ids = new List<uint>();
    if (list.Length < 4)
      return ids;

    var reader = new Reader(list);
    var count = reader.U32();
    for (var i = 0u; i < count; ++i) {
      ids.Add(reader.U32());
      reader.U32();
      reader.U32();
      reader.Take((int)reader.U32());
    }

    return ids;
  }

  // ----------------------------------------------------------------------------------------------

  /// <summary>The area spec shared by the pixel opcodes: a rectangle, a plane range and pitches.</summary>
  private readonly record struct Area(int Top, int Left, int Bottom, int Right, int Plane, int Planes, int RowPitch, int ColPitch) {
    public static Area Read(ref Reader r) => new((int)r.U32(), (int)r.U32(), (int)r.U32(), (int)r.U32(), (int)r.U32(), (int)r.U32(), Math.Max(1, (int)r.U32()), Math.Max(1, (int)r.U32()));

    public IEnumerable<(int X, int Y, int P)> Pixels(DngStageImage image) {
      var bottom = Math.Min(this.Bottom, image.Height);
      var right = Math.Min(this.Right, image.Width);
      var lastPlane = Math.Min(this.Plane + this.Planes, image.Planes);
      for (var y = Math.Max(0, this.Top); y < bottom; y += this.RowPitch)
        for (var x = Math.Max(0, this.Left); x < right; x += this.ColPitch)
          for (var p = this.Plane; p < lastPlane; ++p)
            yield return (x, y, p);
    }
  }

  private static void _GainMap(Reader r, DngStageImage image) {
    var area = Area.Read(ref r);
    var pointsV = (int)r.U32();
    var pointsH = (int)r.U32();
    var spacingV = r.F64();
    var spacingH = r.F64();
    var originV = r.F64();
    var originH = r.F64();
    var mapPlanes = (int)r.U32();
    if (pointsV < 1 || pointsH < 1 || mapPlanes < 1 || (long)pointsV * pointsH * mapPlanes * 4 > r.Remaining)
      throw new InvalidDataException("DNG GainMap states more gain samples than it holds.");

    var gains = new float[pointsV * pointsH * mapPlanes];
    for (var i = 0; i < gains.Length; ++i)
      gains[i] = r.F32();

    foreach (var (x, y, p) in area.Pixels(image)) {
      // Map coordinates are fractions of the image, sampled at pixel centres.
      var v = ((y + 0.5) / image.Height - originV) / (spacingV == 0 ? 1 : spacingV);
      var h = ((x + 0.5) / image.Width - originH) / (spacingH == 0 ? 1 : spacingH);
      var plane = Math.Min(p - area.Plane, mapPlanes - 1);
      image.At(x, y, p) *= _Bilinear(gains, pointsV, pointsH, mapPlanes, plane, v, h);
    }
  }

  private static float _Bilinear(float[] grid, int rows, int cols, int planes, int plane, double v, double h) {
    v = Math.Clamp(v, 0, rows - 1);
    h = Math.Clamp(h, 0, cols - 1);
    var r0 = (int)Math.Floor(v);
    var c0 = (int)Math.Floor(h);
    var r1 = Math.Min(r0 + 1, rows - 1);
    var c1 = Math.Min(c0 + 1, cols - 1);
    var fv = v - r0;
    var fh = h - c0;
    float G(int row, int col) => grid[(row * cols + col) * planes + plane];
    var top = G(r0, c0) * (1 - fh) + G(r0, c1) * fh;
    var bottom = G(r1, c0) * (1 - fh) + G(r1, c1) * fh;
    return (float)(top * (1 - fv) + bottom * fv);
  }

  private static void _MapPolynomial(Reader r, DngStageImage image) {
    var area = Area.Read(ref r);
    var degree = (int)r.U32();
    if (degree is < 0 or > 8)
      throw new InvalidDataException($"DNG MapPolynomial of degree {degree}; the specification allows at most 8.");

    var coefficients = new double[degree + 1];
    for (var i = 0; i <= degree; ++i)
      coefficients[i] = r.F64();

    foreach (var (x, y, p) in area.Pixels(image)) {
      ref var value = ref image.At(x, y, p);
      double result = 0, power = 1;
      foreach (var c in coefficients) {
        result += c * power;
        power *= value;
      }
      value = (float)result;
    }
  }

  private static void _MapTable(Reader r, DngStageImage image) {
    var area = Area.Read(ref r);
    var size = (int)r.U32();
    if (size < 1 || size > 65536 || size * 2 > r.Remaining)
      throw new InvalidDataException("DNG MapTable states more entries than it holds.");

    var table = new ushort[size];
    for (var i = 0; i < size; ++i)
      table[i] = r.U16();

    foreach (var (x, y, p) in area.Pixels(image)) {
      ref var value = ref image.At(x, y, p);
      var index = (int)Math.Clamp(Math.Round(value * 65535), 0, size - 1);
      value = table[index] / 65535f;
    }
  }

  private static void _PerRowOrColumn(uint id, Reader r, DngStageImage image) {
    var area = Area.Read(ref r);
    var count = (int)r.U32();
    if (count < 0 || count * 4 > r.Remaining)
      throw new InvalidDataException("DNG per-row/column opcode states more values than it holds.");

    var values = new float[count];
    for (var i = 0; i < count; ++i)
      values[i] = r.F32();

    var byRow = id is 10 or 12;
    var scale = id is 12 or 13;
    foreach (var (x, y, p) in area.Pixels(image)) {
      var index = byRow ? (y - area.Top) / area.RowPitch : (x - area.Left) / area.ColPitch;
      if (index < 0 || index >= count)
        continue;

      ref var value = ref image.At(x, y, p);
      value = scale ? value * values[index] : value + values[index];
    }
  }

  private static void _FixBadPixelsConstant(Reader r, DngStageImage image) {
    var constant = r.U32();
    var phase = (int)r.U32();
    var bad = new List<(int X, int Y)>();
    for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x)
        if (Math.Abs(image.At(x, y, 0) - constant) < 0.5f)
          bad.Add((x, y));

    _Interpolate(image, bad, phase);
  }

  private static void _FixBadPixelsList(Reader r, DngStageImage image) {
    var phase = (int)r.U32();
    var points = (int)r.U32();
    var rects = (int)r.U32();
    if ((long)points * 8 + (long)rects * 16 > r.Remaining)
      throw new InvalidDataException("DNG FixBadPixelsList states more entries than it holds.");

    var bad = new List<(int X, int Y)>();
    for (var i = 0; i < points; ++i) {
      var row = (int)r.U32();
      var col = (int)r.U32();
      bad.Add((col, row));
    }

    for (var i = 0; i < rects; ++i) {
      int top = (int)r.U32(), left = (int)r.U32(), bottom = (int)r.U32(), right = (int)r.U32();
      for (var y = top; y < Math.Min(bottom, image.Height); ++y)
        for (var x = left; x < Math.Min(right, image.Width); ++x)
          bad.Add((x, y));
    }

    _Interpolate(image, bad, phase);
  }

  /// <summary>Replaces each bad photosite by the mean of its good neighbours two sites away, which share its filter colour.</summary>
  private static void _Interpolate(DngStageImage image, List<(int X, int Y)> bad, int phase) {
    _ = phase; // two sites away is the same colour for every Bayer phase
    var isBad = new HashSet<(int, int)>(bad);
    foreach (var (x, y) in bad) {
      if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
        continue;

      for (var p = 0; p < image.Planes; ++p) {
        float sum = 0;
        var n = 0;
        foreach (var (dx, dy) in (ReadOnlySpan<(int, int)>)[(-2, 0), (2, 0), (0, -2), (0, 2), (-2, -2), (2, -2), (-2, 2), (2, 2)]) {
          int nx = x + dx, ny = y + dy;
          if (nx < 0 || ny < 0 || nx >= image.Width || ny >= image.Height || isBad.Contains((nx, ny)))
            continue;
          sum += image.At(nx, ny, p);
          ++n;
        }

        if (n > 0)
          image.At(x, y, p) = sum / n;
      }
    }
  }

  private static void _TrimBounds(Reader r, DngStageImage image) {
    int top = (int)r.U32(), left = (int)r.U32(), bottom = (int)r.U32(), right = (int)r.U32();
    bottom = Math.Min(bottom, image.Height);
    right = Math.Min(right, image.Width);
    if (top < 0 || left < 0 || bottom <= top || right <= left)
      throw new InvalidDataException("DNG TrimBounds states an empty rectangle.");

    var width = right - left;
    var height = bottom - top;
    var trimmed = new float[width * height * image.Planes];
    for (var y = 0; y < height; ++y)
      Array.Copy(image.Pixels, ((top + y) * image.Width + left) * image.Planes, trimmed, y * width * image.Planes, width * image.Planes);

    image.Pixels = trimmed;
    image.Width = width;
    image.Height = height;
  }

  private static void _FixVignetteRadial(Reader r, DngStageImage image) {
    var k = new double[5];
    for (var i = 0; i < 5; ++i)
      k[i] = r.F64();
    var cx = r.F64() * (image.Width - 1);
    var cy = r.F64() * (image.Height - 1);
    var maxDistance = _MaxDistance(image, cx, cy);

    for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x) {
        var dx = (x - cx) / maxDistance;
        var dy = (y - cy) / maxDistance;
        var r2 = dx * dx + dy * dy;
        var gain = 1 + r2 * (k[0] + r2 * (k[1] + r2 * (k[2] + r2 * (k[3] + r2 * k[4]))));
        for (var p = 0; p < image.Planes; ++p)
          image.At(x, y, p) *= (float)gain;
      }
  }

  private static double _MaxDistance(DngStageImage image, double cx, double cy) {
    var dx = Math.Max(cx, image.Width - 1 - cx);
    var dy = Math.Max(cy, image.Height - 1 - cy);
    return Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
  }

  private static void _WarpRectilinear(Reader r, DngStageImage image) {
    var planes = (int)r.U32();
    if (planes < 1 || planes * 6 * 8 + 16 > r.Remaining)
      throw new InvalidDataException("DNG WarpRectilinear states more planes than it holds.");

    var coefficients = new double[planes][];
    for (var p = 0; p < planes; ++p) {
      coefficients[p] = new double[6];
      for (var i = 0; i < 6; ++i)
        coefficients[p][i] = r.F64();
    }

    var cx = r.F64() * (image.Width - 1);
    var cy = r.F64() * (image.Height - 1);
    _Warp(image, cx, cy, (plane, dx, dy) => {
      var k = coefficients[Math.Min(plane, planes - 1)];
      var r2 = dx * dx + dy * dy;
      var radial = k[0] + r2 * (k[1] + r2 * (k[2] + r2 * k[3]));
      var tx = k[4] * 2 * dx * dy + k[5] * (r2 + 2 * dx * dx);
      var ty = k[5] * 2 * dx * dy + k[4] * (r2 + 2 * dy * dy);
      return (radial * dx + tx, radial * dy + ty);
    });
  }

  private static void _WarpFisheye(Reader r, DngStageImage image) {
    var planes = (int)r.U32();
    if (planes < 1 || planes * 4 * 8 + 16 > r.Remaining)
      throw new InvalidDataException("DNG WarpFisheye states more planes than it holds.");

    var coefficients = new double[planes][];
    for (var p = 0; p < planes; ++p) {
      coefficients[p] = new double[4];
      for (var i = 0; i < 4; ++i)
        coefficients[p][i] = r.F64();
    }

    var cx = r.F64() * (image.Width - 1);
    var cy = r.F64() * (image.Height - 1);
    _Warp(image, cx, cy, (plane, dx, dy) => {
      var k = coefficients[Math.Min(plane, planes - 1)];
      var radius = Math.Sqrt(dx * dx + dy * dy);
      if (radius == 0)
        return (0, 0);
      var theta = Math.Atan(radius);
      var t2 = theta * theta;
      var source = k[0] * theta + k[1] * theta * t2 + k[2] * theta * t2 * t2 + k[3] * theta * t2 * t2 * t2;
      return (dx * source / radius, dy * source / radius);
    });
  }

  /// <summary>Resamples each plane from where the model says each output pixel came from, bilinearly.</summary>
  private static void _Warp(DngStageImage image, double cx, double cy, Func<int, double, double, (double X, double Y)> model) {
    var maxDistance = _MaxDistance(image, cx, cy);
    var source = image.Pixels;
    var result = new float[source.Length];
    int w = image.Width, h = image.Height, planes = image.Planes;
    System.Threading.Tasks.Parallel.For(0, h, y => {
      for (var x = 0; x < w; ++x)
        for (var p = 0; p < planes; ++p) {
          var (sx, sy) = model(p, (x - cx) / maxDistance, (y - cy) / maxDistance);
          var fx = Math.Clamp(cx + sx * maxDistance, 0, w - 1);
          var fy = Math.Clamp(cy + sy * maxDistance, 0, h - 1);
          int x0 = (int)fx, y0 = (int)fy;
          int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
          var ax = (float)(fx - x0);
          var ay = (float)(fy - y0);
          float S(int xx, int yy) => source[(yy * w + xx) * planes + p];
          result[(y * w + x) * planes + p] = (S(x0, y0) * (1 - ax) + S(x1, y0) * ax) * (1 - ay) + (S(x0, y1) * (1 - ax) + S(x1, y1) * ax) * ay;
        }
    });
    image.Pixels = result;
  }

  /// <summary>Big-endian cursor over an opcode list.</summary>
  private ref struct Reader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _at;

    public readonly int Remaining => this._data.Length - this._at;

    public ReadOnlySpan<byte> Take(int count) {
      if (count < 0 || count > this.Remaining)
        throw new InvalidDataException("DNG opcode list is truncated.");
      var slice = this._data.Slice(this._at, count);
      this._at += count;
      return slice;
    }

    public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(this.Take(4));
    public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(this.Take(2));
    public float F32() => BinaryPrimitives.ReadSingleBigEndian(this.Take(4));
    public double F64() => BinaryPrimitives.ReadDoubleBigEndian(this.Take(8));
  }
}
