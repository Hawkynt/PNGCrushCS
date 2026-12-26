using System;

namespace FileFormat.Codecs.RealVideo6;

/// <summary>One RealVideo 6 picture's planes, padded to whole 16x16 blocks.</summary>
/// <remarks>
/// Coding units cover the picture rounded up to sixteen samples each way, and motion compensation
/// clamps its reads to that padded area rather than to the visible one, so the padding is part of the
/// reference and is kept.
/// </remarks>
internal sealed class Rv60Frame {

  internal Rv60Frame(int width, int height) {
    this.Width = width;
    this.Height = height;
    this.AlignedWidth = (width + 15) & ~15;
    this.AlignedHeight = (height + 15) & ~15;
    this.Luma = new byte[this.AlignedWidth * this.AlignedHeight];
    this.Cb = new byte[this.ChromaStride * (this.AlignedHeight >> 1)];
    this.Cr = new byte[this.ChromaStride * (this.AlignedHeight >> 1)];
  }

  internal int Width { get; }

  internal int Height { get; }

  internal int AlignedWidth { get; }

  internal int AlignedHeight { get; }

  internal int LumaStride => this.AlignedWidth;

  internal int ChromaStride => this.AlignedWidth >> 1;

  internal byte[] Luma { get; }

  internal byte[] Cb { get; }

  internal byte[] Cr { get; }

  internal byte[] Plane(int index) => index switch { 0 => this.Luma, 1 => this.Cb, _ => this.Cr };

  internal int Stride(int index) => index == 0 ? this.LumaStride : this.ChromaStride;

  /// <summary>The visible picture as tightly packed 4:2:0 planes.</summary>
  internal byte[] ToYuv420() {
    var chromaWidth = this.Width >> 1;
    var chromaHeight = this.Height >> 1;
    var result = new byte[this.Width * this.Height + 2 * chromaWidth * chromaHeight];
    var at = 0;
    for (var y = 0; y < this.Height; ++y, at += this.Width)
      this.Luma.AsSpan(y * this.LumaStride, this.Width).CopyTo(result.AsSpan(at));

    foreach (var plane in (byte[][])[this.Cb, this.Cr])
      for (var y = 0; y < chromaHeight; ++y, at += chromaWidth)
        plane.AsSpan(y * this.ChromaStride, chromaWidth).CopyTo(result.AsSpan(at));

    return result;
  }
}
