using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FileFormat.Sqlite;

/// <summary>A view of the plain kind tile sets have: columns of one table, or of two joined where a column is equal.</summary>
/// <remarks>A column may also be <c>rowid</c> or a sum, difference, product or shift of whole numbers.</remarks>
internal sealed class SqliteView {

  private const int _MaximumDepth = 32;

  private delegate object? Expression(SqliteRow left, SqliteRow right);

  private readonly string _left;
  private readonly string? _right;
  private readonly bool _keepsUnmatched;
  private readonly Expression? _leftKey;
  private readonly Expression? _rightKey;
  private readonly Dictionary<string, int> _columns = new(StringComparer.OrdinalIgnoreCase);
  private readonly List<Expression> _values = [];

  private readonly List<SqliteToken> _tokens;
  private readonly Dictionary<string, bool> _isRight = new(StringComparer.OrdinalIgnoreCase);
  private int _position;

  /// <param name="sql">The CREATE VIEW statement.</param>
  /// <param name="hasColumn">Whether a table has a column, for the names that do not say which table they mean.</param>
  public SqliteView(string sql, Func<string, string, bool> hasColumn) {
    this._tokens = SqliteSyntax.Tokenize(sql);
    var select = this._tokens.FindIndex(static t => t.Is("SELECT"));
    var from = this._tokens.FindIndex(static t => t.Is("FROM"));
    if (select < 0 || from < select)
      throw _Refused();

    // Which tables there are has to be known before the columns are.
    this._position = from + 1;
    this._left = this._ReadTable(false);
    if (this._TakesJoin(out this._keepsUnmatched)) {
      this._right = this._ReadTable(true);
      if (this._Takes("USING")) {
        this._Expect("(");
        var name = this._Next().Text;
        this._Expect(")");
        (this._leftKey, this._rightKey) = ((l, _) => l[name], (_, r) => r[name]);
      } else {
        this._Expect("ON");
        var isBracketed = this._Takes("(");
        var (first, firstIsRight) = this._ReadColumn(hasColumn);
        this._Expect("=");
        if (this._Peek.Is("="))
          ++this._position;
        var (second, secondIsRight) = this._ReadColumn(hasColumn);
        if (isBracketed)
          this._Expect(")");
        if (firstIsRight == secondIsRight)
          throw _Refused();
        (this._leftKey, this._rightKey) = firstIsRight ? (second, first) : (first, second);
      }
    }

    if (this._position < this._tokens.Count && !this._Takes(";"))
      throw _Refused();

    this._position = select + 1;
    do {
      var start = this._position;
      this._values.Add(this._ReadSum(hasColumn, 0));
      var name = this._tokens[this._position - 1].Text;
      if (this._Takes("AS") || this._position < from && !this._Peek.Is(","))
        name = this._Next().Text;
      else if (this._position - start > 3)
        name = "";
      this._columns.TryAdd(name, this._values.Count - 1);
    } while (this._Takes(","));

    if (this._position != from)
      throw _Refused();
  }

  /// <summary>The rows of the view.</summary>
  /// <param name="read">Gives the rows of a table.</param>
  /// <param name="most">More rows than this are no sound view's.</param>
  public IReadOnlyList<SqliteRow> Read(Func<string, IReadOnlyList<SqliteRow>> read, long most) {
    List<SqliteRow> result = [];
    var left = read(this._left);
    if (this._right == null) {
      foreach (var row in left)
        _Add(row, default);
      return result;
    }

    Dictionary<object, List<SqliteRow>> byKey = [];
    foreach (var row in read(this._right))
      if (_Key(this._rightKey!(default, row)) is { } key) {
        if (!byKey.TryGetValue(key, out var rows))
          byKey[key] = rows = [];
        rows.Add(row);
      }

    foreach (var row in left)
      if (_Key(this._leftKey!(row, default)) is { } key && byKey.TryGetValue(key, out var matches))
        foreach (var match in matches)
          _Add(row, match);
      else if (this._keepsUnmatched)
        _Add(row, default);

    return result;

    void _Add(SqliteRow first, SqliteRow second) {
      if (result.Count >= most)
        throw new InvalidDataException("A view of the database has more rows than the file has bytes.");
      result.Add(new(this._columns, [.. this._values.Select(value => value(first, second))], 0));
    }
  }

