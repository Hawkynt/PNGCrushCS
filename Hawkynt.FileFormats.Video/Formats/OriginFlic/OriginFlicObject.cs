using System;
using FileFormat.Core;

namespace FileFormat.OriginFlic;

/// <summary>A complete named animation or resource in an Origin FORM archive.</summary>
/// <param name="Tag">The four-byte IFF chunk identifier.</param>
/// <param name="NameBytes">The original eight-byte name field.</param>
/// <param name="Payload">The complete object data following its name.</param>
/// <param name="AlignmentByte">The byte that follows an odd-length object.</param>
public readonly record struct OriginFlicObject(CodecTag Tag, ReadOnlyMemory<byte> NameBytes,
  ReadOnlyMemory<byte> Payload, byte AlignmentByte = 0);
