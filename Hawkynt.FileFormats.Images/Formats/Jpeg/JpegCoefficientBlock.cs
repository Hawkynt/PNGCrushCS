using System;

namespace FileFormat.Jpeg;

/// <summary>8x8 block of DCT coefficients in zigzag order: a window on its component's store.</summary>
internal readonly struct JpegCoefficientBlock(short[] store, int offset) {

  /// <summary>The 64 coefficients, written through to the component's store.</summary>
  public Span<short> Coefficients => store.AsSpan(offset, 64);
}
