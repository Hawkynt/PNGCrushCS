using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Isis3;

/// <summary>An entry of a label: a name and what it is set to.</summary>
/// <param name="Name">The name.</param>
/// <param name="Values">The values without their quotes; more than one where the label has a list, whose inner lists are run together.</param>
/// <param name="Unit">What follows in angle brackets, such as <c>meters</c>, or <c>null</c>.</param>
public sealed record Isis3Keyword(string Name, IReadOnlyList<string> Values, string? Unit) {

  /// <summary>The first value, or nothing where the list is empty.</summary>
  public string Value => this.Values.Count > 0 ? this.Values[0] : "";

  /// <summary>The first value as a number, or <c>null</c> where it is none.</summary>
  public double? Number => double.TryParse(this.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
}

/// <summary>An object or a group of a label, with all that is inside.</summary>
public sealed class Isis3Section {

  private readonly List<Isis3Keyword> _keywords = [];
  private readonly List<Isis3Section> _sections = [];

  internal Isis3Section(string name, bool isGroup) => (this.Name, this.IsGroup) = (name, isGroup);

  /// <summary>What it is called; the label as a whole has no name.</summary>
  public string Name { get; }

  /// <summary>Whether the label calls it a group and not an object.</summary>
  public bool IsGroup { get; }

  /// <summary>The entries directly inside, in the order of the label.</summary>
  public IReadOnlyList<Isis3Keyword> Keywords => this._keywords;

  /// <summary>The objects and groups directly inside, in the order of the label.</summary>
  public IReadOnlyList<Isis3Section> Sections => this._sections;

  /// <summary>Its text as the label has it, from <c>Object</c> or <c>Group</c> to the end of the closing word.</summary>
  public string Text { get; internal set; } = "";

  /// <summary>The first object or group of a name directly inside, or <c>null</c>.</summary>
  public Isis3Section? Section(string name) => this._sections.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

  /// <summary>The first entry of a name directly inside, or <c>null</c>.</summary>
  public Isis3Keyword? Keyword(string name) => this._keywords.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

  internal void Add(Isis3Keyword keyword) => this._keywords.Add(keyword);

