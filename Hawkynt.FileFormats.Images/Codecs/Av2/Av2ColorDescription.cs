using System;

namespace FileFormat.Codecs.Av2;

/// <summary>What the content interpretation unit tells of the colours; the numbers are those of ITU-T H.273.</summary>
/// <param name="ChromaLocation">Position of the chroma samples of the top field, or 6 when it is not given.</param>
internal sealed record Av2ColorDescription(int Primaries, int Transfer, int Matrix, bool IsFullRange, int ChromaLocation) {
  private const int _Unspecified = 2;
  private const int _UnspecifiedLocation = 6;

  public static Av2ColorDescription Unknown { get; } = new(_Unspecified, _Unspecified, _Unspecified, false, _UnspecifiedLocation);

  internal static Av2ColorDescription Read(Av2BitReader reader) {
    reader.ReadBits(2);
    var hasColors = reader.ReadFlag();
    var hasLocation = reader.ReadFlag();
    reader.ReadBits(4);
    var (primaries, transfer, matrix, isFullRange) = (_Unspecified, _Unspecified, _Unspecified, false);
    if (hasColors) {
      (primaries, transfer, matrix) = reader.ReadRiceGolomb(2) switch {
        0 => (reader.ReadBits(8), reader.ReadBits(8), reader.ReadBits(8)),
        1 => (1, 1, 1),
        2 => (9, 16, 9),
        3 => (9, 18, 9),
        4 => (1, 13, 0),
        5 => (1, 13, 5),
        _ => (_Unspecified, _Unspecified, _Unspecified),
      };
      isFullRange = reader.ReadFlag();
    }

    return new(primaries, transfer, matrix, isFullRange, hasLocation ? reader.ReadUvlc() : _UnspecifiedLocation);
  }
}
