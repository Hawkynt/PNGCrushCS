using System;
using System.Security.Cryptography;

namespace FileFormat.Lytro;

/// <summary>One component of a Lytro light field package: an <c>LFM</c> table of contents or an <c>LFC</c> content block.</summary>
/// <param name="Kind">The fourth magic byte: <c>'M'</c> (metadata / table of contents) or <c>'C'</c> (content).</param>
/// <param name="Name">The 80-byte name field without its padding, normally <c>sha1-</c> and 40 hex digits.</param>
/// <param name="Data">The payload, without the zero padding that follows it.</param>
public sealed record LytroSection(char Kind, string Name, byte[] Data) {

  /// <summary>Whether <see cref="Name"/> is <c>sha1-</c> followed by the SHA-1 of <see cref="Data"/>.</summary>
  /// <remarks>Lytro names every component by the hash of its payload; the table of contents refers to them by these names.</remarks>
  public bool HashMatches {
    get {
      if (!this.Name.StartsWith("sha1-", StringComparison.Ordinal) || this.Name.Length != 45)
        return false;

      var expected = Convert.ToHexStringLower(SHA1.HashData(this.Data));
      return string.Equals(this.Name[5..], expected, StringComparison.OrdinalIgnoreCase);
    }
  }
}
