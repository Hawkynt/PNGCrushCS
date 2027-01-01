using System.Collections.Generic;
using FileFormat.TextMode;

namespace FileFormat.AnsiArt;

/// <summary>A cell and the colours it has instead of those of the EGA.</summary>
internal readonly record struct AnsiArtCell(TextCell Text, AnsiArtColors Colors);

/// <summary>How the next character looks.</summary>
internal sealed class AnsiArtStyle {

  public const byte DefaultLetter = 7;

  private byte _letter;
  private byte _ground;
  private bool _bright;
  private bool _blinks;
  private bool _swapped;
  private AnsiArtColors _colors;

  public AnsiArtStyle() => this._Reset();

  private void _Reset() {
    (this._letter, this._ground) = (DefaultLetter, 0);
    this._bright = this._blinks = this._swapped = false;
    this._colors = default;
  }

  public AnsiArtCell ToCell(byte character, bool nonBlink) {
    var (letter, ground, colors) = this._swapped
      ? (this._ground, this._letter, new(this._colors.Ground, this._colors.Letter))
      : (this._letter, this._ground, this._colors);
    return new(new(
      character,
      (byte)(this._bright ? letter | 8 : letter),
      (byte)(this._blinks && nonBlink ? ground | 8 : ground),
      this._blinks && !nonBlink), colors);
  }

  public void Apply(List<int> numbers) {
    for (var i = 0; i < numbers.Count; ++i)
      switch (numbers[i]) {
        case 0:
          this._Reset();
          break;
        case 1:
          this._bright = true;
          this._colors = this._colors with { Letter = null };
          break;
        case 2 or 22:
          this._bright = false;
          break;
        case 5:
          this._blinks = true;
          this._colors = this._colors with { Ground = null };
          break;
        case 25:
          this._blinks = false;
          break;
        case 7:
          this._swapped = true;
          break;
        case 27:
          this._swapped = false;
          break;
        case (38 or 48) and var which when i + 1 < numbers.Count && numbers[i + 1] is 2 or 5:
          // One of 256 colours; three numbers that are a colour themselves are passed over.
          if (numbers[i + 1] == 5 && i + 2 < numbers.Count && numbers[i + 2] is >= 0 and <= 255 and var index)
            this._colors = which == 38 ? this._colors with { Letter = _Color(index) } : this._colors with { Ground = _Color(index) };

          i += numbers[i + 1] == 5 ? 2 : 4;
          break;
        case (>= 30 and <= 37) or 39:
          this._letter = numbers[i] == 39 ? DefaultLetter : AnsiArtReader.ColorOrder[numbers[i] - 30];
          this._colors = this._colors with { Letter = null };
          break;
        case (>= 40 and <= 47) or 49:
          this._ground = numbers[i] == 49 ? (byte)0 : AnsiArtReader.ColorOrder[numbers[i] - 40];
          this._colors = this._colors with { Ground = null };
          break;
      }
  }

  /// <summary>One of 256 colours: the 16 of the screen, a cube of 6 steps for red, green and blue, 24 greys.</summary>
  private static CellColor _Color(int index) {
    if (index < 16) {
      var place = (AnsiArtReader.ColorOrder[index & 7] | index & 8) * 3;
      return new(TextPalette.DefaultEga[place], TextPalette.DefaultEga[place + 1], TextPalette.DefaultEga[place + 2]);
    }

    if (index >= 232) {
      var grey = (byte)(8 + 10 * (index - 232));
      return new(grey, grey, grey);
    }

    static byte Step(int step) => (byte)(step == 0 ? 0 : 55 + 40 * step);
    index -= 16;
    return new(Step(index / 36), Step(index / 6 % 6), Step(index % 6));
  }

  public void ApplyTrueColor(List<int> numbers) {
    if (numbers is not [0 or 1, >= 0 and <= 255, >= 0 and <= 255, >= 0 and <= 255])
      return;

    CellColor color = new((byte)numbers[1], (byte)numbers[2], (byte)numbers[3]);
    this._colors = numbers[0] == 0 ? this._colors with { Ground = color } : this._colors with { Letter = color };
  }
}
