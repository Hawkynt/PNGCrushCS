using System;

namespace FileFormat.Type1Font;

/// <summary>The encryption of a Type 1 font: chapter 7 of the Adobe Type 1 Font Format.</summary>
internal static class Type1Cipher {

  /// <summary>The key of the part behind <c>eexec</c>.</summary>
  public const ushort Eexec = 55665;

  /// <summary>The key of a charstring.</summary>
  public const ushort CharString = 4330;

  /// <summary>How many bytes stand before the text behind <c>eexec</c>, and before a charstring unless <c>lenIV</c> says otherwise.</summary>
  public const int Lead = 4;

  private const int _C1 = 52845, _C2 = 22719;

  public static byte[] Encrypt(ReadOnlySpan<byte> lead, ReadOnlySpan<byte> plain, ushort key) {
    var cipher = new byte[lead.Length + plain.Length];
    lead.CopyTo(cipher);
    plain.CopyTo(cipher.AsSpan(lead.Length));
    foreach (ref var value in cipher.AsSpan()) {
      value ^= (byte)(key >> 8);
      key = (ushort)((value + key) * _C1 + _C2);
    }

    return cipher;
  }

  public static byte[] Decrypt(ReadOnlySpan<byte> cipher, ushort key) {
    var plain = new byte[cipher.Length];
    for (var i = 0; i < cipher.Length; ++i) {
      plain[i] = (byte)(cipher[i] ^ (key >> 8));
      key = (ushort)((cipher[i] + key) * _C1 + _C2);
    }

    return plain;
  }
}
