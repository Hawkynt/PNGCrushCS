using System;
using System.Buffers;
using System.Numerics;
using FileFormat.Core;
using FileFormat.Core.Vector;

namespace FileFormat.Lottie;

/// <summary>What is drawn on: premultiplied colours for a box of dots.</summary>
internal sealed class LottieSurface : IDisposable {

  private readonly Vector4[] _pixels;

  public LottieSurface(LottieBox box) {
    this.Box = box;
    this._pixels = ArrayPool<Vector4>.Shared.Rent(Math.Max(1, box.Width * box.Height));
    Array.Clear(this._pixels, 0, box.Width * box.Height);
  }

  public LottieBox Box { get; }

  /// <summary>The box outside of which nothing has been drawn.</summary>
  public LottieBox Used { get; private set; }

  public void Dispose() => ArrayPool<Vector4>.Shared.Return(this._pixels);

  /// <summary>The dots of a row from some column up to another.</summary>
  public Span<Vector4> Row(int y, int left, int right) => this._pixels.AsSpan((y - this.Box.Top) * this.Box.Width + left - this.Box.Left, right - left);

  /// <summary>Paints what an outline covers.</summary>
  /// <returns>About how much work it was.</returns>
  public long Paint(LottieOutline outline, FillRule rule, LottieBox clip, LottiePaint paint, int blendMode) {
    var colours = paint.Single == null ? new Vector4[Math.Max(0, clip.Width)] : [];
    return LottieRaster.Cover(outline, rule, clip.And(this.Box), (y, left, coverage) => {
      var row = this.Row(y, left, left + coverage.Length);
      if (paint.Single is { } single) {
        var isSolid = blendMode == LottieBlending.Normal && single.W >= 1;
        for (var i = 0; i < row.Length; ++i)
          if (isSolid && coverage[i] >= 1)
            row[i] = single;
          else if (coverage[i] > 0)
            row[i] = LottieBlending.Over(row[i], single * coverage[i], blendMode);
      } else {
        paint.Row(y, left, colours.AsSpan(0, row.Length));
        for (var i = 0; i < row.Length; ++i)
          if (coverage[i] > 0)
            row[i] = LottieBlending.Over(row[i], colours[i] * coverage[i], blendMode);
      }

      this.Used = this.Used.Around(new(left, y, left + row.Length, y + 1));
    });
  }

  /// <summary>Lays another surface over this one.</summary>
  public void Lay(LottieSurface other, LottieBox clip, float opacity, int blendMode) {
    var box = other.Used.And(this.Box).And(clip);
    for (var y = box.Top; y < box.Bottom; ++y) {
      var below = this.Row(y, box.Left, box.Right);
      var above = other.Row(y, box.Left, box.Right);
      for (var i = 0; i < below.Length; ++i)
        if (above[i].W > 0)
          below[i] = LottieBlending.Over(below[i], above[i] * opacity, blendMode);
    }

    if (!box.IsEmpty)
      this.Used = this.Used.Around(box);
  }

  /// <summary>Lays another surface of the same box below this one, moved by some dots.</summary>
  public void LayBelow(LottieSurface other, int across, int down) {
    var moved = new LottieBox(other.Used.Left + across, other.Used.Top + down, other.Used.Right + across, other.Used.Bottom + down).And(this.Box);
    for (var y = moved.Top; y < moved.Bottom; ++y) {
      var above = this.Row(y, moved.Left, moved.Right);
      var below = other.Row(y - down, moved.Left - across, moved.Right - across);
      for (var i = 0; i < above.Length; ++i)
        above[i] += below[i] * (1 - above[i].W);
    }

    this.Used = this.Used.Around(moved);
  }

  /// <summary>Changes every colour that has been drawn.</summary>
  public void Change(Func<Vector4, Vector4> change) {
    for (var y = this.Used.Top; y < this.Used.Bottom; ++y)
      foreach (ref var pixel in this.Row(y, this.Used.Left, this.Used.Right))
        if (pixel.W > 0)
          pixel = change(pixel);
  }

  /// <summary>Leaves of the drawing only what a mask lets through.</summary>
  public void Mask(LottieMaskPlane mask) {
    for (var y = this.Used.Top; y < this.Used.Bottom; ++y) {
      var row = this.Row(y, this.Used.Left, this.Used.Right);
      for (var i = 0; i < row.Length; ++i)
        row[i] *= mask[this.Used.Left + i, y];
    }
  }

  /// <summary>Leaves of the drawing only as much as another one is opaque, or bright, or the opposite.</summary>
  public void Matte(LottieSurface matte, bool byBrightness, bool isInverted) {
    for (var y = this.Used.Top; y < this.Used.Bottom; ++y) {
      var row = this.Row(y, this.Used.Left, this.Used.Right);
      for (var i = 0; i < row.Length; ++i) {
        var x = this.Used.Left + i;
        var other = x >= matte.Used.Left && x < matte.Used.Right && y >= matte.Used.Top && y < matte.Used.Bottom ? matte.Row(y, x, x + 1)[0] : default;
        var share = byBrightness ? 0.2126f * other.X + 0.7152f * other.Y + 0.0722f * other.Z : other.W;
        row[i] *= isInverted ? 1 - share : share;
      }
    }
  }

