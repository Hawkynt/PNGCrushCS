using System;
using System.IO;

namespace FileFormat.JpegXs;

/// <summary>The parameters of temporal coding: by how much coefficients are scaled, and which groups are refreshed in turn.</summary>
/// <param name="IntraShift">Left shift of coefficients that are not predicted.</param>
/// <param name="RefreshShift">Left shift of coefficients that stand in a group whose turn it is.</param>
/// <param name="DifferenceShift">Left shift of differences.</param>
/// <param name="RefreshCycles">For every band the group a cycle starts with and the binary logarithm of its length; empty without refresh.</param>
internal sealed record JpegXsTemporal(int IntraShift, int RefreshShift, int DifferenceShift, (byte First, byte Exponent)[] RefreshCycles) {

  /// <summary>Bit-plane groups that share a prediction flag; the only number the format allows.</summary>
  private const int _GroupsPerFlag = 8;

  private const int _LongestCycleExponent = 7;

  public static JpegXsTemporal None { get; } = new(0, 0, 0, []);

  /// <summary>Reads the body of a TPC marker segment.</summary>
  public static JpegXsTemporal Parse(ReadOnlySpan<byte> body) {
    if (body.Length < 4 || body.Length % 2 != 0)
      throw new InvalidDataException($"The JPEG XS temporal parameters have a length of {body.Length + 2}.");
    if (body[0] != _GroupsPerFlag)
      throw new InvalidDataException($"JPEG XS prediction flags for {body[0]} bit-plane groups are reserved.");

    // Two numbers of four bits with a sign.
    int intra = (sbyte)body[1] >> 4, refresh = (sbyte)(body[1] << 4) >> 4;
    var cycles = new (byte, byte)[body.Length / 2 - 1];
    for (var i = 0; i < cycles.Length; ++i) {
      cycles[i] = (body[2 + 2 * i], body[3 + 2 * i]);
      if (cycles[i].Item2 is 0 or > _LongestCycleExponent)
        throw new InvalidDataException($"The JPEG XS refresh cycle exponent {cycles[i].Item2} of band {i} is reserved.");
    }

    var highest = Math.Max(0, Math.Max(intra, refresh));
    return new(highest - intra, highest - refresh, highest, cycles);
  }

  /// <summary>Whether it is the turn of a group to be coded without the picture before, whatever its flag says.</summary>
  public bool Refreshes(int band, int group)
    => band < this.RefreshCycles.Length && (byte)(group - this.RefreshCycles[band].First) % (1 << this.RefreshCycles[band].Exponent) == 0;
}
