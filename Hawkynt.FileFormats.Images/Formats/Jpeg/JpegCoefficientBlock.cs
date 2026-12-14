using System;

namespace FileFormat.Jpeg;

/// <summary>8x8 block of DCT coefficients in zigzag order: a window on its component's store.</summary>
/// <remarks>A component that keeps only DC coefficients gives windows of one.</remarks>
internal readonly struct JpegCoefficientBlock(short[] store, int offset, int length = 64) {

  /// <summary>The coefficients — 64, or the DC alone — written through to the component's store.</summary>
  public Span<short> Coefficients => store.AsSpan(offset, length);

  /// <summary>Whether this block keeps its AC coefficients at all.</summary>
  public bool HasAc => length > 1;
}
