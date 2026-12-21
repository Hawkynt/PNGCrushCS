using System;

namespace FileFormat.Codecs;

/// <summary>
/// One adaptive 256-symbol frequency model of the Microcosm range coder: cumulative frequencies with
/// a fixed total of 4096 that change only at a rescale, and counts that collect the symbols seen in
/// between.
/// </summary>
/// <remarks>
/// The quasistatic scheme of <c>microcosm-codec-spec.md</c>, section "Adaptive frequency model". The
/// counts always add up to the total again by the time the next rescale reads them, whatever symbols
/// arrive, so damaged input cannot drive the cumulative frequencies out of order. A decoding model
/// also keeps the coarse lookup table that maps the top seven bits of a target frequency to a
/// starting symbol.
/// </remarks>
internal sealed class MicrocosmFrequencyModel {

  /// <summary>The total every model's frequencies add up to, as a shift.</summary>
  internal const int TOTAL_SHIFT = 12;

  /// <summary>The total every model's frequencies add up to.</summary>
  internal const int TOTAL = 1 << TOTAL_SHIFT;

  private const int _SYMBOLS = 256;
  private const int _INITIAL_COUNT = 16;
  private const int _INITIAL_RESCALE = 18;
  private const int _RESCALE_LIMIT = 2000;
  private const int _SEARCH_SHIFT = 5;
  private const int _SEARCH_ENTRIES = (TOTAL >> _SEARCH_SHIFT) + 1;

  private readonly ushort[] _cumulative = new ushort[_SYMBOLS + 1];
  private readonly ushort[] _counts = new ushort[_SYMBOLS];
  private readonly byte[]? _search;
  private int _left;
  private int _nextLeft;
  private int _rescale;
  private int _increment;

  /// <summary>Builds a model in its reset state; <paramref name="decoding"/> adds the lookup table.</summary>
  public MicrocosmFrequencyModel(bool decoding) {
    if (decoding)
      this._search = new byte[_SEARCH_ENTRIES];
    this.Reset();
  }

  /// <summary>The cumulative frequency below <paramref name="symbol"/>; index 256 is the total.</summary>
  public int Low(int symbol) => this._cumulative[symbol];

  /// <summary>Returns the model to the state every plane starts from.</summary>
  public void Reset() {
    this._counts.AsSpan().Fill(_INITIAL_COUNT);
    this._cumulative[0] = 0;
    this._cumulative[_SYMBOLS] = TOTAL;
    this._rescale = _INITIAL_RESCALE;
    this._nextLeft = 0;
    this._left = 0;
    this._increment = 0;
    if (this._search != null)
      this._search[_SEARCH_ENTRIES - 1] = _SYMBOLS - 1;
    this._Rescale();
  }

  /// <summary>Counts <paramref name="symbol"/>, after it was coded with the current frequencies.</summary>
  public void Update(int symbol) {
    if (this._left <= 0)
      this._Rescale();
    --this._left;
    this._counts[symbol] = unchecked((ushort)(this._counts[symbol] + this._increment));
  }

  /// <summary>The symbol whose interval holds <paramref name="target"/> (0..4095); decoding models only.</summary>
  public int Find(int target) {
    var search = this._search!;
    var low = (int)search[target >> _SEARCH_SHIFT];
    var high = search[(target >> _SEARCH_SHIFT) + 1] + 1;
    while (low + 1 < high) {
      var middle = (low + high) >> 1;
      if (target < this._cumulative[middle])
        high = middle;
      else
        low = middle;
    }

    return low;
  }

  private void _Rescale() {
    if (this._nextLeft > 0) {
      ++this._increment;
      this._left = this._nextLeft;
      this._nextLeft = 0;
    } else {
      if (this._rescale < _RESCALE_LIMIT)
        this._rescale = Math.Min(this._rescale * 2, _RESCALE_LIMIT);

      var running = TOTAL;
      var missing = TOTAL;
      for (var i = _SYMBOLS - 1; i > 0; --i) {
        running -= this._counts[i];
        this._cumulative[i] = (ushort)running;
        var halved = (this._counts[i] >> 1) | 1;
        this._counts[i] = (ushort)halved;
        missing -= halved;
      }

      var first = (this._counts[0] >> 1) | 1;
      this._counts[0] = (ushort)first;
      missing -= first;
      this._increment = missing / this._rescale;
      this._nextLeft = missing % this._rescale;
      this._left = this._rescale - this._nextLeft;
    }

    if (this._search == null)
      return;

    for (var i = _SYMBOLS; i > 0; --i) {
      var end = (this._cumulative[i] - 1) >> _SEARCH_SHIFT;
      for (var k = this._cumulative[i - 1] >> _SEARCH_SHIFT; k <= end; ++k)
        this._search[k] = (byte)(i - 1);
    }
  }
}
