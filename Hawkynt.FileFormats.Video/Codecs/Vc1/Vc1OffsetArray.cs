namespace FileFormat.Codecs.Vc1;

/// <summary>
/// An array addressed relative to an origin inside it, so that a macroblock's neighbours above and to the left
/// of the picture are read as negative indices that land on a zeroed border rather than outside the storage.
/// </summary>
/// <remarks>
/// The VC-1 prediction rules address the macroblock or block above and to the left of the current one
/// unconditionally and decide afterwards, from the position, whether to use what they read. The per-picture
/// tables are therefore laid out with a border row and column in front of the picture, exactly as FFmpeg's
/// MPEG video context lays them out, and this type keeps that layout instead of rewriting every neighbour access
/// as a bounds test.
/// </remarks>
/// <typeparam name="T">The element type.</typeparam>
internal sealed class Vc1OffsetArray<T> {

  /// <param name="length">How many elements the storage holds, border included.</param>
  /// <param name="origin">Which element index zero addresses.</param>
  internal Vc1OffsetArray(int length, int origin) {
    this.Data = new T[length];
    this.Origin = origin;
  }

  /// <summary>The storage, border included.</summary>
  internal T[] Data { get; }

  /// <summary>Where index zero lies within <see cref="Data"/>.</summary>
  internal int Origin { get; }

  /// <summary>The element <paramref name="index"/> places from the origin.</summary>
  internal ref T this[int index] => ref this.Data[this.Origin + index];

  /// <summary>Sets every element, border included, to <paramref name="value"/>.</summary>
  internal void Fill(T value) => System.Array.Fill(this.Data, value);
}

/// <summary>
/// The motion vectors of one picture, one horizontal and vertical pair per 8x8 luma block, laid out with the
/// border FFmpeg's picture tables have so that the prediction can read one block before the first.
/// </summary>
internal sealed class Vc1MotionField {

  private const int _ORIGIN = 4;

  private readonly short[] _data;

  /// <param name="blocks">How many 8x8 blocks the field addresses, not counting the four-block lead-in.</param>
  internal Vc1MotionField(int blocks) => this._data = new short[(blocks + _ORIGIN) * 2];

  /// <summary>One component of the vector of block <paramref name="block"/>: 0 horizontal, 1 vertical.</summary>
  internal ref short this[int block, int component] => ref this._data[((block + _ORIGIN) * 2) + component];

  /// <summary>Resets every vector to zero.</summary>
  internal void Clear() => System.Array.Clear(this._data);
}
