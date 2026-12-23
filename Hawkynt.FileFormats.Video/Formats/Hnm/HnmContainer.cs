using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Hnm;

/// <summary>Demuxes the two early Cryo HNM generations, retaining palette, frame/control and VOC records.</summary>
/// <remarks>Wire layout from OpenRakis LOGO (Apache-2.0) and MultimediaWiki HNM (1); see hnm01-container-spec.md.
/// No picture or sound decoding is performed. HNM0 timing depends on the game; HNM1 does not state a rate.</remarks>
[FormatMimeType("video/x-cryo-hnm")]
[FormatDetectionPriority(999)]
public sealed class HnmContainer : IVideoContainerReader<HnmContainer> {

  internal static readonly CodecTag Hnm0 = CodecTag.FromCharacters("hnm0");
  internal static readonly CodecTag Hnm1 = CodecTag.FromCharacters("hnm1");
  internal static readonly CodecTag Voc = CodecTag.FromCharacters("VOC ");
  internal const ushort SoundTag = 0x6473;
  private const ushort _PALETTE_TAG = 0x6C70;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _headerSize;
  private readonly bool _versionOne;
  private readonly ReadOnlyMemory<byte> _palette;
  private readonly uint[] _offsets;

  private HnmContainer(ReadOnlyMemory<byte> data, int headerSize, bool versionOne, ReadOnlyMemory<byte> palette, uint[] offsets) {
    this._data = data;
    this._headerSize = headerSize;
    this._versionOne = versionOne;
    this._palette = palette;
    this._offsets = offsets;
  }

