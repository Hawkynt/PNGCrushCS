using System;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>CRI's documented byte-to-symbol-sequence operation, independent of P256 packet syntax.</summary>
/// <remarks>
/// Based on CRI's original B256 description (2007-04-18),
/// https://web.archive.org/web/20070602010100/http://cri-ch.tv/iwai/363.shtml.
/// The article does not publish the P256 wire dictionaries. Callers must supply the codebook;
/// this helper alone cannot decode or encode a P256 frame. See cri-p256-spec.md.
/// </remarks>
internal static class B256SymbolCodec {

  private const int _CODEBOOK_SIZE = 256;

  /// <summary>Expands the codes into a bounded destination, returning the number of symbols written.</summary>
  /// <exception cref="ArgumentException">The codebook does not have 256 slots.</exception>
  /// <exception cref="InvalidDataException">A code has no nonempty entry or the destination is too short.</exception>
  public static int Decode(ReadOnlySpan<byte> codes, ReadOnlySpan<byte[]?> codebook, Span<byte> destination) {
    _ValidateCodebook(codebook);

    // Check the whole expansion before touching the destination, including overflow via subtraction.
    var length = 0;
    foreach (var code in codes) {
      if (codebook[code] is not { Length: > 0 } entry)
        throw new InvalidDataException($"B256 code {code} has no symbol sequence.");
      if (entry.Length > destination.Length - length)
        throw new InvalidDataException("B256 symbol expansion exceeds the destination.");

      length += entry.Length;
    }

    // The destination may be a slice of the same buffer as the encoded bytes.
    if (codes.Overlaps(destination))
      codes = codes.ToArray();

    var offset = 0;
    foreach (var code in codes) {
      var entry = codebook[code]!;
      entry.AsSpan().CopyTo(destination[offset..]);
      offset += entry.Length;
    }

    return length;
  }

  /// <summary>Finds the shortest exact sequence of codes in the supplied dictionary.</summary>
  /// <exception cref="ArgumentException">The codebook does not have 256 slots.</exception>
  /// <exception cref="InvalidDataException">The input cannot be represented with the supplied entries.</exception>
  public static byte[] Encode(ReadOnlySpan<byte> symbols, ReadOnlySpan<byte[]?> codebook) {
    _ValidateCodebook(codebook);
    if (symbols.IsEmpty)
      return [];

    // A phrase may prefix another phrase. A greedy match can strand an otherwise encodable suffix.
    // Work backwards: cost[i] is the minimum number of codes for the suffix beginning at i.
    var cost = new int[checked(symbols.Length + 1)];
    var selected = new byte[symbols.Length];
    Array.Fill(cost, int.MaxValue);
    cost[^1] = 0;

    for (var offset = symbols.Length - 1; offset >= 0; --offset) {
      var suffix = symbols[offset..];
      for (var code = 0; code < codebook.Length; ++code) {
        if (codebook[code] is not { Length: > 0 } entry || !suffix.StartsWith(entry))
          continue;

        var remaining = cost[offset + entry.Length];
        // Codes are visited in ascending order, so an equal cost keeps the lower code.
        if (remaining == int.MaxValue || remaining + 1 >= cost[offset])
          continue;

        cost[offset] = remaining + 1;
        selected[offset] = (byte)code;
      }
    }

    if (cost[0] == int.MaxValue)
      throw new InvalidDataException("B256 symbols cannot be represented by the supplied codebook.");

    var result = new byte[cost[0]];
    var position = 0;
    for (var i = 0; i < result.Length; ++i) {
      var code = selected[position];
      result[i] = code;
      position += codebook[code]!.Length;
    }

    return result;
  }

  private static void _ValidateCodebook(ReadOnlySpan<byte[]?> codebook) {
    if (codebook.Length != _CODEBOOK_SIZE)
      throw new ArgumentException("A B256 codebook must contain exactly 256 slots.", nameof(codebook));
  }
}
