using System.IO;

namespace FileFormat.Jpeg;

/// <summary>The conditioning a DAC segment sets for the arithmetic coder (ITU-T T.81 B.2.4.3, F.1.4.4).</summary>
/// <remarks>
/// A file without a DAC segment uses the defaults of T.81 F.1.4.4.1.4 and F.1.4.4.2.1: L = 0 and
/// U = 1 for every DC table, Kx = 5 for every AC table. A segment changes only the tables it names,
/// and stays in force for the scans after it until another one changes them again.
/// </remarks>
internal sealed class JpegArithmeticConditioning {

  /// <summary>How many conditioning tables of each class a scan may select.</summary>
  public const int TableCount = 4;

  /// <summary>Per DC table, the lower bound L of the small-difference band.</summary>
  public byte[] DcLower { get; } = new byte[TableCount];

  /// <summary>Per DC table, the upper bound U of the small-difference band.</summary>
  public byte[] DcUpper { get; } = [1, 1, 1, 1];

  /// <summary>Per AC table, the coefficient index Kx up to which the low magnitude contexts are used.</summary>
  public byte[] AcK { get; } = [5, 5, 5, 5];

  /// <summary>Takes in a DAC segment's body.</summary>
  /// <exception cref="InvalidDataException">The segment names a table this decoder has no room for, or sets L above U.</exception>
  public void Read(byte[] data, int offset, int length) {
    var end = offset + length;
    if (end > data.Length)
      throw new InvalidDataException("DAC segment runs past the end of the file.");

    for (; offset + 1 < end; offset += 2) {
      var tableClass = data[offset] >> 4;
      var table = data[offset] & 0x0F;
      var value = data[offset + 1];
      if (table >= TableCount || tableClass > 1)
        throw new InvalidDataException($"DAC segment names conditioning table {tableClass}/{table}; only 0-3 of DC (0) and AC (1) exist.");

      // T.81 wants Kx in 1-63; libjpeg takes any byte, and so does this, since the value only
      // chooses between two sets of statistics bins.
      if (tableClass == 1) {
        this.AcK[table] = value;
        continue;
      }

      var lower = (byte)(value & 0x0F);
      var upper = (byte)(value >> 4);
      if (lower > upper)
        throw new InvalidDataException($"DAC segment sets L = {lower} above U = {upper}.");

      this.DcLower[table] = lower;
      this.DcUpper[table] = upper;
    }
  }
}
