namespace FileFormat.Codecs.Av2;

/// <summary>A motion vector in eighths of a sample; component 0 is the row, component 1 the column.</summary>
internal struct Av2Mv : System.IEquatable<Av2Mv> {
  internal int Row;
  internal int Column;

  internal int this[int component] {
    readonly get => component == 0 ? this.Row : this.Column;
    set {
      if (component == 0)
        this.Row = value;
      else
        this.Column = value;
    }
  }

  public readonly bool Equals(Av2Mv other) => this.Row == other.Row && this.Column == other.Column;
  public override readonly bool Equals(object? other) => other is Av2Mv vector && this.Equals(vector);
  public override readonly int GetHashCode() => System.HashCode.Combine(this.Row, this.Column);
  public static bool operator ==(Av2Mv left, Av2Mv right) => left.Equals(right);
  public static bool operator !=(Av2Mv left, Av2Mv right) => !left.Equals(right);
}
