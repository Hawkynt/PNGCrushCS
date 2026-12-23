using System;

namespace FileFormat.Codecs.RealVideo;

/// <summary>One reconstructed RealVideo 2 picture and the per-macroblock facts a later picture reads from it.</summary>
/// <remarks>
/// The planes are whole macroblocks across and down: the samples past the picture edge are coded and
/// reconstructed like any others, and FFmpeg's motion compensation clamps to the macroblock-aligned
/// edge, not to the visible one. The motion field is kept on FFmpeg's 8x8 grid, one column wider than
/// the picture: the extra column is the "outside" every predictor reads as zero.
/// </remarks>
internal sealed class Rv20Frame {

  internal Rv20Frame(int width, int height) {
    this.Width = width;
    this.Height = height;
    this.MacroblockWidth = (width + 15) >> 4;
    this.MacroblockHeight = (height + 15) >> 4;
    this.LumaStride = this.MacroblockWidth * 16;
    this.ChromaStride = this.MacroblockWidth * 8;
    this.Luma = new byte[this.LumaStride * this.MacroblockHeight * 16];
    this.Cb = new byte[this.ChromaStride * this.MacroblockHeight * 8];
    this.Cr = new byte[this.Cb.Length];
    this.MotionStride = this.MacroblockWidth * 2 + 1;
    var cells = this.MotionStride * this.MacroblockHeight * 2;
    this.MotionX = new short[cells];
    this.MotionY = new short[cells];
    var macroblocks = this.MacroblockWidth * this.MacroblockHeight;
    this.FourVectors = new bool[macroblocks];
    this.Skipped = new bool[macroblocks];
    this.Quantiser = new byte[macroblocks];
  }

  internal int Width { get; }

  internal int Height { get; }

  internal int MacroblockWidth { get; }

  internal int MacroblockHeight { get; }

  internal int LumaStride { get; }

  internal int ChromaStride { get; }

  internal byte[] Luma { get; }

  internal byte[] Cb { get; }

  internal byte[] Cr { get; }

  /// <summary>Width of the 8x8 motion grid, including the always-zero column past the right edge.</summary>
  internal int MotionStride { get; }

  /// <summary>Forward vector of every 8x8 block, in half samples (the decoded vectors of a P picture).</summary>
  internal short[] MotionX { get; }

  internal short[] MotionY { get; }

  /// <summary>Whether a macroblock was coded with four vectors, which direct mode copies block by block.</summary>
  internal bool[] FourVectors { get; }

  /// <summary>Whether a macroblock was skipped, which turns the loop filter off at its edges.</summary>
  internal bool[] Skipped { get; }

  /// <summary>The quantiser each macroblock ended with, which the loop filter reads.</summary>
  internal byte[] Quantiser { get; }

  /// <summary>Where block <paramref name="block"/> (0–3) of a macroblock sits on the motion grid.</summary>
  internal int MotionIndex(int macroblockX, int macroblockY, int block)
    => (macroblockY * 2 + (block >> 1)) * this.MotionStride + macroblockX * 2 + (block & 1);

  /// <summary>Hands the visible part of the picture out as packed Y, U, V planes.</summary>
  internal FileFormat.Core.RawImage ToImage() => FileFormat.Core.RawImageFactory.FromYuv420P8(
    this.Width, this.Height, this.Luma, this.LumaStride, this.Cb, this.Cr, this.ChromaStride,
    colorInfo: FileFormat.Core.RawImageColorInfo.Bt601Limited);

  internal Rv20Frame Clone() {
    var copy = new Rv20Frame(this.Width, this.Height);
    this.Luma.AsSpan().CopyTo(copy.Luma);
    this.Cb.AsSpan().CopyTo(copy.Cb);
    this.Cr.AsSpan().CopyTo(copy.Cr);
    return copy;
  }
}
