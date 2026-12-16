using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Asf;

/// <summary>Writes seekable ASF files using one complete media object per explicitly-sized data packet.</summary>
public sealed class AsfWriter : IVideoContainerWriter<AsfWriter> {

  private const int _OBJECT_HEADER = 24;
  private const int _VIDEO_TYPE_PREFIX = 11;
  private const int _BITMAP_INFO_HEADER = 40;

  // 20FB5700-5B55-11CF-A8FD-00805F5C442B, in ASF's stored GUID byte order.
  private static ReadOnlySpan<byte> _NoErrorCorrection =>
    [0x00, 0x57, 0xFB, 0x20, 0x55, 0x5B, 0xCF, 0x11, 0xA8, 0xFD, 0x00, 0x80, 0x5F, 0x5C, 0x44, 0x2B];

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly VideoMetadata _metadata;
  /// <summary>True when a stream carries a native DVR-MS declaration; only then do the DVR-MS rules apply.</summary>
  private readonly bool _dvrMs;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private AsfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0 || streams.Count > 127)
      throw new NotSupportedException("ASF needs between one and 127 streams.");

    var dvrMs = false;
    foreach (var stream in streams)
      dvrMs |= stream != null && DvrMsAttributes.IsNative(stream);

    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i] ?? throw new ArgumentException($"Stream {i} is null.", nameof(streams));
      if (stream.Index != i)
        throw new ArgumentException($"ASF streams must be indexed densely from zero; position {i} has index {stream.Index}.", nameof(streams));
      _ValidateStream(stream, dvrMs);
    }

    if (dvrMs)
      foreach (var entry in metadata.ContainerEntries)
        if ((entry.Container == DvrMsAttributes.ExtendedDescriptor || entry.Container == DvrMsAttributes.MetadataRecord)
            && AsfReader.MetadataText(entry.DataType, entry.Value) is { } value)
          DvrMsAttributes.RefuseProtected(entry.Name, value);

    this._streams = streams;
    this._metadata = metadata;
    this._dvrMs = dvrMs;
  }

  public static string PrimaryExtension => ".asf";
  public static string[] FileExtensions => [".asf", ".wmv", ".wma", ".wm", ".wmx", ".asx", ".xesc"];

  public static AsfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("ASF writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared ASF stream.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("ASF media objects may not be empty in this writer.");
    if (packet.PresentationTimestamp == null && packet.DecodeTimestamp == null && !DvrMsAttributes.IsNative(this._streams[packet.StreamIndex]))
      throw new NotSupportedException(
        $"ASF packet for stream {packet.StreamIndex} has no timestamp; ASF writes a presentation time on every media object.");

    this._packets.Add(packet);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("ASF writer has already been finished.");
    this._finished = true;
    if (this._packets.Count == 0)
      throw new InvalidDataException("ASF needs at least one media packet.");

    var fileId = Guid.NewGuid().ToByteArray();
    var mediaNumbers = new uint[this._streams.Count];
    var packetBytes = new byte[this._packets.Count][];
    var minimumPacket = int.MaxValue;
    var maximumPacket = 0;
    long maximumEndMilliseconds = 0;

    for (var i = 0; i < this._packets.Count; ++i) {
      var packet = this._packets[i];
      var stream = this._streams[packet.StreamIndex];
      var native = DvrMsAttributes.IsNative(stream);
      var time = packet.PresentationTimestamp ?? packet.DecodeTimestamp;
      long? presentationMilliseconds = time is { } timestamp ? _Milliseconds(timestamp, stream) : null;
      if (!native && (presentationMilliseconds is null or < 0 or > uint.MaxValue))
        throw new NotSupportedException(
          $"ASF presentation time {presentationMilliseconds} ms for stream {packet.StreamIndex} is outside its 32-bit field.");

      var durationMilliseconds = packet.Duration is > 0
        ? Math.Max(1, _Milliseconds(packet.Duration.Value, stream))
        : _DefaultDurationMilliseconds(stream);
      if (presentationMilliseconds is { } endTime)
        maximumEndMilliseconds = Math.Max(maximumEndMilliseconds, native ? checked(endTime + durationMilliseconds) : endTime + durationMilliseconds);

      var replicatedExtensions = native ? _NativePayloadExtensions(stream, presentationMilliseconds, packet.IsKeyFrame) : [];
      var baseTime = (uint)Math.Clamp(presentationMilliseconds ?? 0, 0L, (long)uint.MaxValue);

      var bytes = _Packet(
        streamNumber: packet.StreamIndex + 1,
        mediaObjectNumber: mediaNumbers[packet.StreamIndex]++,
        presentationMilliseconds: baseTime,
        isKeyFrame: native ? packet.IsKeyFrame : stream.Kind != MediaStreamKind.Video || packet.IsKeyFrame,
        payload: packet.Data, replicatedExtensions: replicatedExtensions);
      packetBytes[i] = bytes;
      minimumPacket = Math.Min(minimumPacket, bytes.Length);
      maximumPacket = Math.Max(maximumPacket, bytes.Length);
    }

    var declaredDurationTicks = this._metadata.Duration?.Ticks
      ?? checked(maximumEndMilliseconds * TimeSpan.TicksPerMillisecond);
    var creationFileTime = this._metadata.CreationTime is { } created
      ? checked((ulong)Math.Max(0, created.ToFileTime()))
      : 0UL;

    var streamObjects = this._dvrMs ? _StreamObjects(this._streams, this._metadata) : _PlainStreamObjects(this._streams);

    var content = _ContentDescription(this._metadata);
    var extendedContent = this._dvrMs ? _RecordingAttributes(this._metadata) : [];
    var childCount = 1 + streamObjects.Length + (content.Length == 0 ? 0 : 1) + (extendedContent.Length == 0 ? 0 : 1);

    var data = _DataObject(fileId, packetBytes);
    var header = _HeaderObject(
      childCount,
      _FileProperties(
        fileId, 0, creationFileTime, checked((ulong)packetBytes.Length), checked((ulong)Math.Max(0, declaredDurationTicks)),
        checked((uint)minimumPacket), checked((uint)maximumPacket)),
      streamObjects,
      content, extendedContent);

    var fileSize = checked((ulong)header.Length + (ulong)data.Length);
    header = _HeaderObject(
      childCount,
      _FileProperties(
        fileId, fileSize, creationFileTime, checked((ulong)packetBytes.Length), checked((ulong)Math.Max(0, declaredDurationTicks)),
        checked((uint)minimumPacket), checked((uint)maximumPacket)),
      streamObjects,
      content, extendedContent);

    var result = new byte[checked(header.Length + data.Length)];
    header.CopyTo(result, 0);
    data.CopyTo(result, header.Length);
    return result;
  }

  private static byte[] _HeaderObject(int childCount, byte[] fileProperties, byte[][] streams, byte[] content, byte[] extendedContent) {
    using var body = new MemoryStream();
    ContainerWriterTools.WriteUInt32LittleEndian(body, checked((uint)childCount));
    body.WriteByte(1);
    body.WriteByte(2);
    body.Write(fileProperties);
    foreach (var stream in streams)
      body.Write(stream);
    if (content.Length != 0)
      body.Write(content);
    if (extendedContent.Length != 0)
      body.Write(extendedContent);
    return _Object(AsfGuid.Header, body.ToArray());
  }

  private static byte[] _FileProperties(
    byte[] fileId, ulong fileSize, ulong creationFileTime, ulong packetCount, ulong durationTicks,
    uint minimumPacket, uint maximumPacket) {
    using var body = new MemoryStream(AsfFileProperties.STRUCT_SIZE);
    body.Write(fileId);
    ContainerWriterTools.WriteUInt64LittleEndian(body, fileSize);
    ContainerWriterTools.WriteUInt64LittleEndian(body, creationFileTime);
    ContainerWriterTools.WriteUInt64LittleEndian(body, packetCount);
    ContainerWriterTools.WriteUInt64LittleEndian(body, durationTicks);
    ContainerWriterTools.WriteUInt64LittleEndian(body, durationTicks);
    ContainerWriterTools.WriteUInt64LittleEndian(body, 0); // no preroll
    ContainerWriterTools.WriteUInt32LittleEndian(body, 2); // seekable, not broadcast
    ContainerWriterTools.WriteUInt32LittleEndian(body, minimumPacket);
    ContainerWriterTools.WriteUInt32LittleEndian(body, maximumPacket);
    ContainerWriterTools.WriteUInt32LittleEndian(body, 0); // peak bitrate not claimed
    return _Object(AsfGuid.FileProperties, body.ToArray());
  }

  private static byte[][] _PlainStreamObjects(IReadOnlyList<MediaStreamInfo> streams) {
    var streamObjects = new byte[streams.Count][];
    for (var i = 0; i < streams.Count; ++i)
      streamObjects[i] = _StreamProperties(streams[i], i + 1, dvrMs: false);
    return streamObjects;
  }

  private static byte[][] _StreamObjects(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    var objects = new List<byte[]>();
    using var extended = new MemoryStream();
    var nested = false;
    var languages = new List<string>();
    foreach (var stream in streams)
      if (stream.Language is { Length: > 0 } language && !languages.Contains(language))
        languages.Add(language);
    foreach (var entry in metadata.ContainerEntries)
      if (entry.Container == DvrMsAttributes.MetadataRecord && entry.LanguageTag is { Length: > 0 } language && !languages.Contains(language))
        languages.Add(language);

    if (languages.Count != 0) {
      if (!languages.Contains("und"))
        languages.Insert(0, "und");
      extended.Write(_LanguageList(languages));
    }

    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      var declaration = _StreamProperties(stream, i + 1, dvrMs: true);
      // A single Header Extension follows the top-level declarations. Once an embedded
      // declaration is needed, put every later declaration there as well to retain stream order.
      nested |= DvrMsAttributes.IsEmbeddedAudio(stream) || DvrMsAttributes.IsEmbeddedCaption(stream);
      if (!nested)
        objects.Add(declaration);

      if (nested || DvrMsAttributes.IsNative(stream) || stream.Name != null || stream.Language != null)
        extended.Write(_ExtendedStreamProperties(stream, i + 1, nested ? declaration : [], languages));
    }

    extended.Write(_MetadataLibrary(metadata, streams.Count, languages));

    if (extended.Length != 0) {
      using var body = new MemoryStream();
      body.Write(new Guid("ABD3D211-A9BA-11CF-8EE6-00C00C205365").ToByteArray());
      ContainerWriterTools.WriteUInt16LittleEndian(body, 6);
      ContainerWriterTools.WriteUInt32LittleEndian(body, checked((uint)extended.Length));
      extended.WriteTo(body);
      objects.Add(_Object(AsfGuid.HeaderExtension, body.ToArray()));
    }

    return objects.ToArray();
  }

  private static ushort _LanguageIndex(IReadOnlyList<string> languages, string? language) {
    language ??= "und";
    for (var i = 0; i < languages.Count; ++i)
      if (languages[i] == language)
        return checked((ushort)i);
    return 0;
  }

  private static byte[] _LanguageList(IReadOnlyList<string> languages) {
    using var body = new MemoryStream();
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)languages.Count));
    foreach (var language in languages) {
      var bytes = Encoding.Unicode.GetBytes(language + '\0');
      body.WriteByte(checked((byte)bytes.Length));
      body.Write(bytes);
    }
    return _Object(AsfGuid.LanguageList, body.ToArray());
  }

  private static byte[] _ExtendedStreamProperties(MediaStreamInfo stream, int number, byte[] declaration, IReadOnlyList<string> languages) {
    using var body = new MemoryStream();
    body.Write(new byte[48]); // times, bitrates, buffer sizes and flags not asserted
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)number));
    ContainerWriterTools.WriteUInt16LittleEndian(body, _LanguageIndex(languages, stream.Language));
    var frameTime = stream.FrameRate.IsKnown
      ? checked((ulong)((Int128)10_000_000 * stream.FrameRate.Denominator / stream.FrameRate.Numerator))
      : 0UL;
    ContainerWriterTools.WriteUInt64LittleEndian(body, frameTime);
    var name = stream.Name is { Length: > 0 } ? Encoding.Unicode.GetBytes(stream.Name + '\0') : [];
    ContainerWriterTools.WriteUInt16LittleEndian(body, (ushort)(name.Length == 0 ? 0 : 1));
    var native = DvrMsAttributes.IsNative(stream);
    var nativeVideo = DvrMsAttributes.IsNativeVideo(stream);
    ContainerWriterTools.WriteUInt16LittleEndian(body, (ushort)(nativeVideo ? 2 : native ? 1 : 0));
    if (name.Length != 0) {
      ContainerWriterTools.WriteUInt16LittleEndian(body, 0);
      ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)name.Length));
      body.Write(name);
    }

    if (native)
      _WritePayloadExtension(body, AsfPayloadExtension.TimingId, 48);
    if (nativeVideo)
      _WritePayloadExtension(body, AsfPayloadExtension.VideoFrameId, 4);

    body.Write(declaration);
    return _Object(AsfGuid.ExtendedStreamProperties, body.ToArray());
  }

  private static void _WritePayloadExtension(Stream body, Guid id, ushort size) {
    body.Write(id.ToByteArray());
    ContainerWriterTools.WriteUInt16LittleEndian(body, size);
    ContainerWriterTools.WriteUInt32LittleEndian(body, 0);
  }

  private static byte[] _NativePayloadExtensions(MediaStreamInfo stream, long? milliseconds, bool keyFrame) {
    var nativeVideo = DvrMsAttributes.IsNativeVideo(stream);
    var result = new byte[nativeVideo ? 52 : 48];
    BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(8), milliseconds is { } time ? checked(time * 10_000) : -1);
    BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(16), -1); // end time not stated
    if (nativeVideo)
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(48), keyFrame ? 9u : 0u);
    return result;
  }

  private static byte[] _StreamProperties(MediaStreamInfo stream, int streamNumber, bool dvrMs) {
    var embedded = DvrMsAttributes.IsEmbeddedAudio(stream);
    var type = stream.Kind switch {
      MediaStreamKind.Video => AsfGuid.VideoMedia.ToArray(),
      MediaStreamKind.Audio => embedded ? AsfGuid.BinaryMedia.ToArray() : AsfGuid.AudioMedia.ToArray(),
      MediaStreamKind.Subtitle when DvrMsAttributes.IsEmbeddedCaption(stream) => AsfGuid.BinaryMedia.ToArray(),
      MediaStreamKind.Data => dvrMs && stream.CodecId == AsfGuid.ToText(AsfGuid.CommandMedia) ? AsfGuid.CommandMedia.ToArray() : AsfGuid.BinaryMedia.ToArray(),
      _ => throw new NotSupportedException($"ASF writer does not currently serialize {stream.Kind} stream declarations."),
    };
    var typeSpecific = stream.Kind switch {
      MediaStreamKind.Video => _VideoTypeData(stream),
      MediaStreamKind.Audio => embedded ? _EmbeddedAudioData(stream) : stream.CodecPrivateData.ToArray(),
      _ => stream.CodecPrivateData.ToArray(),
    };

    using var body = new MemoryStream();
    body.Write(type);
    body.Write(_NoErrorCorrection);
    ContainerWriterTools.WriteUInt64LittleEndian(body, 0); // time offset
    ContainerWriterTools.WriteUInt32LittleEndian(body, checked((uint)typeSpecific.Length));
    ContainerWriterTools.WriteUInt32LittleEndian(body, 0); // no error-correction data
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)streamNumber));
    ContainerWriterTools.WriteUInt32LittleEndian(body, 0);
    body.Write(typeSpecific);
    return _Object(AsfGuid.StreamProperties, body.ToArray());
  }

  private static byte[] _EmbeddedAudioData(MediaStreamInfo stream) {
    var result = stream.ContainerPrivateData.ToArray();
    stream.CodecPrivateData.Span.CopyTo(result.AsSpan(64));
    return result;
  }

  private static byte[] _VideoTypeData(MediaStreamInfo stream) {
    var format = _BitmapFormatData(stream);
    if (format.Length > ushort.MaxValue)
      throw new NotSupportedException($"ASF video stream {stream.Index} format data exceeds 65,535 bytes.");

    using var type = new MemoryStream(_VIDEO_TYPE_PREFIX + format.Length);
    ContainerWriterTools.WriteUInt32LittleEndian(type, checked((uint)stream.Width));
    ContainerWriterTools.WriteUInt32LittleEndian(type, checked((uint)stream.Height));
    type.WriteByte(0);
    ContainerWriterTools.WriteUInt16LittleEndian(type, checked((ushort)format.Length));
    type.Write(format);
    return type.ToArray();
  }

  private static byte[] _BitmapFormatData(MediaStreamInfo stream) {
    var data = stream.CodecPrivateData;
    if (data.Length >= _BITMAP_INFO_HEADER) {
      var declared = BinaryPrimitives.ReadUInt32LittleEndian(data.Span);
      if (declared >= _BITMAP_INFO_HEADER && declared <= data.Length)
        return data.ToArray();
    }

    if (stream.Codec.Value == 0)
      throw new NotSupportedException($"ASF video stream {stream.Index} has neither BITMAPINFOHEADER data nor a codec tag to synthesize one from.");

    var result = new byte[_BITMAP_INFO_HEADER];
    BinaryPrimitives.WriteUInt32LittleEndian(result, _BITMAP_INFO_HEADER);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), stream.Width);
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), stream.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), checked((ushort)Math.Max(0, stream.BitsPerPixel)));
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), stream.Codec.Value);
    return result;
  }

  private static byte[] _DataObject(byte[] fileId, byte[][] packets) {
    using var body = new MemoryStream();
    body.Write(fileId);
    ContainerWriterTools.WriteUInt64LittleEndian(body, checked((ulong)packets.Length));
    body.WriteByte(1);
    body.WriteByte(1);
    foreach (var packet in packets)
      body.Write(packet);
    return _Object(AsfGuid.Data, body.ToArray());
  }

  private static byte[] _Packet(
    int streamNumber, uint mediaObjectNumber, uint presentationMilliseconds, bool isKeyFrame, ReadOnlyMemory<byte> payload, byte[] replicatedExtensions) {
    // Explicit 32-bit packet length; one payload; 1-byte stream number; 32-bit object number and
    // fragment offset; 1-byte replicated-data length. Replicated data is the ordinary eight-byte
    // media-object size + presentation-time form. Deliberately no compression or error correction.
    const byte lengthTypeFlags = 0x60;
    const byte propertyFlags = 0x7D;
    const int fixedBytes = 30;
    var length = checked(fixedBytes + replicatedExtensions.Length + payload.Length);
    if (length > int.MaxValue)
      throw new NotSupportedException("ASF packet exceeds the reader's addressable packet length.");

    using var packet = new MemoryStream(length);
    packet.WriteByte(lengthTypeFlags);
    packet.WriteByte(propertyFlags);
    ContainerWriterTools.WriteUInt32LittleEndian(packet, checked((uint)length));
    ContainerWriterTools.WriteUInt32LittleEndian(packet, presentationMilliseconds); // send time
    ContainerWriterTools.WriteUInt16LittleEndian(packet, 0); // packet duration
    packet.WriteByte((byte)(streamNumber | (isKeyFrame ? 0x80 : 0)));
    ContainerWriterTools.WriteUInt32LittleEndian(packet, mediaObjectNumber);
    ContainerWriterTools.WriteUInt32LittleEndian(packet, 0); // whole media object begins at zero
    packet.WriteByte(checked((byte)(8 + replicatedExtensions.Length)));
    ContainerWriterTools.WriteUInt32LittleEndian(packet, checked((uint)payload.Length));
    ContainerWriterTools.WriteUInt32LittleEndian(packet, presentationMilliseconds);
    packet.Write(replicatedExtensions);
    packet.Write(payload.Span);
    return packet.ToArray();
  }

  private static byte[] _ContentDescription(VideoMetadata metadata) {
    string? copyright = null, description = null, rating = null;
    foreach (var text in metadata.TextEntries)
      switch (text.Keyword.ToUpperInvariant()) {
        case "COPYRIGHT": copyright ??= text.Text; break;
        case "DESCRIPTION":
        case "COMMENT": description ??= text.Text; break;
        case "RATING": rating ??= text.Text; break;
      }

    var values = new[] { metadata.Title, metadata.Artist, copyright, description, rating };
    var encoded = new byte[5][];
    var any = false;
    for (var i = 0; i < values.Length; ++i) {
      encoded[i] = string.IsNullOrEmpty(values[i]) ? [] : Encoding.Unicode.GetBytes(values[i]!);
      if (encoded[i].Length > ushort.MaxValue)
        throw new NotSupportedException("ASF content-description string exceeds its 16-bit byte length.");
      any |= encoded[i].Length != 0;
    }
    if (!any)
      return [];

    using var body = new MemoryStream();
    foreach (var value in encoded)
      ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)value.Length));
    foreach (var value in encoded)
      body.Write(value);
    return _Object(AsfGuid.ContentDescription, body.ToArray());
  }

  private static byte[] _RecordingAttributes(VideoMetadata metadata) {
    using var body = new MemoryStream();
    ContainerWriterTools.WriteUInt16LittleEndian(body, 0);
    var count = 0;
    var rawNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in metadata.ContainerEntries) {
      if (entry.StreamIndex == null && (entry.Container == DvrMsAttributes.ExtendedDescriptor || entry.Container == DvrMsAttributes.MetadataRecord))
        rawNames.Add(entry.Name);
      if (entry.Container != DvrMsAttributes.ExtendedDescriptor || entry.StreamIndex != null)
        continue;

      _WriteDescriptor(body, entry.Name, entry.DataType, entry.Value.Span);
      ++count;
    }

    foreach (var entry in metadata.TextEntries) {
      DvrMsAttributes.RefuseProtected(entry.Keyword, entry.Text);
      if (!DvrMsAttributes.IsRecordingAttribute(entry.Keyword) || rawNames.Contains(entry.Keyword))
        continue;

      _WriteDescriptor(body, entry.Keyword, 0, Encoding.Unicode.GetBytes(entry.Text + '\0'));
      ++count;
    }

    if (count == 0)
      return [];

    body.Position = 0;
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)count));
    return _Object(AsfGuid.ExtendedContentDescription, body.ToArray());
  }

  private static void _WriteDescriptor(Stream body, string name, ushort type, ReadOnlySpan<byte> value) {
    var bytes = Encoding.Unicode.GetBytes(name + '\0');
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)bytes.Length));
    body.Write(bytes);
    ContainerWriterTools.WriteUInt16LittleEndian(body, type);
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)value.Length));
    body.Write(value);
  }

  private static byte[] _MetadataLibrary(VideoMetadata metadata, int streamCount, IReadOnlyList<string> languages) {
    using var body = new MemoryStream();
    ContainerWriterTools.WriteUInt16LittleEndian(body, 0);
    var count = 0;
    foreach (var entry in metadata.ContainerEntries) {
      if (entry.Container != DvrMsAttributes.MetadataRecord)
        continue;
      if (entry.StreamIndex is { } index && (uint)index >= (uint)streamCount)
        throw new NotSupportedException($"ASF metadata {entry.Name} refers to an absent stream {index}.");

      var name = Encoding.Unicode.GetBytes(entry.Name + '\0');
      ContainerWriterTools.WriteUInt16LittleEndian(body, _LanguageIndex(languages, entry.LanguageTag));
      ContainerWriterTools.WriteUInt16LittleEndian(body, (ushort)((entry.StreamIndex ?? -1) + 1));
      ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)name.Length));
      ContainerWriterTools.WriteUInt16LittleEndian(body, entry.DataType);
      ContainerWriterTools.WriteUInt32LittleEndian(body, checked((uint)entry.Value.Length));
      body.Write(name);
      body.Write(entry.Value.Span);
      ++count;
    }

    if (count == 0)
      return [];
    body.Position = 0;
    ContainerWriterTools.WriteUInt16LittleEndian(body, checked((ushort)count));
    return _Object(DvrMsAttributes.MetadataLibrary, body.ToArray());
  }

  private static byte[] _Object(ReadOnlySpan<byte> guid, byte[] body) {
    using var result = new MemoryStream(checked(_OBJECT_HEADER + body.Length));
    result.Write(guid);
    ContainerWriterTools.WriteUInt64LittleEndian(result, checked((ulong)(_OBJECT_HEADER + body.Length)));
    result.Write(body);
    return result.ToArray();
  }

  private static long _Milliseconds(long value, MediaStreamInfo stream) {
    if (stream.TimeBase.IsKnown)
      return ContainerWriterTools.Rescale(value, stream.TimeBase, 1000);
    if (stream.Kind == MediaStreamKind.Video && stream.FrameRate.IsKnown) {
      var scaled = (Int128)value * stream.FrameRate.Denominator * 1000 / stream.FrameRate.Numerator;
      return checked((long)scaled);
    }
    throw new NotSupportedException($"ASF stream {stream.Index} needs a known time base to place its packets in milliseconds.");
  }

  private static long _DefaultDurationMilliseconds(MediaStreamInfo stream) {
    if (stream.Kind == MediaStreamKind.Video && stream.FrameRate.IsKnown) {
      var scaled = (Int128)stream.FrameRate.Denominator * 1000 / stream.FrameRate.Numerator;
      return Math.Max(1, checked((long)scaled));
    }
    return 1;
  }

  private static void _ValidateStream(MediaStreamInfo stream, bool dvrMs) {
    if (dvrMs && !stream.ContainerPrivateData.IsEmpty) {
      var data = stream.ContainerPrivateData.Span;
      if (!DvrMsAttributes.IsEmbeddedAudio(stream) || data.Length < 64 + 18
          || stream.CodecPrivateData.Length < 18 || !data[66..].StartsWith(stream.CodecPrivateData.Span[2..]))
        throw new NotSupportedException($"ASF stream {stream.Index} has unsupported or mismatched container private data.");
    }

    switch (stream.Kind) {
      case MediaStreamKind.Video:
        if (stream.Width <= 0 || stream.Height <= 0)
          throw new NotSupportedException($"ASF video stream {stream.Index} needs positive dimensions.");
        break;

      case MediaStreamKind.Audio:
        if (stream.CodecPrivateData.Length < 16)
          throw new NotSupportedException(
            $"ASF audio stream {stream.Index} needs a WAVEFORMATEX-compatible description in CodecPrivateData.");
        break;

      case MediaStreamKind.Subtitle when DvrMsAttributes.IsEmbeddedCaption(stream):
        break;

      case MediaStreamKind.Data:
        if (dvrMs && stream.CodecId is { } id && id != AsfGuid.ToText(AsfGuid.CommandMedia) && id != AsfGuid.ToText(AsfGuid.BinaryMedia))
          throw new NotSupportedException($"ASF writer does not serialize data stream type {id}.");
        break;

      default:
        throw new NotSupportedException(dvrMs
          ? $"ASF writer does not currently serialize {stream.Kind} stream declaration {stream.CodecId ?? stream.Codec.ToString()}."
          : $"ASF writer does not currently serialize {stream.Kind} stream declarations.");
    }
  }
}
