using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>The display a picture was graded on, <c>metadata_mdcv()</c> of RFC 9924, 8.2.3.</summary>
/// <param name="Red">CIE 1931 x and y of the red primary.</param>
/// <param name="Green">CIE 1931 x and y of the green primary.</param>
/// <param name="Blue">CIE 1931 x and y of the blue primary.</param>
/// <param name="White">CIE 1931 x and y of the white point.</param>
/// <param name="MaximumLuminance">Candelas per square metre, stored in steps of 1/256.</param>
/// <param name="MinimumLuminance">Candelas per square metre, stored in steps of 1/16384.</param>
public sealed record ApvMasteringDisplay(
  (double X, double Y) Red, (double X, double Y) Green, (double X, double Y) Blue, (double X, double Y) White,
  double MaximumLuminance, double MinimumLuminance);

/// <summary>One <c>metadata_payload()</c> of RFC 9924, 8.1, kept as its bytes.</summary>
/// <param name="Type">payloadType: 4 ITU-T T.35, 5 mastering display, 6 content light level, 10 filler, 170 user-defined.</param>
/// <param name="Data">The payload's payloadSize bytes.</param>
public sealed record ApvMetadataPayload(int Type, byte[] Data) {

  public const int ITU_T_T35 = 4;
  public const int MASTERING_DISPLAY = 5;
  public const int CONTENT_LIGHT_LEVEL = 6;
  public const int FILLER = 10;
  public const int USER_DEFINED = 170;

  private const int _MASTERING_DISPLAY_SIZE = 24;
  private const int _CONTENT_LIGHT_LEVEL_SIZE = 4;
  private const int _UUID_SIZE = 16;
  private const int _CHROMATICITY_BITS = 16;
  private const int _MAXIMUM_LUMINANCE_BITS = 8;
  private const int _MINIMUM_LUMINANCE_BITS = 14;

