using System;
using System.Collections.Generic;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Lottie;

/// <summary>A picture an animation uses, also at smaller sizes, which are made when they are needed.</summary>
internal sealed class LottiePicture {

  /// <summary>One size of the picture.</summary>
  internal sealed class Size(int width, int height, int shrunk, Func<int, int, Vector4> read) {
    public int Width => width;
    public int Height => height;

    /// <summary>How many dots of the picture one of these stands for, along each side.</summary>
    public int Shrunk => shrunk;

    public Vector4 Read(int x, int y) => read(Math.Clamp(x, 0, width - 1), Math.Clamp(y, 0, height - 1));

    /// <summary>The colour at a place; whole numbers are the middles of the dots.</summary>
    public Vector4 At(double x, double y) {
      (x, y) = (Math.Clamp(x, 0, width - 1), Math.Clamp(y, 0, height - 1));
      var (left, top) = ((int)x, (int)y);
      var (across, down) = ((float)(x - left), (float)(y - top));
      if (across < 1e-4f && down < 1e-4f)
        return this.Read(left, top);

      return Vector4.Lerp(
        Vector4.Lerp(this.Read(left, top), this.Read(left + 1, top), across),
        Vector4.Lerp(this.Read(left, top + 1), this.Read(left + 1, top + 1), across),
        down
      );
    }
  }

  private readonly List<Size> _sizes = [];

  public LottiePicture(RawImage image) {
    this.Image = image;
    var pixels = (image.Format == PixelFormat.Rgba32 ? image : PixelConverter.Convert(image, PixelFormat.Rgba32)).PixelData;
    this._sizes.Add(new(image.Width, image.Height, 1, (x, y) => {
      var at = (y * image.Width + x) * 4;
      var alpha = pixels[at + 3] / 255f;
      return new(pixels[at] / 255f * alpha, pixels[at + 1] / 255f * alpha, pixels[at + 2] / 255f * alpha, alpha);
    }));
  }

  /// <summary>The picture as it was found.</summary>
  public RawImage Image { get; }

  public int Width => this.Image.Width;
  public int Height => this.Image.Height;

  /// <summary>The size to look at where so many dots of the picture fall on one.</summary>
  public Size Level(double shrunk) {
    var level = shrunk >= 2 && double.IsFinite(shrunk) ? (int)Math.Log2(shrunk) : 0;
    while (this._sizes.Count <= level && (this._sizes[^1].Width > 1 || this._sizes[^1].Height > 1)) {
      var larger = this._sizes[^1];
      var (width, height) = ((larger.Width + 1) / 2, (larger.Height + 1) / 2);
      var pixels = new Vector4[width * height];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          pixels[y * width + x] = (larger.Read(2 * x, 2 * y) + larger.Read(2 * x + 1, 2 * y) + larger.Read(2 * x, 2 * y + 1) + larger.Read(2 * x + 1, 2 * y + 1)) * 0.25f;
      this._sizes.Add(new(width, height, larger.Shrunk * 2, (x, y) => pixels[y * width + x]));
    }

    return this._sizes[Math.Min(level, this._sizes.Count - 1)];
  }
}
