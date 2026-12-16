using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// A bounded view of a Microsoft Office Camcorder Video (CGDI) command record.
/// This describes the record envelope only, not the semantics of the drawing operation.
/// </summary>
public readonly ref struct CgdiRecord {

  internal const int HEADER_SIZE = 10;

  internal CgdiRecord(ReadOnlySpan<byte> bytes) => this.Bytes = bytes;

  /// <summary>The entire record, including its length field.</summary>
  public ReadOnlySpan<byte> Bytes { get; }

  /// <summary>The drawing command identifier; unknown values are preserved.</summary>
  public ushort Command => BinaryPrimitives.ReadUInt16LittleEndian(this.Bytes[4..]);

  /// <summary>The four header bytes whose meaning is unresolved.</summary>
  public ReadOnlySpan<byte> OpaqueHeader => this.Bytes.Slice(6, 4);

  /// <summary>Command-specific arguments, without interpretation.</summary>
  public ReadOnlySpan<byte> Arguments => this.Bytes[HEADER_SIZE..];
}

/// <summary>
/// Inspects the length-prefixed drawing commands in one CGDI packet without executing them.
/// This is not a pixel decoder. The documented envelope and unverified assumptions are recorded
/// in SPEC.md beside this file.
/// </summary>
public ref struct CgdiRecordReader(ReadOnlySpan<byte> packet) {

  private ReadOnlySpan<byte> _remaining = packet;

  /// <summary>
  /// Returns the next complete record, or false at the exact end of the packet.
  /// A malformed record throws without consuming any of that record.
  /// The result is only valid when this method returns true.
  /// </summary>
  /// <exception cref="InvalidDataException">The record header or payload is truncated,
  /// or the declared length is smaller than the header.</exception>
  public bool TryRead(out CgdiRecord record) {
    record = default;
    if (this._remaining.IsEmpty)
      return false;

    if (this._remaining.Length < CgdiRecord.HEADER_SIZE)
      throw new InvalidDataException("A CGDI command record has a truncated header.");

    var length = BinaryPrimitives.ReadUInt32LittleEndian(this._remaining);
    if (length < CgdiRecord.HEADER_SIZE || length > (uint)this._remaining.Length)
      throw new InvalidDataException(
        $"A CGDI command record declares {length} bytes with {this._remaining.Length} bytes remaining.");

    // The checked envelope guarantees that the conversion and both slices are in bounds.
    record = new(this._remaining[..(int)length]);
    this._remaining = this._remaining[(int)length..];
    return true;
  }
}
