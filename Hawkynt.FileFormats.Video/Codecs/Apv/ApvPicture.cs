using System;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// The reconstructed component samples of one APV frame, at the frame's own bit depth.
/// </summary>
/// <remarks>
/// Planes rather than packed pixels, because that is what the decoding process of RFC 9924, 6
/// produces and what a comparison against another decoder has to be made on. The planes are as large
/// as the coded picture — a whole number of 16x16 macroblocks — and <see cref="Width"/> and
/// <see cref="Height"/> are the cropping rectangle of 6, applied when the picture is handed out.
/// </remarks>
internal sealed class ApvPicture {

  /// <summary>
  /// The most samples a picture may hold, all planes together: 2^29, a gigabyte of sixteen-bit
  /// samples. An 8K 4:4:4:4 frame is a quarter of it; anything larger is refused before allocating.
  /// </summary>
  private const long _MAXIMUM_SAMPLES = 1L << 29;

  internal required int Width { get; init; }
  internal required int Height { get; init; }
  internal required int ChromaFormatIdc { get; init; }
  internal required int BitDepth { get; init; }

  /// <summary>The coded width, a multiple of 16.</summary>
  internal required int CodedWidth { get; init; }

  /// <summary>The coded height, a multiple of 16.</summary>
  internal required int CodedHeight { get; init; }

  internal required ushort[][] Planes { get; init; }

  internal int ComponentCount => this.Planes.Length;

  /// <summary>log2(SubWidthC) of a component.</summary>
  internal int HorizontalShift(int component) => component == 0 || this.ChromaFormatIdc != 2 ? 0 : 1;

  /// <summary>The coded width of a component's plane, its stride.</summary>
  internal int Stride(int component) => this.CodedWidth >> this.HorizontalShift(component);

  /// <summary>The visible width of a component, FrameWidthInSamplesC for chroma.</summary>
  internal int VisibleWidth(int component) => this.Width >> this.HorizontalShift(component);

  internal static long SampleCount(int width, int height, int chromaFormatIdc) {
    var codedWidth = ((long)width + 15) / 16 * 16;
    var codedHeight = ((long)height + 15) / 16 * 16;
    var luma = codedWidth * codedHeight;
    return chromaFormatIdc switch {
      0 => luma,
      2 => luma * 2,
      3 => luma * 3,
      _ => luma * 4,
    };
  }

  internal static ApvPicture Allocate(int width, int height, int chromaFormatIdc, int bitDepth) {
    var samples = SampleCount(width, height, chromaFormatIdc);
    if (samples > _MAXIMUM_SAMPLES)
      throw new NotSupportedException(
        $"An APV frame of {width}x{height} would need {samples} samples, more than the {_MAXIMUM_SAMPLES} this decoder allocates for one picture.");

    var codedWidth = (width + 15) / 16 * 16;
    var codedHeight = (height + 15) / 16 * 16;
    var components = ApvFrameHeader.ComponentsOf(chromaFormatIdc);
    var planes = new ushort[components][];
    for (var c = 0; c < components; ++c) {
      var planeWidth = c == 0 || chromaFormatIdc != 2 ? codedWidth : codedWidth / 2;
      planes[c] = new ushort[planeWidth * codedHeight];
    }

    return new() {
      Width = width, Height = height, ChromaFormatIdc = chromaFormatIdc, BitDepth = bitDepth,
      CodedWidth = codedWidth, CodedHeight = codedHeight, Planes = planes,
    };
  }

  /// <summary>
  /// The visible samples of one component, row after row, with nothing between rows — the layout of
  /// one plane of FFmpeg's planar raw video.
  /// </summary>
  internal ushort[] Cropped(int component) {
    var width = this.VisibleWidth(component);
    var stride = this.Stride(component);
    var result = new ushort[width * this.Height];
    for (var y = 0; y < this.Height; ++y)
      this.Planes[component].AsSpan(y * stride, width).CopyTo(result.AsSpan(y * width));

    return result;
  }

  /// <summary>
  /// The visible picture as FFmpeg's planar raw video lays it out: each component's cropped plane in
  /// turn, sixteen-bit little-endian samples. This is the byte string <c>-f rawvideo</c> writes for
  /// gray1x, yuv422p1x, yuv444p1x and yuva444p1x.
  /// </summary>
  internal byte[] ToPlanarLittleEndian() {
    var total = 0L;
    for (var c = 0; c < this.ComponentCount; ++c)
      total += (long)this.VisibleWidth(c) * this.Height * 2;

    if (total > int.MaxValue)
      throw new InvalidDataException("An APV picture is too large to hand out as one array.");

    var bytes = new byte[total];
    var at = 0;
    for (var c = 0; c < this.ComponentCount; ++c)
      foreach (var sample in this.Cropped(c)) {
        bytes[at++] = (byte)sample;
        bytes[at++] = (byte)(sample >> 8);
      }

    return bytes;
  }
}
