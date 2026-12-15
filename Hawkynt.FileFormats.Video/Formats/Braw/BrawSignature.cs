using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Braw;

/// <summary>Locates a BRAW sample description without reading or copying media payloads.</summary>
/// <remarks>
/// Detection may need to reach a movie atom after gigabytes of mdat. Only atom headers and the
/// handler/description prefixes are read, and every child is bounded by its parent. The full MOV
/// parser remains responsible for all sample tables and metadata.
/// </remarks>
internal ref struct BrawSignature {

  private readonly ReadOnlySpan<byte> _data;
  private readonly Stream? _stream;
  private readonly long _length;

  internal BrawSignature(ReadOnlySpan<byte> data) {
    this._data = data;
    this._stream = null;
    this._length = data.Length;
  }

  internal BrawSignature(Stream stream) {
    this._data = default;
    this._stream = stream;
    this._length = stream.Length;
  }

  private readonly record struct _Box(CodecTag Type, long Body, long End);

  private static readonly CodecTag _MOVIE = CodecTag.FromCharacters("moov");
  private static readonly CodecTag _TRACK = CodecTag.FromCharacters("trak");
  private static readonly CodecTag _MEDIA = CodecTag.FromCharacters("mdia");
  private static readonly CodecTag _HANDLER = CodecTag.FromCharacters("hdlr");
  private static readonly CodecTag _INFORMATION = CodecTag.FromCharacters("minf");
  private static readonly CodecTag _TABLE = CodecTag.FromCharacters("stbl");
  private static readonly CodecTag _DESCRIPTION = CodecTag.FromCharacters("stsd");

  internal bool Matches() {
    if (!this._TryBox(0, this._length, out var first)
        || first.Type.ToString() is not ("ftyp" or "moov" or "mdat" or "wide" or "free" or "skip" or "pnot"))
      return false;

    for (long offset = 0; this._TryBox(offset, this._length, out var atom); offset = atom.End) {
      if (atom.Type != _MOVIE)
        continue;

      for (var trackOffset = atom.Body; this._TryBox(trackOffset, atom.End, out var track); trackOffset = track.End)
        if (track.Type == _TRACK && this._IsBrawTrack(track))
          return true;
    }

    return false;
  }

  private bool _IsBrawTrack(_Box track) {
    if (this._Child(track, _MEDIA) is not { } media
        || this._Child(media, _HANDLER) is not { } handler
        || handler.End - handler.Body < 12)
      return false;

    Span<byte> prefix = stackalloc byte[8];
    if (!this._ReadAt(handler.Body + 8, prefix[..4]) || !prefix[..4].SequenceEqual("vide"u8))
      return false;

    if (this._Child(media, _INFORMATION) is not { } information
        || this._Child(information, _TABLE) is not { } table
        || this._Child(table, _DESCRIPTION) is not { } description
        || description.End - description.Body < 8
        || !this._ReadAt(description.Body, prefix)
        || BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]) == 0)
      return false;

    // The shared MOV reader describes the first sample entry. Do not claim a later entry that
    // the reader would not expose as this track's codec.
    return this._TryBox(description.Body + 8, description.End, out var entry)
      && entry.End - entry.Body >= 28
      && BrawContainer.IsBrawTag(entry.Type);
  }

  private _Box? _Child(_Box parent, CodecTag type) {
    for (var offset = parent.Body; this._TryBox(offset, parent.End, out var child); offset = child.End)
      if (child.Type == type)
        return child;

    return null;
  }

  private bool _TryBox(long offset, long end, out _Box box) {
    box = default;
    if (offset < 0 || end - offset < 8)
      return false;

    Span<byte> header = stackalloc byte[8];
    if (!this._ReadAt(offset, header))
      return false;

    var type = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
    ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
    var headerSize = 8;
    if (size == 1) {
      if (end - offset < 16 || !this._ReadAt(offset + 8, header))
        return false;

      size = BinaryPrimitives.ReadUInt64BigEndian(header);
      headerSize = 16;
    } else if (size == 0)
      size = (ulong)(end - offset);

    if (size < (ulong)headerSize || size > (ulong)(end - offset))
      return false;

    box = new(type, offset + headerSize, offset + (long)size);
    return true;
  }

  private bool _ReadAt(long offset, scoped Span<byte> destination) {
    if (offset < 0 || offset > this._length - destination.Length)
      return false;

    if (this._stream == null) {
      this._data.Slice((int)offset, destination.Length).CopyTo(destination);
      return true;
    }

    this._stream.Position = offset;
    return this._stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false) == destination.Length;
  }
}
