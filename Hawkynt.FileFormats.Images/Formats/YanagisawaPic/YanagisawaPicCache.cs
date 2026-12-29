using System.Collections.Generic;

namespace FileFormat.YanagisawaPic;

/// <summary>The last 128 colours. Each stays in its place; a ring through the places keeps the order of their use.</summary>
/// <remarks>Converted from <c>struct pic_cache</c> in <c>src/lib/pic.c</c> of wuimg; see the notice beside this file.</remarks>
/// <param name="canFind">Whether <see cref="TryFind"/> is needed; only the writer looks for colours.</param>
internal sealed class YanagisawaPicCache(bool canFind) {

  public const int Size = 128;

  private readonly int[] _colors = new int[Size];
  private readonly byte[] _newer = _Ring(1);
  private readonly byte[] _older = _Ring(Size - 1);
  private readonly Dictionary<int, int>? _places = canFind ? [] : null;
  private int _newest;

  private static byte[] _Ring(int step) {
    var result = new byte[Size];
    for (var i = 0; i < Size; ++i)
      result[i] = (byte)((i + step) % Size);

    return result;
  }

  /// <summary>Gives the colour of a place and makes it the newest.</summary>
  public int Use(int place) {
    if (place == this._newest)
      return this._colors[place];

    // Out of the ring, and in again between the newest and the oldest.
    this._older[this._newer[place]] = this._older[place];
    this._newer[this._older[place]] = this._newer[place];

    var oldest = this._newer[this._newest];
    this._newer[place] = oldest;
    this._older[place] = (byte)this._newest;
    this._older[oldest] = (byte)place;
    this._newer[this._newest] = (byte)place;

    this._newest = place;
    return this._colors[place];
  }

  /// <summary>Puts a new colour in the place of the oldest.</summary>
  public void Add(int color) {
    this._newest = this._newer[this._newest];
    if (this._places != null) {
      var replaced = this._colors[this._newest];
      if (this._places.TryGetValue(replaced, out var place) && place == this._newest)
        this._places.Remove(replaced);

      this._places[color] = this._newest;
    }

    this._colors[this._newest] = color;
  }

  /// <summary>Where a colour is that was added before and has not been replaced since.</summary>
  public bool TryFind(int color, out int place) => this._places!.TryGetValue(color, out place);
}