  /// <summary>Blurs the drawing.</summary>
  /// <param name="across">The standard deviation along the rows, in dots.</param>
  /// <param name="down">The standard deviation along the columns, in dots.</param>
  public void Blur(double across, double down) {
    if (this.Used.IsEmpty)
      return;

    var margin = (int)Math.Ceiling(Math.Max(across, down) * 3) + 2;
    var box = this.Used.Grown(margin).And(this.Box);
    var line = new Vector4[Math.Max(box.Width, box.Height)];
    var other = new Vector4[line.Length];
    if (_BoxOf(across) is > 1 and var width)
      for (var y = this.Used.Top; y < this.Used.Bottom; ++y) {
        var row = this.Row(y, box.Left, box.Right);
        row.CopyTo(line);
        _Blur(ref line, ref other, row.Length, width);
        line.AsSpan(0, row.Length).CopyTo(row);
      }

    if (_BoxOf(down) is > 1 and var height)
      for (var x = box.Left; x < box.Right; ++x) {
        var start = (box.Top - this.Box.Top) * this.Box.Width + x - this.Box.Left;
        for (var i = 0; i < box.Height; ++i)
          line[i] = this._pixels[start + i * this.Box.Width];
        _Blur(ref line, ref other, box.Height, height);
        for (var i = 0; i < box.Height; ++i)
          this._pixels[start + i * this.Box.Width] = line[i];
      }

    this.Used = box;
  }

  /// <summary>How wide each of three boxes is that together come close to a bell curve.</summary>
  private static int _BoxOf(double deviation) => (int)Math.Min(1 << 16, deviation * 3 * Math.Sqrt(2 * Math.PI) / 4 + 0.5);

  private static void _Blur(ref Vector4[] line, ref Vector4[] other, int length, int size) {
    // Boxes of an even size lie between two dots: two of them one to each side, and a wider one in the middle.
    var half = size / 2;
    ReadOnlySpan<(int Before, int After)> boxes = size % 2 == 1 ? [(half, half), (half, half), (half, half)] : [(half, half - 1), (half - 1, half), (half, half)];
    foreach (var (before, after) in boxes) {
      var sum = Vector4.Zero;
      for (var i = 0; i < Math.Min(after, length); ++i)
        sum += line[i];
      var share = 1f / (before + after + 1);
      for (var i = 0; i < length; ++i) {
        if (i + after < length)
          sum += line[i + after];
        if (i - before - 1 >= 0)
          sum -= line[i - before - 1];
        other[i] = Vector4.Max(sum * share, Vector4.Zero);
      }

      (line, other) = (other, line);
    }
  }

  /// <summary>The drawing as a picture.</summary>
  public RawImage ToImage() {
    var pixels = new byte[this.Box.Width * this.Box.Height * 4];
    for (var y = this.Used.Top; y < this.Used.Bottom; ++y) {
      var row = this.Row(y, this.Used.Left, this.Used.Right);
      var at = ((y - this.Box.Top) * this.Box.Width + this.Used.Left - this.Box.Left) * 4;
      foreach (var pixel in row) {
        var alpha = (byte)(Math.Clamp(pixel.W, 0, 1) * 255 + 0.5f);
        if (alpha > 0) {
          var colour = Vector4.Clamp(pixel / pixel.W, Vector4.Zero, Vector4.One) * 255 + new Vector4(0.5f);
          (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)colour.X, (byte)colour.Y, (byte)colour.Z, alpha);
        }

        at += 4;
      }
    }

    return new() { Width = this.Box.Width, Height = this.Box.Height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }
}

/// <summary>How much of each dot of a box is let through.</summary>
internal sealed class LottieMaskPlane {

  private readonly LottieBox _box;
  private readonly float[] _values;

  public LottieMaskPlane(LottieBox box, float value) {
    (this._box, this._values) = (box, new float[box.Width * box.Height]);
    if (value != 0)
      this._values.AsSpan().Fill(value);
  }

  public float this[int x, int y] => this._values[(y - this._box.Top) * this._box.Width + x - this._box.Left];

  /// <summary>What an outline covers.</summary>
  public static (LottieMaskPlane Plane, long Work) Of(LottieOutline outline, FillRule rule, LottieBox box) {
    var result = new LottieMaskPlane(box, 0);
    return (result, LottieRaster.Cover(outline, rule, box, (y, left, coverage) => coverage.CopyTo(result._values.AsSpan((y - box.Top) * box.Width + left - box.Left))));
  }

  /// <summary>Works the other mask, which has the same box, into this one.</summary>
  public void Combine(LottieMaskPlane other, Func<float, float, float> how) {
    for (var i = 0; i < this._values.Length; ++i)
      this._values[i] = how(this._values[i], other._values[i]);
  }
}