  public static string PrimaryExtension => ".hnm";
  public static string[] FileExtensions => [".hnm"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (_HasLegacyHnm0Signature(header) || _HasRawHnm0Signature(header) || _HasCompressedHnm0Signature(header))
      return true;
    if (header.Length < 4)
      return null;

    var size = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (size < 12)
      return null;
    var knownSize = size is 0x006C or 0x4000;
    // The registry supplies at most 4096 bytes; only the known large header may be partial.
    if (!knownSize && header.Length - 2 < size)
      return null;

    try {
      var end = 2 + PaletteLength(header[2..Math.Min(header.Length, size)], true);
      if (header.Length < size)
        return true;
      var offsets = _ReadOffsets(header[..size], end);
      if (knownSize)
        return true;
      // Other sizes have no fixed magic: demand a complete index and an agreeing first record.
      for (var i = 1; i < offsets.Length; ++i)
        if (offsets[i] - offsets[i - 1] is < 2 or > ushort.MaxValue)
          return null;
      return BinaryPrimitives.ReadUInt16LittleEndian(header[size..]) == offsets[1] ? true : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private static bool _HasLegacyHnm0Signature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[2] == 0x55 && header[3] == 0x56
      && BinaryPrimitives.ReadUInt16LittleEndian(header) is 0x01AA or 0x01B4;

  // OpenRakis's raw full-screen fixture supplies a second, structural signature.
  private static bool _HasRawHnm0Signature(ReadOnlySpan<byte> header) {
    if (header.Length < 13)
      return false;
    var size = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (size < 3 || size > header.Length - 10)
      return false;
    var record = header[size..];
    if (BinaryPrimitives.ReadUInt16LittleEndian(record) != 64010
        || BinaryPrimitives.ReadUInt16LittleEndian(record[2..]) != 320
        || BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) != 0xFEC8
        || BinaryPrimitives.ReadUInt32LittleEndian(record[6..]) != 0)
      return false;
    try {
      _ = PaletteLength(header[2..size], false);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  // The original films' picture records carry an HSQ preamble: expanded length, zero, packed length
  // and a salt making the six bytes sum to 171. A palette record that ends on its terminator followed
  // by such a record is a third structural signature; an HNM1 header never ends on its terminator,
  // because its frame index follows the palette.
  private static bool _HasCompressedHnm0Signature(ReadOnlySpan<byte> header) {
    if (header.Length < 4)
      return false;
    var size = BinaryPrimitives.ReadUInt16LittleEndian(header);
    if (size < 3 || size > header.Length - 12)
      return false;
    int paletteEnd;
    try {
      paletteEnd = 2 + PaletteLength(header[2..size], false);
    } catch (InvalidDataException) {
      return false;
    }
    if (size - paletteEnd > 1 || (size > paletteEnd && header[paletteEnd] != 0xFF))
      return false;

    var record = header[size..];
    var length = BinaryPrimitives.ReadUInt16LittleEndian(record);
    var word = BinaryPrimitives.ReadUInt16LittleEndian(record[2..]);
    if (length < 12 || (word & 0x1E00) != 0x0200 || (word & 511) is 0 or > 320 || record[4] is 0 or > 200
        || record[5] is not (0xFE or 0xFF) || record[8] != 0
        || BinaryPrimitives.ReadUInt16LittleEndian(record[9..]) != length - 6)
      return false;
    var sum = 0;
    foreach (var b in record.Slice(6, 6))
      sum += b;
    return (sum & 255) == 171;
  }

  public static HnmContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static HnmContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 4)
      throw new InvalidDataException("The HNM header is truncated.");
    if (_HasLegacyHnm0Signature(data) || _HasRawHnm0Signature(data) || _HasCompressedHnm0Signature(data))
      return FromBytes(data, 0);
    if (BinaryPrimitives.ReadUInt16LittleEndian(data) is 0x006C or 0x4000 || MatchesSignature(data) == true)
      return FromBytes(data, 1);
    throw new NotSupportedException("The file does not have a known Cryo HNM0 or HNM1 signature; select the version explicitly if known.");
  }

  /// <summary>Opens a known HNM generation without relying on its heuristic signature.</summary>
  public static HnmContainer FromBytes(byte[] data, int version) {
    ArgumentNullException.ThrowIfNull(data);
    if (version is not (0 or 1))
      throw new ArgumentOutOfRangeException(nameof(version), "Early Cryo HNM has versions 0 and 1.");
    if (data.Length < 3)
      throw new InvalidDataException("The HNM header is truncated.");

    var size = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var versionOne = version == 1;
    if (size < (versionOne ? 12 : 3) || size > data.Length)
      throw new InvalidDataException("The HNM initial palette/header record is truncated or invalid.");

    var paletteLength = PaletteLength(data.AsSpan(2, size - 2), versionOne);
    if (!versionOne)
      return new(data, size, false, data.AsMemory(2, size - 2), []);

    var offsets = _ReadOffsets(data.AsSpan(0, size), 2 + paletteLength);
    return new(data, size, true, data.AsMemory(2, paletteLength), offsets);
  }

  public static HnmContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  // Returns the number of bytes through the terminator, not any following padding.
  internal static int PaletteLength(ReadOnlySpan<byte> data, bool versionOne) {
    var at = 0;
    while (at < data.Length) {
      var start = data[at++];
      if (!versionOne && start == 0xFF)
        return at;
      if (at == data.Length)
        break;
      var count = (int)data[at++];
      if (versionOne && start == 0xFF && count == 0xFF)
        return at;
      if (versionOne && count == 0)
        count = 256;
      if (start + count > 256 || count * 3 > data.Length - at)
        throw new InvalidDataException("An HNM palette range extends outside the palette or record.");
      at += count * 3;
    }
    throw new InvalidDataException("The HNM palette has no complete terminator.");
  }

  private static uint[] _ReadOffsets(ReadOnlySpan<byte> header, int at) {
    while (at < header.Length && header[at] == 0xFF)
      ++at;
    var bytes = header.Length - at;
    if (bytes < 8 || bytes % 4 != 0)
      throw new InvalidDataException("HNM1 needs an index of at least two complete offsets.");

    var offsets = new uint[bytes / 4];
    for (var i = 0; i < offsets.Length; ++i) {
      var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + i * 4)..]);
      if (i == 0 ? offset != 0 : offset <= offsets[i - 1])
        throw new InvalidDataException("The HNM1 index must start at zero and increase.");
      offsets[i] = offset;
    }
    return offsets;
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HnmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = new byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)container._headerSize);
    var video = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = container._versionOne ? Hnm1 : Hnm0,
      Width = 320,
      Height = 200,
      BitsPerPixel = 8,
      DeclaredFrameCount = container._versionOne ? container._offsets.Length - 1 : null,
      CodecPrivateData = container._palette,
      ContainerPrivateData = container._versionOne ? header : container._HasTerminalRecord() ? new byte[2] : ReadOnlyMemory<byte>.Empty,
    };
    return container._versionOne && container._HasSound()
      ? [video, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = Voc }]
      : [video];
  }

  private bool _HasTerminalRecord() {
    var at = this._headerSize;
    while (this._data.Length - at >= 2) {
      var size = BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[at..]);
      if (size == 0)
        return this._data.Length - at == 2;
      if (size < 6 || size > this._data.Length - at)
        return false;
      at += size;
    }
    return false;
  }

  private bool _HasSound() {
    // Sound has no declaration in the header. Inspect only chunk headers, stopping at the first
    // sound record or a damaged superchunk; the lazy packet walk reports damage to the caller.
    for (var i = 0; i < this._offsets.Length - 1; ++i) {
      try {
        var payload = this._Superchunk(i);
        var videoAt = VideoOffset(payload.Span);
        for (var at = 0; at < videoAt;) {
          if (BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[at..]) == SoundTag)
            return true;
          at += TypedChunkLength(payload.Span, at);
        }
      } catch (InvalidDataException) {
        return false;
      }
    }
    return false;
  }

  private ReadOnlyMemory<byte> _Superchunk(int index) {
    var at = this._headerSize + (long)this._offsets[index];
    var size = (long)this._offsets[index + 1] - this._offsets[index];
    if (size is < 2 or > ushort.MaxValue || at + size > this._data.Length)
      throw new InvalidDataException($"HNM1 superchunk {index} is truncated or has an invalid indexed size.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(this._data.Span[(int)at..]) != size)
      throw new InvalidDataException($"HNM1 superchunk {index} disagrees with its index.");
    return this._data.Slice((int)at + 2, (int)size - 2);
  }

  // Walk only the typed prefix. The frame header is not a typed chunk and has no size field.
  internal static int VideoOffset(ReadOnlySpan<byte> payload) {
    if (IsRmPlaceholder(payload))
      return payload.Length;
    var at = 0;
    while (payload.Length - at >= 4) {
      var tag = BinaryPrimitives.ReadUInt16LittleEndian(payload[at..]);
      if ((tag & 0x7000) == 0)
        return at;
      var size = BinaryPrimitives.ReadUInt16LittleEndian(payload[(at + 2)..]);
      if (size < 4 || size > payload.Length - at)
        throw new InvalidDataException("An HNM1 typed chunk exceeds its superchunk.");
      if (tag == _PALETTE_TAG)
        ValidatePaletteUpdate(payload.Slice(at + 4, size - 4));
      at += size;
    }
    if (at == payload.Length)
      return at; // a complete typed-only or empty superchunk
    throw new InvalidDataException("The HNM1 superchunk ends in an incomplete chunk header.");
  }

  internal static bool IsRmPlaceholder(ReadOnlySpan<byte> payload)
    => payload.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(payload) == 0x00004D52;

  internal static int TypedChunkLength(ReadOnlySpan<byte> payload, int at)
    => at == 0 && IsRmPlaceholder(payload) ? 4 : BinaryPrimitives.ReadUInt16LittleEndian(payload[(at + 2)..]);

  internal static void ValidatePaletteUpdate(ReadOnlySpan<byte> block) {
    var end = PaletteLength(block, true);
    foreach (var value in block[end..])
      if (value != 0xFF)
        throw new InvalidDataException("HNM1 palette update contains non-padding bytes after its terminator.");
  }

  public static IEnumerable<CodedPacket> ReadPackets(HnmContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    if (!container._versionOne) {
      var at = container._headerSize;
      while (at < container._data.Length) {
        if (container._data.Length - at < 2)
          throw new InvalidDataException("The HNM0 record size is truncated.");
        var size = BinaryPrimitives.ReadUInt16LittleEndian(container._data.Span[at..]);
        if (size == 0 && container._data.Length - at == 2)
          yield break;
        if (size < 6 || size > container._data.Length - at)
          throw new InvalidDataException($"HNM0 record at byte {at} is truncated or has an invalid size.");
        yield return new(0, container._data.Slice(at + 2, size - 2));
        at += size;
      }
      yield break;
    }

    for (var i = 0; i < container._offsets.Length - 1; ++i)
      foreach (var packet in ReadPacketsAtSuperchunk(container, i))
        yield return packet;

    if (container._headerSize + (long)container._offsets[^1] != container._data.Length)
      throw new InvalidDataException("The HNM1 index does not end at the end of the file.");
  }

  /// <summary>Uses the HNM1 index to read the sound and picture packets of one superchunk.</summary>
  /// <remarks>This seeks to coded packets, not necessarily independently decodable pictures.</remarks>
  public static IEnumerable<CodedPacket> ReadPacketsAtSuperchunk(HnmContainer container, int superchunkIndex) {
    _ValidateSuperchunkIndex(container, superchunkIndex);
    var payload = container._Superchunk(superchunkIndex);
    var videoAt = VideoOffset(payload.Span);
    for (var at = 0; at < videoAt;) {
      var size = TypedChunkLength(payload.Span, at);
      if (BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[at..]) == SoundTag)
        yield return new(1, payload.Slice(at + 4, size - 4));
      at += size;
    }
    yield return new(0, payload[videoAt..], ContainerPrivateData: payload[..videoAt]);
  }

  /// <summary>Applies the HNM1 initial palette and all updates through the selected superchunk.</summary>
  /// <remarks>The input is the caller's 256 RGB triplets, including game-supplied colors. The wire
  /// values are retained as-is, and colors never set by the file remain unchanged. Invalid input
  /// leaves the destination unmodified.</remarks>
  public static void ApplyPaletteAtSuperchunk(HnmContainer container, int superchunkIndex, Span<byte> palette) {
    _ValidateSuperchunkIndex(container, superchunkIndex);
    if (palette.Length != 768)
      throw new ArgumentException("An HNM palette has exactly 256 RGB triplets.", nameof(palette));
    Span<byte> updated = stackalloc byte[768];
    palette.CopyTo(updated);
    ApplyPaletteBlock(container._palette.Span, updated, true);
    for (var i = 0; i <= superchunkIndex; ++i) {
      var payload = container._Superchunk(i).Span;
      ApplyPacketPalette(payload[..VideoOffset(payload)], updated);
    }
    updated.CopyTo(palette);
  }

  internal static void ApplyPacketPalette(ReadOnlySpan<byte> prefix, Span<byte> palette) {
    if (VideoOffset(prefix) != prefix.Length)
      throw new InvalidDataException("HNM1 packet-private data must contain only typed chunks.");
    for (var at = 0; at < prefix.Length;) {
      var size = TypedChunkLength(prefix, at);
      if (BinaryPrimitives.ReadUInt16LittleEndian(prefix[at..]) == _PALETTE_TAG)
        ApplyPaletteBlock(prefix.Slice(at + 4, size - 4), palette, true);
      at += size;
    }
  }

  internal static void ApplyPaletteBlock(ReadOnlySpan<byte> block, Span<byte> palette, bool versionOne) {
    var end = PaletteLength(block, versionOne) - (versionOne ? 2 : 1);
    for (var at = 0; at < end;) {
      var start = block[at++];
      var count = (int)block[at++];
      if (versionOne && count == 0)
        count = 256;
      block.Slice(at, count * 3).CopyTo(palette[(start * 3)..]);
      at += count * 3;
    }
  }

  private static void _ValidateSuperchunkIndex(HnmContainer container, int superchunkIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if (!container._versionOne)
      throw new NotSupportedException("HNM0 has no superchunk index.");
    if ((uint)superchunkIndex >= (uint)(container._offsets.Length - 1))
      throw new ArgumentOutOfRangeException(nameof(superchunkIndex));
  }

  public static IEnumerable<CodedPacket> ReadPackets(HnmContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(HnmContainer container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };
}
