using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Ivr;

/// <summary>Writes a single IVR recording without re-encoding its RealMedia packets.</summary>
public sealed class IvrWriter : IVideoContainerWriter<IvrWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly VideoMetadata _metadata;
  private readonly MemoryStream _packets = new();
  private readonly uint[] _duration;
  private readonly byte[] _picture;
  private readonly IvrContainer? _original;
  private bool _finished;

  private IvrWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, IvrContainer? original = null) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 65536)
      throw new NotSupportedException("IVR requires 1 to 65536 streams.");
    this._original = original;
    this._streams = streams;
    this._metadata = metadata;
    this._duration = new uint[streams.Count];
    this._picture = new byte[streams.Count];
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new ArgumentException("IVR requires densely indexed streams.", nameof(streams));
      if (original != null)
        continue; // the original stream declarations are retained verbatim
      if (!stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException($"IVR cannot serialize foreign container data for stream {i}.");
      if (stream.Kind == MediaStreamKind.Video) {
        if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue || stream.Codec == CodecTag.None)
          throw new NotSupportedException($"IVR video stream {i} requires dimensions and a codec tag.");
      } else if (stream.Kind == MediaStreamKind.Audio) {
        if (stream.CodecPrivateData.Length < 6 || !stream.CodecPrivateData.Span[..3].SequenceEqual(".ra"u8)
            || stream.CodecPrivateData.Span[3] != 0xFD)
          throw new NotSupportedException($"IVR audio stream {i} requires its RealAudio opaque header.");
      } else
        throw new NotSupportedException($"IVR writer cannot serialize {stream.Kind} stream {i}.");
    }
  }

  public static string PrimaryExtension => ".ivr";
  public static string[] FileExtensions => [".ivr"];
  public static IvrWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  /// <summary>Starts a packet-copy writer retaining the selected record's original property blocks.</summary>
  public static IvrWriter Create(IvrContainer original) {
    ArgumentNullException.ThrowIfNull(original);
    return new(IvrContainer.Streams(original), IvrContainer.Metadata(original), original);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The IVR writer has already finished.");
    var index = packet.StreamIndex;
    if ((uint)index >= (uint)this._streams.Count || packet.Data.IsEmpty)
      throw new InvalidDataException("IVR packet must name a declared stream and contain data.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("IVR cannot serialize foreign packet-private data.");
    if (packet.PresentationTimestamp is { } pts && packet.DecodeTimestamp is { } dts && pts != dts)
      throw new NotSupportedException("IVR has no separate decode timestamp.");
    var stream = this._streams[index];
    var source = packet.PresentationTimestamp ?? packet.DecodeTimestamp
      ?? throw new InvalidDataException("IVR requires a packet timestamp.");
    var timeBase = stream.TimeBase.IsKnown ? stream.TimeBase
      : stream.FrameRate.IsKnown ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
      : throw new NotSupportedException("IVR requires a known stream time base.");
    var time = ContainerWriterTools.Rescale(source, timeBase, 1000);
    if (time is < 0 or > uint.MaxValue)
      throw new NotSupportedException("IVR timestamp does not fit its unsigned millisecond field.");
    var timestamp = (uint)time;
    var duration = packet.Duration is > 0 ? ContainerWriterTools.Rescale(packet.Duration.Value, timeBase, 1000) : 0;
    this._duration[index] = Math.Max(this._duration[index], (uint)Math.Min(uint.MaxValue, time + Math.Min(uint.MaxValue, Math.Max(0, duration))));

    if (stream.Kind != MediaStreamKind.Video) {
      this._Packet(index, timestamp, packet.Data.Span);
      return;
    }

    var offsets = packet.Fragments;
    if (offsets.Count == 0 || offsets[0] != 0 || offsets.Count > 127)
      throw new InvalidDataException("IVR RealVideo slice offsets must start at zero and contain at most 127 slices.");
    for (var i = 0; i < offsets.Count; ++i)
      if (offsets[i] < 0 || offsets[i] >= packet.Data.Length || i > 0 && offsets[i] <= offsets[i - 1])
        throw new InvalidDataException("IVR RealVideo slice offsets must increase within the frame.");

    var picture = this._picture[index]++;
    if (offsets.Count == 1) {
      using var element = new MemoryStream();
      element.WriteByte(0x40);
      element.WriteByte(picture);
      element.Write(packet.Data.Span);
      this._Packet(index, timestamp, element.GetBuffer().AsSpan(0, (int)element.Length));
      return;
    }

    if (packet.Data.Length > 0x3FFFFFFF)
      throw new NotSupportedException("IVR RealVideo frame exceeds the variable-length number field.");
    for (var i = 0; i < offsets.Count; ++i) {
      var start = offsets[i];
      var last = i == offsets.Count - 1;
      var end = last ? packet.Data.Length : offsets[i + 1];
      using var element = new MemoryStream();
      element.WriteByte((byte)((last ? 0x80 : 0) | (offsets.Count / 2)));
      element.WriteByte((byte)(i + 1));
      RealMediaWriter.WriteNumber(element, packet.Data.Length);
      RealMediaWriter.WriteNumber(element, last ? end - start : start);
      element.WriteByte(picture);
      element.Write(packet.Data.Span[start..end]);
      this._Packet(index, timestamp, element.GetBuffer().AsSpan(0, (int)element.Length));
    }
  }

  private void _Packet(int index, uint timestamp, ReadOnlySpan<byte> payload) {
    if (payload.Length > int.MaxValue / 4)
      throw new NotSupportedException("IVR packet exceeds the interoperable length limit.");
    this._packets.WriteByte(2);
    ContainerWriterTools.WriteUInt32BigEndian(this._packets, timestamp);
    ContainerWriterTools.WriteUInt16BigEndian(this._packets, (ushort)index);
    ContainerWriterTools.WriteUInt32BigEndian(this._packets, 0); // undocumented flags
    ContainerWriterTools.WriteUInt32BigEndian(this._packets, (uint)payload.Length);
    ContainerWriterTools.WriteUInt32BigEndian(this._packets, 0); // ancillary/checksum field
    this._packets.Write(payload);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The IVR writer has already finished.");
    this._finished = true;
    if (this._packets.Length == 0)
      throw new InvalidDataException("IVR requires at least one packet.");
    using var output = new MemoryStream();
    output.Write(".REC"u8);
    output.WriteByte(0);
    if (this._original != null) {
      _Properties(output, this._original.Properties);
      foreach (var entries in this._original.StreamProperties) {
        output.WriteByte(1);
        _Properties(output, entries);
      }
    } else
      this._WriteHeaders(output);

    output.WriteByte(6);
    output.Write(new byte[12]);
    ContainerWriterTools.WriteUInt64BigEndian(output, (ulong)output.Position + 8);
    output.WriteByte(8);
    ContainerWriterTools.WriteUInt64BigEndian(output, 0);
    this._packets.Position = 0;
    this._packets.CopyTo(output);
    output.WriteByte(7);
    ContainerWriterTools.WriteUInt64BigEndian(output, 0);
    return output.ToArray();
  }

  private void _WriteHeaders(Stream output) {
    var properties = new List<IvrProperty> { _Number("StreamCount", (uint)this._streams.Count) };
    if (this._metadata.Duration is { } duration) {
      if (duration.TotalMilliseconds is < 0 or > uint.MaxValue)
        throw new NotSupportedException("IVR duration does not fit its millisecond field.");
      properties.Add(_Number("Duration", (uint)duration.TotalMilliseconds));
    }
    if (this._metadata.Title is { } title)
      properties.Add(_String("Title", title));
    if (this._metadata.Artist is { } artist)
      properties.Add(_String("Author", artist));
    foreach (var text in this._metadata.TextEntries)
      if (text.Keyword is not ("StreamCount" or "Duration" or "Title" or "Author"))
        properties.Add(_String(text.Keyword, text.Text));
    _Properties(output, properties);

    for (var i = 0; i < this._streams.Count; ++i) {
      var stream = this._streams[i];
      output.WriteByte(1);
      _Properties(output, [
        _Number("StreamNumber", (uint)i),
        _Number("Duration", this._duration[i]),
        _String("MimeType", stream.Kind == MediaStreamKind.Video ? "video/x-pn-realvideo" : "audio/x-pn-realaudio"),
        _String("StreamName", stream.Name ?? ""),
        new IvrProperty(4, "OpaqueData", stream.Kind == MediaStreamKind.Video
          ? RealMediaWriter.VideoDescription(stream) : stream.CodecPrivateData),
      ]);
    }
  }

  private static IvrProperty _String(string key, string value) => new(5, key, Encoding.UTF8.GetBytes(value));

  private static IvrProperty _Number(string key, uint value) {
    var bytes = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    return new(3, key, bytes);
  }

  private static void _Properties(Stream output, IReadOnlyList<IvrProperty> properties) {
    ContainerWriterTools.WriteUInt32BigEndian(output, (uint)properties.Count);
    foreach (var property in properties) {
      output.WriteByte(property.Type);
      var key = property.KeyBytes ?? (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(property.Key);
      ContainerWriterTools.WriteUInt32BigEndian(output, (uint)key.Length);
      output.Write(key.Span);
      ContainerWriterTools.WriteUInt32BigEndian(output, (uint)property.Value.Length);
      output.Write(property.Value.Span);
    }
  }
}
