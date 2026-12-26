using System;
using System.IO;
using System.Security.Cryptography;

namespace FileFormat.Hds;

/// <summary>
/// One F4M <c>drmAdditionalHeader</c> (F4M 3.0 §11.8): the AMF0 <c>|AdditionalHeader</c> message a
/// Flash Access client sends for its licence, the set it belongs to (§11.9) and, for license rotation
/// (§10), the presentation time in seconds from which it applies.
/// </summary>
/// <param name="Id">The header's <c>id</c>, or null for the header that applies to media naming none.</param>
/// <param name="SetId">The <c>id</c> of its <c>drmAdditionalHeaderSet</c>, null outside a set or for the set without an ID.</param>
/// <param name="InSet">Whether the header belongs to a <c>drmAdditionalHeaderSet</c>.</param>
/// <param name="StartTimestamp">The <c>startTimestamp</c> in seconds, if stated.</param>
/// <param name="PrefetchDeadline">The <c>prefetchDeadline</c> in seconds, if stated.</param>
/// <param name="Data">The header bytes, decoded from base64 or read from its <c>url</c>.</param>
public sealed record HdsDrmHeader(string? Id, string? SetId, bool InSet, double? StartTimestamp, double? PrefetchDeadline, byte[] Data);

/// <summary>
/// The FLV encrypted-tag wire format of Adobe FLV 10.1 Annex F, as carried in HDS fragments.
/// </summary>
/// <remarks>
/// The tag keeps its AudioTagHeader or VideoTagHeader in clear (§E.4.1). An EncryptionTagHeader
/// follows: one filter (<c>Encryption</c> for header version 1, <c>SE</c> for selective encryption,
/// version 2), a UI24 parameter length and the parameters — a 16-byte IV, or for <c>SE</c> a flag
/// byte whose top bit says whether the packet is encrypted at all, followed by the IV only when it is.
/// The body is AES-128-CBC with RFC 2630 padding, always present (§F.3.3.1). How a Flash Access
/// client obtains the key is outside the specification, so the key must be supplied by the caller.
/// </remarks>
internal static class HdsEncryption {
  internal const int KEY_LENGTH = 16;
  private const int _BLOCK = 16;

  /// <summary>Length of the clear AudioTagHeader or VideoTagHeader at the start of a tag payload.</summary>
  private static int _ClearHeaderLength(int kind, ReadOnlySpan<byte> payload) {
    if (payload.IsEmpty)
      return 0;
    return kind switch {
      8 => (payload[0] >> 4) == 10 ? 2 : 1,
      9 => (payload[0] & 15) == 7 ? 5 : 1,
      _ => 0,
    };
  }

  /// <summary>
  /// Rewrites one filtered FLV tag (header, payload and PreviousTagSize) as the unfiltered tag it
  /// stands for: filter bit cleared, filter header removed and the body decrypted.
  /// </summary>
  internal static byte[] DecryptTag(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> key) {
    if (key.Length != KEY_LENGTH)
      throw new ArgumentException("An Adobe Access content key is 16 bytes (AES-128).", nameof(key));
    var kind = tag[0] & 31;
    var payload = tag[11..^4];
    var clear = _ClearHeaderLength(kind, payload);
    if (payload.Length < clear + 1)
      throw new InvalidDataException("Truncated FLV encryption tag header.");
    var at = clear;
    if (payload[at++] != 1)
      throw new InvalidDataException("FLV encryption tag header must name exactly one filter.");
    var end = payload[at..].IndexOf((byte)0);
    if (end < 0)
      throw new InvalidDataException("Unterminated FLV encryption filter name.");
    var name = payload.Slice(at, end);
    at += end + 1;
    if (payload.Length - at < 3)
      throw new InvalidDataException("Truncated FLV encryption filter parameters.");
    var length = (payload[at] << 16) | (payload[at + 1] << 8) | payload[at + 2];
    at += 3;
    if (length > payload.Length - at)
      throw new InvalidDataException("FLV encryption filter parameters exceed the tag.");
    var parameters = payload.Slice(at, length);
    var body = payload[(at + length)..];

    ReadOnlySpan<byte> iv;
    if (name.SequenceEqual("Encryption"u8)) {
      if (parameters.Length != _BLOCK)
        throw new InvalidDataException("FLV Encryption filter parameters must be a 16-byte IV.");
      iv = parameters;
    } else if (name.SequenceEqual("SE"u8)) {
      if (parameters.IsEmpty || (parameters[0] & 0x7F) != 0)
        throw new InvalidDataException("Invalid FLV selective-encryption filter parameters.");
      var encrypted = (parameters[0] & 0x80) != 0;
      if (parameters.Length != (encrypted ? 1 + _BLOCK : 1))
        throw new InvalidDataException("FLV selective-encryption IV length does not match its indicator.");
      iv = encrypted ? parameters[1..] : default;
    } else
      throw new NotSupportedException($"FLV encryption filter '{System.Text.Encoding.UTF8.GetString(name)}'.");

    byte[] plain;
    if (iv.IsEmpty)
      plain = body.ToArray();
    else {
      if (body.IsEmpty || body.Length % _BLOCK != 0)
        throw new InvalidDataException("FLV encrypted body is not a whole number of AES blocks.");
      using var aes = Aes.Create();
      aes.Key = key.ToArray();
      try {
        plain = aes.DecryptCbc(body, iv, PaddingMode.PKCS7);
      } catch (CryptographicException e) {
        throw new InvalidDataException("FLV encrypted body has invalid RFC 2630 padding; the content key is probably wrong.", e);
      }
    }

    var size = clear + plain.Length;
    if (size > 0xFFFFFF)
      throw new InvalidDataException("Decrypted FLV tag exceeds the FLV tag size.");
    var result = new byte[11 + size + 4];
    tag[..11].CopyTo(result);
    result[0] = (byte)(tag[0] & ~0x20);
    result[1] = (byte)(size >> 16);
    result[2] = (byte)(size >> 8);
    result[3] = (byte)size;
    payload[..clear].CopyTo(result.AsSpan(11));
    plain.CopyTo(result.AsSpan(11 + clear));
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(11 + size), (uint)(11 + size));
    return result;
  }
}
