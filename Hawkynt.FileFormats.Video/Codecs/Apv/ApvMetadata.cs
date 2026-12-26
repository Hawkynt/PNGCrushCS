using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>One <c>metadata_payload()</c> of RFC 9924, 8.1, kept as its bytes.</summary>
/// <param name="Type">payloadType: 4 ITU-T T.35, 5 mastering display, 6 content light level, 10 filler, 170 user-defined.</param>
/// <param name="Data">The payload's payloadSize bytes.</param>
internal sealed record ApvMetadataPayload(int Type, byte[] Data) {

  internal const int ITU_T_T35 = 4;
  internal const int MASTERING_DISPLAY = 5;
  internal const int CONTENT_LIGHT_LEVEL = 6;
  internal const int FILLER = 10;
  internal const int USER_DEFINED = 170;

  /// <summary>
  /// <c>metadata_mdcv()</c>, 8.2.3: the R, G, B primaries and the white point as 0.16 fixed point,
  /// the maximum luminance as 24.8 and the minimum as 18.14, in candelas per square metre.
  /// </summary>
  internal (ushort[] PrimariesX, ushort[] PrimariesY, ushort WhiteX, ushort WhiteY, uint MaximumLuminance, uint MinimumLuminance) MasteringDisplay() {
    if (this.Type != MASTERING_DISPLAY || this.Data.Length < 24)
      throw new InvalidDataException($"APV metadata type {this.Type} of {this.Data.Length} bytes is not a 24-byte mastering display colour volume.");

    var span = this.Data.AsSpan();
    var x = new ushort[3];
    var y = new ushort[3];
    for (var i = 0; i < 3; ++i) {
      x[i] = BinaryPrimitives.ReadUInt16BigEndian(span[(i * 4)..]);
      y[i] = BinaryPrimitives.ReadUInt16BigEndian(span[(i * 4 + 2)..]);
    }

    return (x, y, BinaryPrimitives.ReadUInt16BigEndian(span[12..]), BinaryPrimitives.ReadUInt16BigEndian(span[14..]),
      BinaryPrimitives.ReadUInt32BigEndian(span[16..]), BinaryPrimitives.ReadUInt32BigEndian(span[20..]));
  }

  /// <summary><c>metadata_cll()</c>, 8.2.4: MaxCLL and MaxFALL.</summary>
  internal (ushort MaxCll, ushort MaxFall) ContentLightLevel() {
    if (this.Type != CONTENT_LIGHT_LEVEL || this.Data.Length < 4)
      throw new InvalidDataException($"APV metadata type {this.Type} of {this.Data.Length} bytes is not a 4-byte content light level.");

    return (BinaryPrimitives.ReadUInt16BigEndian(this.Data), BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(2)));
  }
}

/// <summary>Reads and writes the <c>metadata()</c> PBU payload of RFC 9924, 5.3.10.</summary>
/// <remarks>
/// The syntax is the RFC's; FFmpeg's <c>cbs_apv_syntax_template.c</c> reads the same and served as the
/// check. Every payload is kept whole, including the types this package gives no meaning to, so a
/// caller can carry them on unchanged.
/// </remarks>
internal static class ApvMetadata {

  internal static List<ApvMetadataPayload> Parse(ReadOnlySpan<byte> pbuPayload) {
    if (pbuPayload.Length < 4)
      throw new InvalidDataException("An APV metadata PBU ends inside its metadata_size.");

    var size = BinaryPrimitives.ReadUInt32BigEndian(pbuPayload);
    if (size > (uint)(pbuPayload.Length - 4))
      throw new InvalidDataException($"An APV metadata PBU states metadata_size {size} with {pbuPayload.Length - 4} bytes after it.");

    var body = pbuPayload.Slice(4, (int)size);
    var payloads = new List<ApvMetadataPayload>();
    var at = 0;
    while (at < body.Length) {
      var type = _ReadExtended(body, ref at, "payload type");
      var length = _ReadExtended(body, ref at, "payload size");
      if (length > body.Length - at)
        throw new InvalidDataException($"APV metadata payload type {type} states {length} bytes with {body.Length - at} left in metadata_size.");

      payloads.Add(new(type, body.Slice(at, length).ToArray()));
      at += length;
    }

    for (var i = 4 + body.Length; i < pbuPayload.Length; ++i)
      if (pbuPayload[i] != 0xFF)
        throw new InvalidDataException($"An APV metadata PBU has the byte 0x{pbuPayload[i]:X2} after metadata_size, where only 0xFF filler may stand.");

    return payloads;
  }

  internal static byte[] Write(IEnumerable<ApvMetadataPayload> payloads) {
    using var body = new MemoryStream();
    foreach (var payload in payloads) {
      _WriteExtended(body, payload.Type);
      _WriteExtended(body, payload.Data.Length);
      body.Write(payload.Data);
    }

    var result = new byte[4 + body.Length];
    BinaryPrimitives.WriteUInt32BigEndian(result, (uint)body.Length);
    body.ToArray().CopyTo(result, 4);
    return result;
  }

  /// <summary>The 0xFF-extended byte value 5.3.10 codes payload types and sizes with.</summary>
  private static int _ReadExtended(ReadOnlySpan<byte> body, ref int at, string what) {
    var value = 0;
    while (true) {
      if (at >= body.Length)
        throw new InvalidDataException($"An APV metadata {what} runs past metadata_size.");

      var b = body[at++];
      if (value > 1 << 28)
        throw new InvalidDataException($"An APV metadata {what} runs to more 0xFF bytes than any metadata PBU can hold.");

      value += b;
      if (b != 0xFF)
        return value;
    }
  }

  private static void _WriteExtended(Stream body, int value) {
    while (value >= 0xFF) {
      body.WriteByte(0xFF);
      value -= 0xFF;
    }

    body.WriteByte((byte)value);
  }
}
