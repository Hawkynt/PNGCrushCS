using System;

namespace FileFormat.Codecs.RealVideo34;

/// <summary>The macroblock type flags FFmpeg's <c>mpegutils.h</c> stores per picture, which RealVideo 3 and 4 consult.</summary>
internal static class Rv34MbFlags {
  internal const int Intra4x4 = 1 << 0;
  internal const int Intra16x16 = 1 << 1;
  internal const int Size16x16 = 1 << 3;
  internal const int Size16x8 = 1 << 4;
  internal const int Size8x16 = 1 << 5;
  internal const int Size8x8 = 1 << 6;
  internal const int Direct2 = 1 << 8;
  internal const int ForwardMv = 1 << 12;
  internal const int BackwardMv = 1 << 13;
  internal const int BidirMv = ForwardMv | BackwardMv;
  internal const int Skip = 1 << 17;
  internal const int SeparateDc = 0x01000000;

  internal static bool IsIntra(int type) => (type & 7) != 0;
}

/// <summary>One decoded RealVideo 3/4 picture: its samples and what later pictures read about it.</summary>
/// <remarks>
/// Planes are stored macroblock-aligned with a margin on every side, so intra prediction may read the row
/// above and the column to the left of the picture as FFmpeg's padded buffers allow. Motion vectors are kept
/// per 8x8 block in FFmpeg's layout — a row stride of one more than twice the macroblock width — because the
/// prediction rules address neighbours by that stride.
/// </remarks>
internal sealed class Rv34Picture {

  internal const int Margin = 16;

  internal Rv34Picture(int width, int height) {
    this.Width = width;
    this.Height = height;
    this.MbWidth = (width + 15) >> 4;
    this.MbHeight = (height + 15) >> 4;

    this.LumaStride = this.MbWidth * 16 + 2 * Margin;
    this.ChromaStride = this.MbWidth * 8 + 2 * Margin;
    this.LumaOrigin = Margin * this.LumaStride + Margin;
    this.ChromaOrigin = Margin * this.ChromaStride + Margin;
    this.Luma = new byte[this.LumaStride * (this.MbHeight * 16 + 2 * Margin)];
    this.Cb = new byte[this.ChromaStride * (this.MbHeight * 8 + 2 * Margin)];
    this.Cr = new byte[this.ChromaStride * (this.MbHeight * 8 + 2 * Margin)];

    var macroblocks = this.MbWidth * this.MbHeight;
    this.MbType = new int[macroblocks];
    this.Qscale = new byte[macroblocks];

    this.B8Stride = this.MbWidth * 2 + 1;
    this.MotionOrigin = this.B8Stride + 1;
    var vectors = this.B8Stride * (this.MbHeight * 2 + 1) + 2;
    this.MotionX = [new short[vectors], new short[vectors]];
    this.MotionY = [new short[vectors], new short[vectors]];
  }

  internal int Width { get; }
  internal int Height { get; }
  internal int MbWidth { get; }
  internal int MbHeight { get; }

  internal byte[] Luma { get; }
  internal byte[] Cb { get; }
  internal byte[] Cr { get; }
  internal int LumaStride { get; }
  internal int ChromaStride { get; }
  internal int LumaOrigin { get; }
  internal int ChromaOrigin { get; }

  /// <summary>FFmpeg-style type flags per macroblock, raster order.</summary>
  internal int[] MbType { get; }

  /// <summary>The quantiser each macroblock was coded with.</summary>
  internal byte[] Qscale { get; }

  internal int B8Stride { get; }
  internal int MotionOrigin { get; }

  /// <summary>Forward [0] and backward [1] vectors per 8x8 block, horizontal component.</summary>
  internal short[][] MotionX { get; }

  /// <summary>Forward [0] and backward [1] vectors per 8x8 block, vertical component.</summary>
  internal short[][] MotionY { get; }

  /// <summary>Whether this picture is coded as a B picture.</summary>
  internal bool IsBidirectional { get; set; }

  /// <summary>The 13-bit timestamp its slices state.</summary>
  internal int Pts { get; set; }

  internal void Fill(byte value) {
    Array.Fill(this.Luma, value);
    Array.Fill(this.Cb, value);
    Array.Fill(this.Cr, value);
  }

  /// <summary>The visible picture as planar 4:2:0, chroma rounded up as FFmpeg's yuv420p is.</summary>
  internal byte[] ToYuv420() {
    var chromaWidth = (this.Width + 1) >> 1;
    var chromaHeight = (this.Height + 1) >> 1;
    var output = new byte[this.Width * this.Height + 2 * chromaWidth * chromaHeight];
    var at = 0;
    for (var y = 0; y < this.Height; ++y, at += this.Width)
      this.Luma.AsSpan(this.LumaOrigin + y * this.LumaStride, this.Width).CopyTo(output.AsSpan(at));
    foreach (var plane in new[] { this.Cb, this.Cr })
      for (var y = 0; y < chromaHeight; ++y, at += chromaWidth)
        plane.AsSpan(this.ChromaOrigin + y * this.ChromaStride, chromaWidth).CopyTo(output.AsSpan(at));
    return output;
  }
}
