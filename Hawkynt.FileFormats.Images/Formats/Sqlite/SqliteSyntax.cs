using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Sqlite;

/// <summary>One word, number, text or sign of an SQL statement.</summary>
/// <param name="Text">The word without its quotes.</param>
/// <param name="IsQuoted">Whether it stood in quotes, so that it is a name or a text and never a keyword.</param>
internal readonly record struct SqliteToken(string Text, bool IsQuoted) {

  public bool Is(string keyword) => !this.IsQuoted && string.Equals(this.Text, keyword, StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether this can be the name of a table or a column.</summary>
  public bool IsName => this.IsQuoted || this.Text is [var first, ..] && (char.IsLetter(first) || first == '_' || first > 127);
}

/// <summary>Cuts SQL statements into their words.</summary>
internal static class SqliteSyntax {

  public static List<SqliteToken> Tokenize(string sql) {
    List<SqliteToken> result = [];
    for (var i = 0; i < sql.Length;) {
      var c = sql[i];
      if (char.IsWhiteSpace(c)) {
        ++i;
        continue;
      }

      if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-') {
        var end = sql.IndexOf('\n', i);
        i = end < 0 ? sql.Length : end + 1;
        continue;
      }

      if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*') {
        var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
        i = end < 0 ? sql.Length : end + 2;
        continue;
      }

      var close = c switch { '"' => '"', '`' => '`', '\'' => '\'', '[' => ']', _ => '\0' };
      if (close != '\0') {
        // A doubled quote inside stands for the quote itself.
        var end = i + 1;
        while (end < sql.Length && (sql[end] != close || close != ']' && end + 1 < sql.Length && sql[end + 1] == close))
          end += sql[end] == close ? 2 : 1;
        end = Math.Min(end, sql.Length);
        var text = sql[(i + 1)..end];
        result.Add(new(close == ']' ? text : text.Replace(new string(close, 2), close.ToString()), true));
        i = end + 1;
        continue;
      }

      if (_IsWord(c)) {
        var end = i + 1;
        while (end < sql.Length && _IsWord(sql[end]))
          ++end;
        result.Add(new(sql[i..end], false));
        i = end;
        continue;
      }

      var isShift = c is '<' or '>' && i + 1 < sql.Length && sql[i + 1] == c;
      result.Add(new(sql.Substring(i, isShift ? 2 : 1), false));
      i += isShift ? 2 : 1;
    }

    return result;
  }

  private static bool _IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' || c > 127;
}

/// <summary>The columns and keys of a table, as its CREATE TABLE statement gives them.</summary>
internal sealed class SqliteSchema {

  private static readonly string[] _constraints = ["CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN"];

  /// <summary>The name of the table.</summary>
  public string Name { get; }

  /// <summary>The columns in the order they are declared.</summary>
  public IReadOnlyList<string> Columns { get; }

  /// <summary>The column that is another name for the number of the row, or -1.</summary>
  public int RowNumberColumn { get; } = -1;

  /// <summary>Whether SQLite keeps the highest row number in a table of its own.</summary>
  public bool IsNumbered { get; }

  /// <summary>Whether the rows are kept in the order of the primary key instead of a number.</summary>
  public bool HasNoRowNumbers { get; }

  /// <summary>The columns of the primary key, or none.</summary>
  public IReadOnlyList<int> PrimaryKey { get; } = [];

  /// <summary>The columns of each index that SQLite makes by itself to keep them unique, in their order.</summary>
  public IReadOnlyList<IReadOnlyList<int>> UniqueKeys { get; }

  public SqliteSchema(string sql) {
    var tokens = SqliteSyntax.Tokenize(sql);
    var open = tokens.FindIndex(static t => t.Is("("));
    if (open < 1)
      throw new InvalidDataException("A table of the database is declared without columns.");

    this.Name = tokens[open - 1].Text;
    this.IsNumbered = tokens.Any(static t => t.Is("AUTOINCREMENT"));

    var (definitions, end) = _Split(tokens, open);
    this.HasNoRowNumbers = tokens.Skip(end).Any(static t => t.Is("WITHOUT"));

    List<string> columns = [];
    List<string> types = [];
    List<(bool IsPrimary, string[] Names)> keys = [];
    foreach (var definition in definitions) {
      if (definition.Count == 0)
        continue;

      var isConstraint = _constraints.Any(definition[0].Is);
      if (!isConstraint) {
        columns.Add(definition[0].Text);
        types.Add(definition.Count > 1 ? definition[1].Text : "");
      }

      var depth = 0;
      for (var i = isConstraint ? 0 : 1; i < definition.Count; ++i) {
        depth += definition[i].Is("(") ? 1 : definition[i].Is(")") ? -1 : 0;
        if (depth != 0 || !definition[i].Is("PRIMARY") && !definition[i].Is("UNIQUE"))
          continue;

        keys.Add((definition[i].Is("PRIMARY"), isConstraint ? _KeyNames(definition, i) : [definition[0].Text]));
      }
    }

    this.Columns = columns;
    List<IReadOnlyList<int>> unique = [];
    foreach (var (isPrimary, names) in keys) {
      int[] key = [.. names.Select(name => columns.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase))).Where(static i => i >= 0)];
      if (key.Length == 0)
        continue;

      if (isPrimary) {
        this.PrimaryKey = key;
        if (key.Length == 1 && !this.HasNoRowNumbers && types[key[0]].Equals("INTEGER", StringComparison.OrdinalIgnoreCase)) {
          this.RowNumberColumn = key[0];
          continue;
        }

        if (this.HasNoRowNumbers)
          continue;
      }

      if (!unique.Any(u => u.SequenceEqual(key)))
        unique.Add(key);
    }

    this.UniqueKeys = unique;
  }

  /// <summary>Parts what stands between the outer brackets at its commas.</summary>
  private static (List<List<SqliteToken>> Definitions, int End) _Split(List<SqliteToken> tokens, int open) {
    List<List<SqliteToken>> result = [[]];
    var depth = 0;
    for (var i = open; i < tokens.Count; ++i) {
      var token = tokens[i];
      if (token.Is("(") && depth++ == 0)
        continue;
      if (token.Is(")") && --depth == 0)
        return (result, i + 1);

      if (token.Is(",") && depth == 1)
        result.Add([]);
      else
        result[^1].Add(token);
    }

    return (result, tokens.Count);
  }

  /// <summary>The names in the brackets after a key word.</summary>
  private static string[] _KeyNames(List<SqliteToken> definition, int at) {
    var open = definition.FindIndex(at, static t => t.Is("("));
    if (open < 0)
      return [];

    return [.. _Split(definition, open).Definitions.Where(static d => d.Count > 0).Select(static d => d[0].Text)];
  }
}
