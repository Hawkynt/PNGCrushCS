using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.Spider;

/// <summary>One SPIDER header record: numbers, with characters in words 212 to 256.</summary>
/// <remarks>Words are counted from 1, as SPIDER's documentation counts them.</remarks>
public sealed class SpiderHeader {

  /// <summary>The words this package knows by name.</summary>
  internal const int NZ = 1, NY = 2, IREC = 3, IFORM = 5, IMAMI = 6, FMAX = 7, FMIN = 8, AV = 9, SIG = 10, NX = 12, LABREC = 13,
    IANGLE = 14, PHI = 15, THETA = 16, GAMMA = 17, XOFF = 18, YOFF = 19, ZOFF = 20, SCALE = 21, LABBYT = 22, LENBYT = 23,
    ISTACK = 24, MAXIM = 26, IMGNUM = 27, LASTINDX = 28, PIXSIZ = 38, EV = 39;

  /// <summary>Where the creation date, time and title start, in bytes.</summary>
  private const int _DATE_AT = 211 * 4, _TIME_AT = 214 * 4, _TITLE_AT = 216 * 4;

  private const int _DATE_LENGTH = 11, _TIME_LENGTH = 8, _TITLE_LENGTH = 160;

  /// <summary>The fewest bytes that hold every word with a name, the characters included.</summary>
  internal const int Size = 256 * 4;

  /// <summary>How many words are needed to tell a SPIDER header: up to IMGNUM.</summary>
  internal const int EssentialSize = IMGNUM * 4;

  internal SpiderHeader(byte[] bytes, bool isBigEndian) {
    this.Bytes = bytes;
    this.IsBigEndian = isBigEndian;
  }

  /// <summary>The record as the file has it.</summary>
  internal byte[] Bytes { get; }

  internal bool IsBigEndian { get; }

  /// <summary>A word of the record, counted from 1; 0 past its end.</summary>
  public float this[int word] => Word(this.Bytes, word, this.IsBigEndian);

  internal static float Word(ReadOnlySpan<byte> header, int word, bool isBigEndian) {
    var at = (word - 1) * 4;
    if (word < 1 || at + 4 > header.Length)
      return 0;

    return isBigEndian ? BinaryPrimitives.ReadSingleBigEndian(header[at..]) : BinaryPrimitives.ReadSingleLittleEndian(header[at..]);
  }

  internal static void SetWord(Span<byte> header, int word, bool isBigEndian, float value) {
    var at = (word - 1) * 4;
    if (isBigEndian)
      BinaryPrimitives.WriteSingleBigEndian(header[at..], value);
    else
      BinaryPrimitives.WriteSingleLittleEndian(header[at..], value);
  }

  /// <summary>The creation date, e.g. <c>27-MAY-1999</c>.</summary>
  public string Date => this._Text(_DATE_AT, _DATE_LENGTH);

  /// <summary>The creation time, e.g. <c>09:43:19</c>.</summary>
  public string Time => this._Text(_TIME_AT, _TIME_LENGTH);

  /// <summary>The title.</summary>
  public string Title => this._Text(_TITLE_AT, _TITLE_LENGTH);

  /// <summary>Whether FMAX, FMIN, AV and SIG were computed.</summary>
  public bool HasStatistics => this[IMAMI] == 1;

  /// <summary>The highest number, valid with <see cref="HasStatistics"/>.</summary>
  public float Maximum => this[FMAX];

  /// <summary>The lowest number, valid with <see cref="HasStatistics"/>.</summary>
  public float Minimum => this[FMIN];

  /// <summary>Whether <see cref="Phi"/>, <see cref="Theta"/> and <see cref="Gamma"/> are set.</summary>
  public bool HasAngles => this[IANGLE] != 0;

  /// <summary>The tilt angle phi in degrees.</summary>
  public float Phi => this[PHI];

  /// <summary>The tilt angle theta in degrees.</summary>
  public float Theta => this[THETA];

  /// <summary>The tilt angle gamma (psi) in degrees.</summary>
  public float Gamma => this[GAMMA];

  /// <summary>The pixel size in Ångström.</summary>
  public float PixelSize => this[PIXSIZ];

  /// <summary>The electron voltage.</summary>
  public float Voltage => this[EV];

  /// <summary>This image's number in a stack, 0 for an unused slot.</summary>
  public int ImageNumber => (int)this[IMGNUM];

  private string _Text(int at, int length)
    => at + length > this.Bytes.Length ? string.Empty : Encoding.Latin1.GetString(this.Bytes, at, length).TrimEnd(' ', '\0');

  /// <summary>Puts text in a record, padded with blanks.</summary>
  internal static void SetText(Span<byte> header, string? date, string? time, string? title) {
    _Put(header, _DATE_AT, _DATE_LENGTH, date);
    _Put(header, _TIME_AT, _TIME_LENGTH, time);
    _Put(header, _TITLE_AT, _TITLE_LENGTH, title);
  }

  private static void _Put(Span<byte> header, int at, int length, string? text) {
    if (text == null)
      return;

    var target = header.Slice(at, length);
    target.Fill((byte)' ');
    Encoding.Latin1.GetBytes(text.AsSpan(0, Math.Min(text.Length, length)), target);
  }

  /// <summary>Whether a word holds a whole number.</summary>
  internal static bool IsWhole(float value) => float.IsFinite(value) && value == MathF.Floor(value) && Math.Abs(value) < int.MaxValue;

  /// <summary>Whether these bytes read in this order look like the header of a SPIDER file.</summary>
  /// <remarks>
  /// There is no signature. The rule is Pillow's: NZ, NY, IFORM, NX, LABREC, LABBYT and LENBYT are whole numbers,
  /// IFORM is one of the six forms, and LABBYT = LABREC × LENBYT. Sizes have to be positive and the header has to hold
  /// at least the words up to IMGNUM.
  /// </remarks>
  internal static bool Fits(ReadOnlySpan<byte> header, bool isBigEndian) {
    if (header.Length < EssentialSize)
      return false;

    foreach (var word in (ReadOnlySpan<int>)[NZ, NY, IFORM, NX, LABREC, LABBYT, LENBYT, ISTACK, MAXIM])
      if (!IsWhole(Word(header, word, isBigEndian)))
        return false;

    var form = (int)Word(header, IFORM, isBigEndian);
    if (!Enum.IsDefined((SpiderForm)form))
      return false;

    var nz = Word(header, NZ, isBigEndian);
    var ny = Word(header, NY, isBigEndian);
    var nx = Word(header, NX, isBigEndian);
    var labrec = Word(header, LABREC, isBigEndian);
    var labbyt = Word(header, LABBYT, isBigEndian);
    var lenbyt = Word(header, LENBYT, isBigEndian);
    return nz is >= 1 or -1 && ny >= 1 && nx >= 1 && labrec >= 1 && lenbyt >= 4
           && labbyt >= EssentialSize && (long)labbyt == (long)labrec * (long)lenbyt && (int)labbyt % 4 == 0;
  }
}