  internal void Add(Isis3Section section) => this._sections.Add(section);
}

/// <summary>Reads the text a cube opens with, which is written in the Parameter Value Language (PVL).</summary>
/// <remarks>
/// <c>Name = Value</c> a line, objects and groups that nest, <c>#</c> and <c>/* */</c> around comments, and
/// <c>End</c> at the end, behind which the bytes are no text any more. Follows GDAL's <c>nasakeywordhandler.cpp</c> (MIT).
/// </remarks>
internal ref struct Isis3LabelParser(ReadOnlySpan<byte> data) {

  /// <summary>Labels in circulation nest four deep; a broken one must not run the stack out.</summary>
  private const int _DEEPEST = 64;

  private readonly ReadOnlySpan<byte> _data = data;
  private int _at;

  /// <summary>Whether bytes open with the object every cube has first.</summary>
  public static bool IsStart(ReadOnlySpan<byte> data) {
    var parser = new Isis3LabelParser(data);
    return _Is(parser._Name(), "Object") && parser._TryEquals() && _Is(parser._Word(), "IsisCube");
  }

  /// <summary>Reads a whole label.</summary>
  public static Isis3Section Parse(ReadOnlySpan<byte> data) {
    var label = new Isis3Section("", false);
    new Isis3LabelParser(data)._Fill(label, 0);
    return label;
  }

  /// <summary>Reads text that has to be one group of a certain name and nothing else, or returns <c>null</c>.</summary>
  public static Isis3Section? ParseGroup(string? text, string name) {
    if (text == null)
      return null;

    // Text that has passed through a picture may hold anything, and must not smuggle an End or a second object into a label.
    foreach (var letter in text)
      if (letter > 255 || char.IsControl(letter) && letter is not ('\n' or '\r' or '\t'))
        return null;

    try {
      var bytes = Encoding.Latin1.GetBytes(text + "\nEnd\n");
      var parser = new Isis3LabelParser(bytes);
      var label = new Isis3Section("", false);
      parser._Fill(label, 0);
      return label is { Keywords.Count: 0, Sections: [{ IsGroup: true } group] } && parser._at == bytes.Length - 1 && _Is(group.Name, name) && group.Text == text ? group : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private void _Fill(Isis3Section section, int depth) {
    if (depth > _DEEPEST)
      throw new InvalidDataException($"The ISIS cube label nests deeper than {_DEEPEST} levels.");

    for (;;) {
      this._SkipSpace();
      var start = this._at;
      var name = this._Name();
      if (name.Length == 0)
        throw new InvalidDataException(this._at >= this._data.Length || this._data[this._at] == 0
          ? "The ISIS cube label breaks off before its End."
          : $"The ISIS cube label has no name at byte {this._at}.");

      // Anything ends a section, and only the outermost ends with a plain End.
      if (_Is(name, "End") || _Is(name, "End_Object") || _Is(name, "End_Group") || _Is(name, "EndObject") || _Is(name, "EndGroup")) {
        if (_Is(name, "End") != (depth == 0))
          throw new InvalidDataException(depth == 0 ? $"The ISIS cube label closes something with {name} that it never opened." : $"The ISIS cube label ends inside {section.Name}.");

        // Older files repeat the name of what they close.
        var end = this._at;
        if (depth > 0 && this._TryEquals()) {
          this._Word();
          end = this._at;
        }

        this._at = end;
        return;
      }

      if (!this._TryEquals())
        throw new InvalidDataException($"The ISIS cube label sets {name} to nothing.");

      if (_Is(name, "Object") || _Is(name, "Group")) {
        var inner = new Isis3Section(this._Word(), _Is(name, "Group"));
        this._Fill(inner, depth + 1);
        inner.Text = Encoding.Latin1.GetString(this._data[start..this._at]);
        section.Add(inner);
      } else
        section.Add(this._Values(name));
    }
  }

  private Isis3Keyword _Values(string name) {
    var values = new List<string>();
    this._SkipSpace();
    var open = 0;
    for (;;) {
      this._SkipSpace(open == 0);
      switch (this._Peek()) {
        case (byte)'(' or (byte)'{':
          ++open;
          ++this._at;
          continue;
        case (byte)')' or (byte)'}' when open > 0:
          ++this._at;
          if (--open > 0)
            continue;

          return new(name, values, this._Unit());
        case (byte)',' when open > 0:
          ++this._at;
          continue;
        case 0:
          throw new InvalidDataException($"The ISIS cube label breaks off in the value of {name}.");
      }

      var before = this._at;
      values.Add(this._Word(open > 0));
      if (this._at == before)
        throw new InvalidDataException($"The ISIS cube label has no value for {name}.");

      var unit = this._Unit();
      if (open == 0)
        return new(name, values, unit);
    }
  }

  private string? _Unit() {
    var before = this._at;
    this._SkipSpace();
    if (this._Peek() != '<') {
      this._at = before;
      return null;
    }

    var end = this._data[this._at..].IndexOf((byte)'>');
    if (end < 0)
      throw new InvalidDataException("The ISIS cube label has a unit without an end.");

    var unit = Encoding.Latin1.GetString(this._data.Slice(this._at + 1, end - 1)).Trim();
    this._at += end + 1;
    return unit;
  }

  private bool _TryEquals() {
    this._SkipSpace();
    if (this._Peek() != '=')
      return false;

    ++this._at;
    this._SkipSpace();
    return true;
  }

  private string _Name() {
    this._SkipSpace();
    var start = this._at;
    while (this._Peek() is not (0 or (byte)'=') and var letter && !_IsSpace(letter))
      ++this._at;

    return Encoding.Latin1.GetString(this._data[start..this._at]);
  }

  /// <summary>Reads a value: whatever is between quotes, or everything up to the next space.</summary>
  private string _Word(bool isInList = false) {
    if (this._Peek() is var quote and ((byte)'"' or (byte)'\'')) {
      var end = this._data[(this._at + 1)..].IndexOf(quote);
      if (end < 0)
        throw new InvalidDataException("The ISIS cube label has a text without an end.");

      var text = Encoding.Latin1.GetString(this._data.Slice(this._at + 1, end));
      this._at += end + 2;
      return text;
    }

    var word = new StringBuilder();
    while (this._Peek() is not 0 and var letter && !_IsSpace(letter)) {
      if (isInList && letter is (byte)',' or (byte)')' or (byte)'}')
        break;

      ++this._at;

      // A hyphen before a line break says that the word goes on in the next line.
      if (letter == '-' && this._Peek() is (byte)'\r' or (byte)'\n') {
        while (_IsSpace(this._Peek()))
          ++this._at;

        continue;
      }

      word.Append((char)letter);
    }

    return word.ToString();
  }

  /// <summary>Skips spaces, line breaks and comments.</summary>
  /// <param name="hasComments">Whether <c>#</c> opens a comment; inside of lists it is the start of a number to the base of sixteen.</param>
  private void _SkipSpace(bool hasComments = true) {
    for (;;) {
      while (_IsSpace(this._Peek()))
        ++this._at;

      if (hasComments && this._Peek() == '#') {
        var end = this._data[this._at..].IndexOf((byte)'\n');
        this._at = end < 0 ? this._data.Length : this._at + end + 1;
      } else if (this._data[Math.Min(this._at, this._data.Length)..].StartsWith("/*"u8)) {
        var end = this._data[(this._at + 2)..].IndexOf("*/"u8);
        this._at = end < 0 ? this._data.Length : this._at + 2 + end + 2;
      } else
        return;
    }
  }

  private readonly byte _Peek() => this._at < this._data.Length ? this._data[this._at] : (byte)0;

  private static bool _IsSpace(byte letter) => letter is (byte)' ' or (>= 9 and <= 13);

  private static bool _Is(string word, string expected) => word.Equals(expected, StringComparison.OrdinalIgnoreCase);
}