  /// <summary><c>metadata_mdcv()</c>, 8.2.3, every value rounded to the nearest step it is stored in.</summary>
  public static ApvMetadataPayload ForMasteringDisplay(ApvMasteringDisplay display) {
    ArgumentNullException.ThrowIfNull(display);
    var data = new byte[_MASTERING_DISPLAY_SIZE];
    var at = 0;
    foreach (var (x, y) in (ReadOnlySpan<(double, double)>)[display.Red, display.Green, display.Blue, display.White]) {
      BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)_ToFixed(x, _CHROMATICITY_BITS, ushort.MaxValue, "chromaticity"));
      BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at + 2), (ushort)_ToFixed(y, _CHROMATICITY_BITS, ushort.MaxValue, "chromaticity"));
      at += 4;
    }

    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), _ToFixed(display.MaximumLuminance, _MAXIMUM_LUMINANCE_BITS, uint.MaxValue, "maximum luminance"));
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + 4), _ToFixed(display.MinimumLuminance, _MINIMUM_LUMINANCE_BITS, uint.MaxValue, "minimum luminance"));
    return new(MASTERING_DISPLAY, data);
  }

  /// <summary><c>metadata_cll()</c>, 8.2.4: MaxCLL and MaxFALL in candelas per square metre.</summary>
  public static ApvMetadataPayload ForContentLightLevel(ushort maxCll, ushort maxFall) {
    var data = new byte[_CONTENT_LIGHT_LEVEL_SIZE];
    BinaryPrimitives.WriteUInt16BigEndian(data, maxCll);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), maxFall);
    return new(CONTENT_LIGHT_LEVEL, data);
  }

  /// <summary><c>metadata_itu_t_t35()</c>, 8.2.2. Behind country code 0xFF the first byte is the country code's extension.</summary>
  public static ApvMetadataPayload ForItuTT35(byte countryCode, ReadOnlySpan<byte> payload) => new(ITU_T_T35, [countryCode, .. payload]);

  /// <summary><c>metadata_user_defined()</c>, 8.2.5: the UUID in RFC 9562 byte order, then the data.</summary>
  public static ApvMetadataPayload ForUserDefined(Guid uuid, ReadOnlySpan<byte> payload)
    => new(USER_DEFINED, [.. uuid.ToByteArray(bigEndian: true), .. payload]);

  /// <summary>Reads a payload of type <see cref="MASTERING_DISPLAY"/>.</summary>
  public ApvMasteringDisplay MasteringDisplay() {
    if (this.Type != MASTERING_DISPLAY || this.Data.Length < _MASTERING_DISPLAY_SIZE)
      throw new InvalidDataException($"APV metadata type {this.Type} of {this.Data.Length} bytes is not a 24-byte mastering display colour volume.");

    return new(this._Chromaticity(0), this._Chromaticity(4), this._Chromaticity(8), this._Chromaticity(12),
      BinaryPrimitives.ReadUInt32BigEndian(this.Data.AsSpan(16)) / (double)(1 << _MAXIMUM_LUMINANCE_BITS),
      BinaryPrimitives.ReadUInt32BigEndian(this.Data.AsSpan(20)) / (double)(1 << _MINIMUM_LUMINANCE_BITS));
  }

  /// <summary>Reads a payload of type <see cref="CONTENT_LIGHT_LEVEL"/>.</summary>
  public (ushort MaxCll, ushort MaxFall) ContentLightLevel() {
    if (this.Type != CONTENT_LIGHT_LEVEL || this.Data.Length < _CONTENT_LIGHT_LEVEL_SIZE)
      throw new InvalidDataException($"APV metadata type {this.Type} of {this.Data.Length} bytes is not a 4-byte content light level.");

    return (BinaryPrimitives.ReadUInt16BigEndian(this.Data), BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(2)));
  }

  /// <summary>Whether the payload has the size and content section 8.2 gives its type.</summary>
  internal bool IsWellFormed => this.Type >= 0 && this.Type switch {
    ITU_T_T35 => this.Data.Length > (this.Data is [0xFF, ..] ? 1 : 0),
    MASTERING_DISPLAY => this.Data.Length == _MASTERING_DISPLAY_SIZE,
    CONTENT_LIGHT_LEVEL => this.Data.Length == _CONTENT_LIGHT_LEVEL_SIZE,
    FILLER => !this.Data.AsSpan().ContainsAnyExcept((byte)0xFF),
    USER_DEFINED => this.Data.Length >= _UUID_SIZE,
    _ => true,
  };

  private (double X, double Y) _Chromaticity(int at) => (
    BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(at)) / (double)(1 << _CHROMATICITY_BITS),
    BinaryPrimitives.ReadUInt16BigEndian(this.Data.AsSpan(at + 2)) / (double)(1 << _CHROMATICITY_BITS));

  private static uint _ToFixed(double value, int fractionBits, uint maximum, string what) {
    var scaled = Math.Round(value * (1 << fractionBits));
    return scaled >= 0 && scaled <= maximum
      ? (uint)scaled
      : throw new ArgumentOutOfRangeException(nameof(value), value, $"An APV mastering display cannot state this {what}.");
  }
}

/// <summary>Reads and writes the <c>metadata()</c> PBU payload of RFC 9924, 5.3.10.</summary>
/// <remarks>
/// The syntax is the RFC's; FFmpeg's <c>cbs_apv_syntax_template.c</c> reads the same and served as the
/// check. Every payload is kept whole, including the types this package gives no meaning to, so a
/// caller can carry them on unchanged.
/// </remarks>
public static class ApvMetadata {

  /// <summary>How many payloads FFmpeg and OpenAPV read from one access unit.</summary>
  internal const int MAXIMUM_PAYLOADS = 128;

  /// <summary>The metadata an access unit — a packet of an APV stream — carries for its primary frame.</summary>
  /// <remarks>That is every payload with the primary frame's <c>group_id</c>, or with group zero, which names no frame.</remarks>
  public static IReadOnlyList<ApvMetadataPayload> Read(ReadOnlySpan<byte> accessUnit) {
    var units = ApvAccessUnit.Split(accessUnit);
    var primary = units.FindIndex(static u => u.Type == ApvPbu.PRIMARY_FRAME);
    var payloads = new List<ApvMetadataPayload>();
    foreach (var unit in units)
      if (unit.Type == ApvPbu.METADATA && (unit.GroupId == 0 || primary >= 0 && unit.GroupId == units[primary].GroupId))
        payloads.AddRange(Parse(accessUnit.Slice(unit.Offset, unit.Length)));

    return payloads;
  }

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
