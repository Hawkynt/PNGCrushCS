namespace FileFormat.Ecw;

/// <summary>The 16-bit words of two encodings: a coefficient, or a run of zeros.</summary>
internal static class EcwWord {

  /// <summary>Marks a run of zeros; the other bits are its length.</summary>
  public const int ZeroRun = 0x8000;

  /// <summary>Marks a negative coefficient; the lower bits are its magnitude.</summary>
  public const int Negative = 0x4000;

  public const int LongestRun = ZeroRun - 1;
  public const int LargestMagnitude = Negative - 1;

  /// <summary>Marks a leaf of a prefix code whose word fits the leaf's own byte.</summary>
  public const int ShortLeaf = 0x40;

  /// <summary>A leaf whose word follows in two bytes.</summary>
  public const int LongLeaf = 0x80;

  private const int _SHORT_LEAF_FLAGS = (ZeroRun | Negative) >> _FLAG_SHIFT;
  private const int _SHORT_LEAF_VALUE = 0x0F;
  private const int _FLAG_SHIFT = 10;

  public static short ToCoefficient(int word) => (short)((word & Negative) != 0 ? -(word & LargestMagnitude) : word);
  public static int FromCoefficient(int coefficient) => coefficient < 0 ? Negative | -coefficient : coefficient;

  public static int FromShortLeaf(int leaf) => ((leaf & _SHORT_LEAF_FLAGS) << _FLAG_SHIFT) | (leaf & _SHORT_LEAF_VALUE);

  /// <summary>The byte of a leaf that holds the word itself, or 0 when the word is too large for one.</summary>
  public static int ToShortLeaf(int word)
    => (word & ~(ZeroRun | Negative | _SHORT_LEAF_VALUE)) == 0
      ? ShortLeaf | ((word >> _FLAG_SHIFT) & _SHORT_LEAF_FLAGS) | (word & _SHORT_LEAF_VALUE)
      : 0;
}
