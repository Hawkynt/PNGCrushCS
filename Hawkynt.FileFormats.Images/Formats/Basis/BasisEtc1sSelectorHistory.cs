namespace FileFormat.Basis;

/// <summary>
/// The selector history buffer of an ETC1S slice — converted from basis_universal's
/// <c>basist::approx_move_to_front</c> (transcoder/basisu_transcoder_internal.h).
/// </summary>
/// <remarks>
/// It is only an approximate move-to-front: a hit swaps the entry with the one at half its index,
/// and new entries overwrite a rover that cycles through the upper half, so the lower half keeps the
/// frequently used ones. The buffer starts out full of zeros rather than empty — a history reference
/// before any selector was added therefore means selector 0, and encoder and decoder must agree on
/// that, so both use this one class.
/// </remarks>
internal sealed class BasisEtc1sSelectorHistory {

  private readonly int[] _values;
  private int _rover;

  public BasisEtc1sSelectorHistory(int size) {
    this._values = new int[size];
    this._rover = size / 2;
  }

  public int Size => this._values.Length;

  public int this[int index] => this._values[index];

  /// <summary>Stores a selector index that was coded literally — upstream's <c>add</c>.</summary>
  public void Add(int value) {
    this._values[this._rover++] = value;
    if (this._rover == this._values.Length)
      this._rover = this._values.Length / 2;
  }

  /// <summary>Promotes a referenced entry towards the front — upstream's <c>use</c>.</summary>
  public void Use(int index) {
    if (index == 0)
      return;

    (this._values[index / 2], this._values[index]) = (this._values[index], this._values[index / 2]);
  }

  /// <summary>The first position holding <paramref name="value"/>, or -1 — upstream's <c>find</c>.</summary>
  public int Find(int value) {
    for (var i = 0; i < this._values.Length; ++i)
      if (this._values[i] == value)
        return i;
    return -1;
  }
}
