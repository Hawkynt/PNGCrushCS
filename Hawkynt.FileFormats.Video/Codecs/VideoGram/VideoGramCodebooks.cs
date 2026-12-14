using System.Linq;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.VideoGram;

/// <summary>Logical variable-length codes documented for Alaris VideoGramPiX.</summary>
/// <remarks>
/// Numeric tables from https://wiki.multimedia.cx/index.php/VGPX (revision 15539).
/// The printed words are reversed individually: all six resulting trees are complete
/// prefix codes. This does not identify the bit order within packet bytes.
/// Component symbols retain their published values without interpreting them as signed
/// deltas. The tables are deliberately not exposed through a registered pixel codec.
/// </remarks>
internal static class VideoGramCodebooks {

  internal static readonly MpegVlcTable Intra = _Table("VideoGramPiX intra",
    ("0", 1), ("011", 2), ("111", 5), ("01", 9));

  internal static readonly MpegVlcTable Inter = _Table("VideoGramPiX inter",
    ("11", 0), ("00", 1), ("110", 2), ("11001", 3), ("01001", 4),
    ("0001", 5), ("00101", 6), ("10101", 7), ("1101", 8), ("010", 9));

  internal static readonly MpegVlcTable IntraWithRuns = _Table("VideoGramPiX intra with runs",
    ("00", 1), ("01", 2), ("011", 5), ("10", 9), ("111", 11));

  internal static readonly MpegVlcTable InterWithRuns = _Table("VideoGramPiX inter with runs",
    ("11", 0), ("00", 1), ("110", 2), ("11001", 3), ("01001", 4),
    ("0001", 5), ("000101", 6), ("010101", 7), ("1101", 8), ("010", 9),
    ("100101", 10), ("110101", 11));

  internal static readonly MpegVlcTable FirstComponent = _Table("VideoGramPiX first component",
    ("010100", 128), ("000", 120), ("001", 112), ("1010", 104),
    ("00100", 96), ("00101", 88), ("000010", 80), ("110101", 72),
    ("1010101", 64), ("00010101", 56), ("110010101", 48),
    ("10001110100", 40), ("01001110100", 32), ("010101110100", 24),
    ("110101110100", 16), ("01101110100", 8), ("00101110100", 248),
    ("011001110100", 240), ("111001110100", 232), ("011101110100", 224),
    ("111101110100", 216), ("00001110100", 208), ("010010101", 200),
    ("11110100", 192), ("0110100", 184), ("100010", 176),
    ("10010", 168), ("1101", 160), ("1100", 152), ("110", 144), ("11", 136));

  internal static readonly MpegVlcTable OtherComponents = _Table("VideoGramPiX second and third components",
    ("0", 128), ("001", 120), ("1101", 112), ("110101", 104),
    ("11010101", 96), ("01101010101", 88), ("110101010101", 80),
    ("011101010101", 72), ("111101010101", 248), ("010101010101", 240),
    ("00101010101", 232), ("001010101", 224), ("0010101", 216),
    ("00101", 208), ("11", 200));

  private static MpegVlcTable _Table(string name, params (string Code, int Value)[] printed)
    => new(name, printed.Select(entry => (new string(entry.Code.Reverse().ToArray()), entry.Value)).ToArray());
}
