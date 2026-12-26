using System;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// One reconstructed VC-1 picture as 8-bit 4:2:0 planes, together with the per-macroblock side information
/// later pictures predict from (motion vectors, macroblock types, quantisers).
/// </summary>
/// <remarks>
/// The planes cover whole macroblocks (an even number of macroblock rows, so that each field of an interlaced
/// picture is whole macroblocks too). Field pictures address one field by starting one line down and doubling
/// the line stride, which is why positions into the planes are plain offsets rather than spans.
/// </remarks>
internal sealed class Vc1Picture {

  // Room after the last line for the few samples an interpolation filter may read past it on tiny pictures.
  private const int _PADDING = 64;

  internal Vc1Picture(int macroblockWidth, int macroblockHeight, int macroblockStride, int block8Stride) {
    var alignedHeight = (macroblockHeight + 1) & ~1;
    // Strides padded to a multiple of 64 like FFmpeg's frame buffers: the motion compensation's edge buffer lays the
    // two chroma blocks out side by side at the picture's stride, which needs room for both.
    var lumaStride = ((macroblockWidth * 16) + 63) & ~63;
    this.Linesize = [lumaStride, lumaStride / 2, lumaStride / 2];
    this.Data = [
      new byte[(this.Linesize[0] * alignedHeight * 16) + _PADDING],
      new byte[(this.Linesize[1] * alignedHeight * 8) + _PADDING],
      new byte[(this.Linesize[2] * alignedHeight * 8) + _PADDING],
    ];

    // FFmpeg's picture tables: motion vectors per 8x8 block, and a quantiser and type per macroblock, each with
    // a border in front so that the neighbours of the first row and column read as zero.
    var block8Array = block8Stride * alignedHeight * 2;
    this.MotionVal = [new Vc1MotionField(block8Array), new Vc1MotionField(block8Array)];
    var mvTableSize = ((alignedHeight + 2) * macroblockStride) + 1;
    this.MbType = new(mvTableSize + (2 * macroblockStride) + 1, (2 * macroblockStride) + 1);
    this.QscaleTable = new(mvTableSize + (2 * macroblockStride) + 1, (2 * macroblockStride) + 1);
  }

  /// <summary>The Y, Cb and Cr planes.</summary>
  internal byte[][] Data { get; }

  /// <summary>The line stride of each plane in the frame layout.</summary>
  internal int[] Linesize { get; }

  /// <summary>The forward and backward motion vector of every 8x8 luma block.</summary>
  internal Vc1MotionField[] MotionVal { get; }

  /// <summary>The FFmpeg macroblock type flags of every macroblock (MB_TYPE_*).</summary>
  internal Vc1OffsetArray<uint> MbType { get; }

  /// <summary>The quantiser of every macroblock.</summary>
  internal Vc1OffsetArray<byte> QscaleTable { get; }

  /// <summary>The picture type it was coded as.</summary>
  internal int PictType { get; set; }

  /// <summary>Whether the picture was coded as two field pictures.</summary>
  internal bool FieldPicture { get; set; }

  /// <summary>Whether the picture is interlaced (frame- or field-coded).</summary>
  internal bool Interlaced { get; set; }

  /// <summary>Whether the top field is the first in time.</summary>
  internal bool TopFieldFirst { get; set; }

  /// <summary>Fills all three planes with one value, as FFmpeg paints a stand-in reference picture.</summary>
  internal void Fill(byte luma, byte chroma) {
    Array.Fill(this.Data[0], luma);
    Array.Fill(this.Data[1], chroma);
    Array.Fill(this.Data[2], chroma);
  }
}
