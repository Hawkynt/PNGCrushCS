using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vgm;

/// <summary>Writes VideoGram VGM1 or VGM2 (XVD) files by copying packets, without re-encoding.</summary>
/// <remarks>
/// VGM1 is written when every stream carries the VGM1 stream record it was read with (a remux of a
/// VGM1 file), VGM2 otherwise. Packet headers read from a file of the same version are copied
/// verbatim, so a remux reproduces the original packet framing; new packets get the narrowest
/// fields that hold them and the VGM2 sync-point flag from <see cref="CodedPacket.IsKeyFrame"/>.
/// No VGM2 seek index is generated: the vendor splitter falls back to scanning when the file has
/// no index stream. See SPEC.md.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class VgmWriter : IVideoContainerWriter<VgmWriter> {
  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly bool _version1;
  private readonly byte[] _ids;
  private readonly MemoryStream _body = new();
  private readonly Dictionary<long, (int Stream, uint Timestamp)> _written = [];
  private long _lastTimestamp;
  private bool _finished;

  private VgmWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    if (streams.Count is < 1 or > 255)
      throw new NotSupportedException("VideoGram files hold between one and 255 streams.");
    this._streams = streams.ToArray();
    this._metadata = metadata;
    for (var i = 0; i < this._streams.Length; ++i)
      if (this._streams[i].Index != i)
        throw new NotSupportedException("VideoGram writing requires consecutive stream indices.");

    this._version1 = this._streams.All(static s => _Version1Record(s.ContainerPrivateData.Span) >= 0);
    this._ids = new byte[this._streams.Length];
    for (var i = 0; i < this._ids.Length; ++i)
      this._ids[i] = this._version1 ? this._streams[i].ContainerPrivateData.Span[_Version1Record(this._streams[i].ContainerPrivateData.Span)] : (byte)i;
    if (this._version1 && this._ids.Distinct().Count() != this._ids.Length)
      throw new NotSupportedException("VGM1 stream IDs must be distinct.");
  }

  public static string PrimaryExtension => VgmContainer.PrimaryExtension;
  public static string[] FileExtensions => VgmContainer.FileExtensions;

  public static VgmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams, metadata);
  }

  public void WritePacket(CodedPacket packet) {
    ObjectDisposedException.ThrowIf(this._finished, this);
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new ArgumentOutOfRangeException(nameof(packet), "The packet names a stream this file does not hold.");

    var timestamp = packet.PresentationTimestamp ?? packet.DecodeTimestamp ?? this._lastTimestamp;
    if (timestamp is < 0 or > uint.MaxValue)
      throw new NotSupportedException("VideoGram timestamps are unsigned 32-bit milliseconds.");
    this._lastTimestamp = Math.Max(this._lastTimestamp, timestamp);

    var header = packet.ContainerPrivateData.Span;
    this._written[this._body.Position] = (packet.StreamIndex, (uint)timestamp);
    if (this._version1)
      this._WriteVersion1(packet, (uint)timestamp, header);
    else
      this._WriteVersion2(packet, (uint)timestamp, header);
  }

  public byte[] Finish() {
    ObjectDisposedException.ThrowIf(this._finished, this);
    this._finished = true;
    var duration = this._metadata.Duration is { } d && d > TimeSpan.Zero ? (uint)Math.Min(uint.MaxValue, (long)d.TotalMilliseconds) : (uint)this._lastTimestamp;
    using var output = new MemoryStream();
    if (this._version1)
      this._WriteVersion1Header(output, duration);
    else
      this._WriteVersion2Header(output, duration);

    if (!this._version1)
      this._CheckSeekIndex(output.Length);
    this._body.Position = 0;
    this._body.CopyTo(output);
    var file = output.ToArray();
    if (file.LongLength > uint.MaxValue)
      throw new NotSupportedException("VideoGram files are limited to 4 GiB.");
    if (this._version1)
      BinaryPrimitives.WriteUInt32BigEndian(file, (uint)file.Length);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
    return file;
  }

  private void _WriteVersion1(CodedPacket packet, uint timestamp, ReadOnlySpan<byte> original) {
    if (original.Length == 9 && original[0] == this._ids[packet.StreamIndex]
        && BinaryPrimitives.ReadUInt32BigEndian(original[5..]) == (uint)packet.Data.Length
        && BinaryPrimitives.ReadUInt32BigEndian(original[1..]) == timestamp) {
      this._body.Write(original);
    } else {
      Span<byte> header = stackalloc byte[9];
      header[0] = this._ids[packet.StreamIndex];
      BinaryPrimitives.WriteUInt32BigEndian(header[1..], timestamp);
      BinaryPrimitives.WriteUInt32BigEndian(header[5..], (uint)packet.Data.Length);
      this._body.Write(header);
    }

    this._body.Write(packet.Data.Span);
  }

  private void _WriteVersion2(CodedPacket packet, uint timestamp, ReadOnlySpan<byte> original) {
    var video = this._streams[packet.StreamIndex].Kind == MediaStreamKind.Video;
    if (_Version2HeaderMatches(original, (byte)packet.StreamIndex, timestamp, packet.Data.Length, video, packet.IsKeyFrame)) {
      this._body.Write(original);
      this._body.Write(packet.Data.Span);
      return;
    }

    var shortSize = (video ? 10 : 8) + (long)packet.Data.Length;
    var wideSize = shortSize > ushort.MaxValue;
    var wideTime = timestamp > ushort.MaxValue;
    var headerLength = 2 + (wideTime ? 4 : 2) + (wideSize ? 4 : 2) * (video ? 2 : 1);
    var total = headerLength + (long)packet.Data.Length;
    if (total > uint.MaxValue)
      throw new NotSupportedException("A VGM2 packet is limited to 4 GiB.");
    var flags = (byte)((packet.IsKeyFrame ? 1 : 0) | (wideSize ? 2 : 0) | (wideTime ? 4 : 0));
    Span<byte> header = stackalloc byte[14];
    header[0] = (byte)packet.StreamIndex;
    header[1] = flags;
    var at = 2;
    at += _WriteVariable(header[at..], timestamp, wideTime);
    at += _WriteVariable(header[at..], (uint)total, wideSize);
    if (video)
      at += _WriteVariable(header[at..], 0, wideSize);
    this._body.Write(header[..at]);
    this._body.Write(packet.Data.Span);
  }

  private static bool _Version2HeaderMatches(ReadOnlySpan<byte> header, byte stream, uint timestamp, int payload, bool video, bool key) {
    if (header.Length < 6 || header[0] != stream || (header[1] & 1) != (key ? 1 : 0))
      return false;
    var wideTime = (header[1] & 4) != 0;
    var wideSize = (header[1] & 2) != 0;
    var expected = 2 + (wideTime ? 4 : 2) + (wideSize ? 4 : 2) * (video ? 2 : 1);
    if (header.Length != expected)
      return false;
    var storedTime = wideTime ? BinaryPrimitives.ReadUInt32LittleEndian(header[2..]) : BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
    var at = wideTime ? 6 : 4;
    var total = wideSize ? BinaryPrimitives.ReadUInt32LittleEndian(header[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(header[at..]);
    return storedTime == timestamp && total == (long)expected + payload;
  }

  private static int _WriteVariable(Span<byte> target, uint value, bool wide) {
    if (wide) {
      BinaryPrimitives.WriteUInt32LittleEndian(target, value);
      return 4;
    }

    BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)value);
    return 2;
  }

  private void _WriteVersion1Header(MemoryStream output, uint duration) {
    using var records = new MemoryStream();
    records.WriteByte((byte)this._streams.Length);
    Span<byte> size = stackalloc byte[4];
    foreach (var stream in this._streams) {
      var prefix = stream.ContainerPrivateData.Span;
      var config = stream.CodecPrivateData.Span;
      // name length, name, ID, codec and priority as read; the header size follows the configuration given now.
      records.Write(prefix[..^4]);
      BinaryPrimitives.WriteUInt32BigEndian(size, (uint)config.Length);
      records.Write(size);
      records.Write(config);
    }

    Span<byte> head = stackalloc byte[16];
    BinaryPrimitives.WriteUInt32BigEndian(head, 0); // file size, patched in Finish
    BinaryPrimitives.WriteUInt32BigEndian(head[4..], duration);
    "head"u8.CopyTo(head[8..]);
    BinaryPrimitives.WriteUInt32BigEndian(head[12..], (uint)records.Length);
    output.Write(head);
    records.Position = 0;
    records.CopyTo(output);
    output.Write("data"u8);
  }

  private void _WriteVersion2Header(MemoryStream output, uint duration) {
    var comment = this._metadata.TextEntries.Where(static e => e.Keyword == "Comment").Select(static e => e.Text).FirstOrDefault() ?? string.Empty;
    var commentBytes = Encoding.Latin1.GetBytes(comment);
    if (commentBytes.Length > 254)
      throw new NotSupportedException("A VGM2 comment is limited to 254 bytes.");

    Span<byte> head = stackalloc byte[14];
    "VGM2"u8.CopyTo(head);
    BinaryPrimitives.WriteUInt32LittleEndian(head[4..], 0); // file size, patched in Finish
    BinaryPrimitives.WriteUInt32LittleEndian(head[8..], duration);
    head[12] = (byte)this._streams.Length;
    head[13] = (byte)commentBytes.Length;
    output.Write(head);
    output.Write(commentBytes);
    output.WriteByte(0);

    Span<byte> record = stackalloc byte[9];
    foreach (var stream in this._streams) {
      var original = stream.ContainerPrivateData.Span;
      var type = original.Length == 9 ? original[0] : stream.Kind switch {
        MediaStreamKind.Audio => (byte)1,
        MediaStreamKind.Video => (byte)2,
        MediaStreamKind.Data => (byte)6,
        _ => throw new NotSupportedException($"VideoGram cannot carry {stream.Kind} streams."),
      };
      var codec = original.Length == 9 ? BinaryPrimitives.ReadUInt32LittleEndian(original[1..]) : _CodecId(stream);
      var config = stream.CodecPrivateData.Span;
      record[0] = type;
      BinaryPrimitives.WriteUInt32LittleEndian(record[1..], codec);
      BinaryPrimitives.WriteUInt32LittleEndian(record[5..], (uint)config.Length);
      output.Write(record);
      output.Write(config);
    }
  }

  /// <summary>Refuses a copied VGM2 seek index that no longer points at the packets it names.</summary>
  /// <remarks>
  /// A type-0 stream's configuration holds the file offset of its index packet, whose 20-byte
  /// entries hold stream, frame number, time, flags and the file offset of a sync point. The
  /// selection rule of the entries is not known, so an index is carried only where it is still
  /// exact, as in a packet-for-packet remux.
  /// </remarks>
  private void _CheckSeekIndex(long headerLength) {
    for (var s = 0; s < this._streams.Length; ++s) {
      var record = this._streams[s].ContainerPrivateData.Span;
      if (record.Length != 9 || record[0] != 0)
        continue;
      // Offset zero means no index; a stream without packets keeps whatever its source said,
      // as the corpus has both an unset pointer beside an index packet and a pointer past the
      // end of a cut file.
      var config = this._streams[s].CodecPrivateData.Span;
      if (config.Length < 12 || !this._written.Values.Any(w => w.Stream == s))
        continue;
      var pointer = (long)BinaryPrimitives.ReadUInt64LittleEndian(config[4..]);
      if (pointer != 0 && (!this._written.TryGetValue(pointer - headerLength, out var at) || at.Stream != s))
        throw new NotSupportedException("The VGM2 seek index would not point at its own packet in the written file.");
    }

    var body = this._body.GetBuffer().AsSpan(0, (int)this._body.Length);
    foreach (var (offset, (stream, _)) in this._written) {
      var record = this._streams[stream].ContainerPrivateData.Span;
      if (record.Length != 9 || record[0] != 0)
        continue;
      var flags = body[(int)offset + 1];
      var payload = body[((int)offset + 2 + ((flags & 4) != 0 ? 4 : 2) + ((flags & 2) != 0 ? 4 : 2))..];
      if (payload.Length < 2)
        throw new NotSupportedException("The VGM2 seek index packet is truncated.");
      var count = BinaryPrimitives.ReadUInt16LittleEndian(payload);
      if (payload.Length < 2 + 20 * count)
        throw new NotSupportedException("The VGM2 seek index packet is truncated.");
      for (var i = 0; i < count; ++i) {
        var entry = payload.Slice(2 + 20 * i, 20);
        var target = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[10..]) - headerLength;
        if (!this._written.TryGetValue(target, out var named) || named.Stream != entry[0]
            || named.Timestamp != BinaryPrimitives.ReadUInt32LittleEndian(entry[5..]))
          throw new NotSupportedException("The VGM2 seek index would not point at the packets it names in the written file.");
      }
    }
  }

  private static uint _CodecId(MediaStreamInfo stream) {
    if (stream.Codec == CodecTag.FromCharacters("VTLP"))
      return 0x010001;
    if (stream.Codec == CodecTag.FromCharacters("VGMV"))
      return 0x010007;
    if (stream.Codec == new CodecTag(0x2000))
      return 0xAC3;
    return stream.Codec.Value;
  }

  /// <summary>Where the stream ID sits in a VGM1 stream record prefix as the reader keeps it, or -1.</summary>
  /// <remarks>The prefix is name length, name, ID, codec, priority and header size: 14 bytes plus the name.</remarks>
  private static int _Version1Record(ReadOnlySpan<byte> prefix) {
    if (prefix.Length < 14 || prefix.Length != 14 + prefix[0])
      return -1;
    return 1 + prefix[0];
  }
}
