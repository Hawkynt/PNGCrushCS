using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cyclemania;

/// <summary>Indexed Cyclemania animations, stored as four files with the same basename.</summary>
/// <remarks>The envelope used by the registry is private transport, not a native file signature.</remarks>
public sealed class CyclemaniaContainer : IVideoContainerReader<CyclemaniaContainer> {
  internal const int HeaderSize = 12;
  internal const int PaletteSize = 776;
  private static ReadOnlySpan<byte> _EnvelopeMagic => "HCYCLEMANIA1"u8;
  private const int _ENVELOPE_SIZE = 28;
  private readonly ReadOnlyMemory<byte> _hed, _col, _frm, _vid;

  private CyclemaniaContainer(ReadOnlyMemory<byte> hed, ReadOnlyMemory<byte> col, ReadOnlyMemory<byte> frm, ReadOnlyMemory<byte> vid) {
    this._hed = hed;
    this._col = col;
    this._frm = frm;
    this._vid = vid;
  }

  public static string PrimaryExtension => ".hed";
  public static string[] FileExtensions => [".hed"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith(_EnvelopeMagic) ? true : null;

  public static CyclemaniaContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static CyclemaniaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < _ENVELOPE_SIZE || !data.AsSpan().StartsWith(_EnvelopeMagic))
      throw new NotSupportedException("Cyclemania needs its .hed, .col, .frm and .vid files; a native HED alone cannot be opened.");
    var parts = new ReadOnlyMemory<byte>[4];
    var at = _ENVELOPE_SIZE;
    for (var i = 0; i < parts.Length; ++i) {
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12 + 4 * i));
      if (length > data.Length - at)
        throw new InvalidDataException("A Cyclemania transport part extends beyond its envelope.");
      parts[i] = data.AsMemory(at, (int)length);
      at += (int)length;
    }
    if (at != data.Length)
      throw new InvalidDataException("Unexpected bytes after the Cyclemania transport envelope.");
    return Open(parts[0], parts[1], parts[2], parts[3]);
  }

  public static CyclemaniaContainer FromFile(FileInfo file) => FromBytes(ReadSelfContained(file));

  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var directory = file.Directory ?? throw new FileNotFoundException("Cyclemania directory not found.", file.FullName);
    var stem = Path.GetFileNameWithoutExtension(file.Name);
    byte[] Part(string extension) {
      var matches = directory.EnumerateFiles().Where(candidate =>
        string.Equals(Path.GetFileNameWithoutExtension(candidate.Name), stem, StringComparison.OrdinalIgnoreCase)
        && string.Equals(candidate.Extension, extension, StringComparison.OrdinalIgnoreCase)).ToArray();
      if (matches.Length != 1)
        throw new FileNotFoundException($"Cyclemania needs exactly one {extension} companion.", Path.Combine(directory.FullName, stem + extension));
      return File.ReadAllBytes(matches[0].FullName);
    }
    return Pack([Part(".hed"), Part(".col"), Part(".frm"), Part(".vid")]);
  }

  internal static byte[] Pack(IReadOnlyList<byte[]> parts) {
    var length = _ENVELOPE_SIZE;
    foreach (var part in parts)
      length = checked(length + part.Length);
    var result = new byte[length];
    _EnvelopeMagic.CopyTo(result);
    var at = _ENVELOPE_SIZE;
    for (var i = 0; i < parts.Count; ++i) {
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12 + i * 4), parts[i].Length);
      parts[i].CopyTo(result, at);
      at += parts[i].Length;
    }
    return result;
  }

  public static CyclemaniaContainer Open(ReadOnlyMemory<byte> hed, ReadOnlyMemory<byte> col, ReadOnlyMemory<byte> frm, ReadOnlyMemory<byte> vid) {
    if (hed.Length < HeaderSize || (hed.Length - HeaderSize) % 4 != 0)
      throw new InvalidDataException("Cyclemania HED has an incomplete header or size table.");
    if (col.Length != PaletteSize)
      throw new InvalidDataException("Cyclemania COL must contain 776 bytes.");
    if (frm.Length <= 4)
      throw new InvalidDataException("Cyclemania FRM has no first frame.");
    var count = BinaryPrimitives.ReadUInt32LittleEndian(hed.Span);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(hed.Span[4..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(hed.Span[6..]);
    var entries = (hed.Length - HeaderSize) / 4;
    if (width == 0 || height == 0 || count == 0)
      throw new InvalidDataException("Cyclemania HED declares an empty movie.");
    if (entries == 0 && (count > 1 || !vid.IsEmpty))
      throw new NotSupportedException("Cyclemania VID without a HED frame-size table is unsupported.");
    if (count != entries && count != (long)entries + 1)
      throw new InvalidDataException("Cyclemania HED frame count does not match its size table.");
    var size = BinaryPrimitives.ReadUInt32LittleEndian(frm.Span);
    if (size != frm.Length && size != frm.Length - 4)
      throw new InvalidDataException("Cyclemania FRM size does not match its first frame.");
    return new(hed, col, frm, vid);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CyclemaniaContainer container) => [new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    CodecId = "cyclemania",
    Width = BinaryPrimitives.ReadUInt16LittleEndian(container._hed.Span[4..]),
    Height = BinaryPrimitives.ReadUInt16LittleEndian(container._hed.Span[6..]),
    BitsPerPixel = 8,
    DeclaredFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(container._hed.Span),
    CodecPrivateData = container._col,
    ContainerPrivateData = container._hed[..HeaderSize],
  }];

  public static IEnumerable<CodedPacket> ReadPackets(CyclemaniaContainer container) {
    yield return new(0, container._frm[4..], IsKeyFrame: true, ContainerPrivateData: container._frm[..4]);
    var at = 0;
    for (var i = HeaderSize; i < container._hed.Length; i += 4) {
      var length = BinaryPrimitives.ReadUInt32LittleEndian(container._hed.Span[i..]);
      if (length == 0 || length > container._vid.Length - at)
        throw new InvalidDataException($"Cyclemania VID frame {(i - HeaderSize) / 4 + 1} has an invalid or truncated size.");
      yield return new(0, container._vid.Slice(at, (int)length));
      at += (int)length;
    }
    if (at != container._vid.Length)
      throw new InvalidDataException("Cyclemania VID contains bytes outside its HED size table.");
  }

  public static VideoMetadata Metadata(CyclemaniaContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, CodecTag.None)] };
}
