using System;
using System.Collections.Generic;
using System.Globalization;

namespace FileFormat.OpenDocumentDrawing;

/// <summary>Works out the formulas of a custom shape.</summary>
/// <param name="equations">The formulas by name.</param>
/// <param name="modifiers">The values a user can change, which formulas call by number.</param>
/// <param name="constants">What the names in formulas stand for.</param>
internal sealed class OdgFormulas(IReadOnlyDictionary<string, string> equations, double[] modifiers, IReadOnlyDictionary<string, double> constants) {

  /// <summary>How deep formulas may call one another, and brackets lie in brackets.</summary>
  private const int _MaximumDepth = 128;

  private readonly Dictionary<string, double> _results = new(StringComparer.Ordinal);

  public double Modifier(int index) => index < modifiers.Length ? modifiers[index] : 0;

  /// <summary>The value of a formula. One that is missing, broken or calls itself is nought.</summary>
  public double Equation(string name) => this._Equation(name, 0);

  private double _Equation(string name, int depth) {
    if (this._results.TryGetValue(name, out var known))
      return known;
    if (!equations.TryGetValue(name, out var formula))
      return 0;

    this._results[name] = 0;
    var parser = new Parser(this, formula, depth);
    var value = parser.Sum();
    return this._results[name] = parser.IsDone && double.IsFinite(value) ? value : 0;
  }

  /// <summary>One value of a path: a number, <c>?</c> with a formula's name, <c>$</c> with a modifier's number, or a name.</summary>
  public double Value(string token) => token[0] switch {
    '?' => this.Equation(token[1..]),
    '$' => int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? this.Modifier(index) : 0,
    _ => constants.TryGetValue(token, out var constant) ? constant : OdgUnits.Number(token) ?? 0
  };

  private ref struct Parser(OdgFormulas owner, ReadOnlySpan<char> text, int depth) {

    private readonly ReadOnlySpan<char> _text = text;
    private int _at;
    private int _depth = depth;
    private bool _isBroken;

    public bool IsDone {
      get {
        this._SkipSpaces();
        return !this._isBroken && this._at == this._text.Length;
      }
    }

    private void _SkipSpaces() {
      while (this._at < this._text.Length && char.IsWhiteSpace(this._text[this._at]))
        ++this._at;
    }

    private bool _Take(char wanted) {
      this._SkipSpaces();
      if (this._at >= this._text.Length || this._text[this._at] != wanted)
        return false;

      ++this._at;
      return true;
    }

    private void _Expect(char wanted) => this._isBroken |= !this._Take(wanted);

    public double Sum() {
      var value = this._Product();
      while (!this._isBroken)
        if (this._Take('+'))
          value += this._Product();
        else if (this._Take('-'))
          value -= this._Product();
        else
          break;

      return value;
    }

    private double _Product() {
      var value = this._Signed();
      while (!this._isBroken)
        if (this._Take('*'))
          value *= this._Signed();
        else if (this._Take('/'))
          value /= this._Signed();
        else
          break;

      return value;
    }

    private double _Signed() => this._Take('-') ? -this._Basic() : this._Basic();

    private double _Basic() {
      if (++this._depth > _MaximumDepth || this._isBroken) {
        this._isBroken = true;
        return 0;
      }

      var value = this._Operand();
      --this._depth;
      return value;
    }

    private double _Operand() {
      if (this._Take('(')) {
        var inner = this.Sum();
        this._Expect(')');
        return inner;
      }

      var kind = this._Take('?') ? '?' : this._Take('$') ? '$' : ' ';
      var word = this._Word(kind == ' ');
      switch (kind) {
        case '?':
          return owner._Equation(word, this._depth);
        case '$' when int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var index):
          return owner.Modifier(index);
      }

      if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        return number;
      if (!this._Take('('))
        return owner._Constant(word);

      var first = this.Sum();
      var second = word is "min" or "max" or "atan2" or "if" ? this._Next() : 0;
      var third = word == "if" ? this._Next() : 0;
      this._Expect(')');
      switch (word) {
        case "abs":
          return Math.Abs(first);
        case "sqrt":
          return Math.Sqrt(first);
        case "sin":
          return Math.Sin(first);
        case "cos":
          return Math.Cos(first);
        case "tan":
          return Math.Tan(first);
        case "atan":
          return Math.Atan(first);
        case "atan2":
          return Math.Atan2(first, second);
        case "min":
          return Math.Min(first, second);
        case "max":
          return Math.Max(first, second);
        case "if":
          return first > 0 ? second : third;
        default:
          this._isBroken = true;
          return 0;
      }
    }

    private double _Next() {
      this._Expect(',');
      return this.Sum();
    }

    /// <summary>A name or a number; a number may have a point and an exponent with a sign.</summary>
    private string _Word(bool mayBeNumber) {
      this._SkipSpaces();
      var start = this._at;
      var isNumber = mayBeNumber && this._at < this._text.Length && (char.IsAsciiDigit(this._text[this._at]) || this._text[this._at] == '.');
      while (this._at < this._text.Length) {
        var c = this._text[this._at];
        if (!char.IsAsciiLetterOrDigit(c) && !(isNumber && (c == '.' || c is '+' or '-' && this._text[this._at - 1] is 'e' or 'E')))
          break;

        ++this._at;
      }

      this._isBroken |= start == this._at;
      return this._text[start..this._at].ToString();
    }
  }

  private double _Constant(string word) => constants.GetValueOrDefault(word);
}