  /// <summary>A value as it is compared: whole numbers are equal however they are kept, and bytes by what they are.</summary>
  private static object? _Key(object? value) => value switch {
    double real when real == Math.Floor(real) && Math.Abs(real) < 1L << 53 => (long)real,
    byte[] bytes => (1, Convert.ToHexString(bytes)),
    _ => value
  };

  private static InvalidDataException _Refused() => new("The database has a view of a kind that is not read: more than the columns of one table or of two joined ones.");

  private SqliteToken _Peek => this._position < this._tokens.Count ? this._tokens[this._position] : default;

  private SqliteToken _Next() => this._position < this._tokens.Count ? this._tokens[this._position++] : throw _Refused();

  private bool _Takes(string keyword) {
    if (this._position >= this._tokens.Count || !this._tokens[this._position].Is(keyword))
      return false;
    ++this._position;
    return true;
  }

  private void _Expect(string keyword) {
    if (!this._Takes(keyword))
      throw _Refused();
  }

  private bool _TakesJoin(out bool keepsUnmatched) {
    keepsUnmatched = this._Takes("LEFT");
    if (keepsUnmatched)
      this._Takes("OUTER");
    else
      this._Takes("INNER");
    return this._Takes("JOIN");
  }

  private string _ReadTable(bool isRight) {
    var table = this._Next();
    if (!table.IsName)
      throw _Refused();

    this._isRight[table.Text] = isRight;
    string[] followers = ["LEFT", "INNER", "JOIN", "ON", "USING", "WHERE", "GROUP", "ORDER", "LIMIT", "UNION", "CROSS", "NATURAL"];
    if (this._Takes("AS") || this._position < this._tokens.Count && this._Peek.IsName && !followers.Any(this._Peek.Is))
      this._isRight[this._Next().Text] = isRight;
    return table.Text;
  }

  private (Expression Value, bool IsRight) _ReadColumn(Func<string, string, bool> hasColumn) {
    var first = this._Next();
    if (!first.IsName)
      throw _Refused();

    if (this._Takes(".")) {
      var name = this._Next().Text;
      return this._isRight.TryGetValue(first.Text, out var isRight) ? (_Of(name, isRight), isRight) : throw _Refused();
    }

    // SQLite takes the first table that has the column.
    var isOfRight = this._right != null && !hasColumn(this._left, first.Text) && hasColumn(this._right, first.Text);
    return (_Of(first.Text, isOfRight), isOfRight);

    static Expression _Of(string name, bool isRight) => isRight ? (_, r) => r[name] : (l, _) => l[name];
  }

  // A shift binds less than a sum, and a sum less than a product.
  private Expression _ReadSum(Func<string, string, bool> hasColumn, int depth, int level = 0) {
    if (depth > _MaximumDepth)
      throw _Refused();
    if (level == 3)
      return this._ReadAtom(hasColumn, depth);

    var result = this._ReadSum(hasColumn, depth, level + 1);
    string[] operators = level switch { 0 => ["<<", ">>"], 1 => ["+", "-"], _ => ["*"] };
    while (operators.FirstOrDefault(this._Peek.Is) is { } sign) {
      ++this._position;
      var (left, right) = (result, this._ReadSum(hasColumn, depth, level + 1));
      result = (l, r) => left(l, r) is long a && right(l, r) is long b ? _Calculate(sign, a, b) : null;
    }

    return result;
  }

  private static object? _Calculate(string sign, long a, long b) => sign switch {
    "+" => unchecked(a + b),
    "-" => unchecked(a - b),
    "*" => unchecked(a * b),
    "<<" when b is >= 0 and < 64 => a << (int)b,
    ">>" when b is >= 0 and < 64 => a >> (int)b,
    _ => null
  };

  private Expression _ReadAtom(Func<string, string, bool> hasColumn, int depth) {
    if (this._Takes("(")) {
      var result = this._ReadSum(hasColumn, depth + 1);
      this._Expect(")");
      return result;
    }

    if (!this._Peek.IsQuoted && long.TryParse(this._Peek.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) {
      ++this._position;
      return (_, _) => number;
    }

    return this._ReadColumn(hasColumn).Value;
  }
}
