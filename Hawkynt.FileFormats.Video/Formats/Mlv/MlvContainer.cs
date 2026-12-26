using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Mlv;

/// <summary>An MLV auxiliary block, including its original header, timestamp and payload.</summary>
public readonly record struct MlvBlock(string Type, ulong Timestamp, ReadOnlyMemory<byte> Data);

/// <summary>Magic Lantern Video v2.0, with packet offsets indexed across recording parts.</summary>
[FormatMimeType("video/x-mlv")]
public sealed class MlvContainer : IVideoContainerReader<MlvContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly CodedPacket[] _packets;
  private readonly (long Timestamp, int PacketIndex)[][] _keyFrames;
  private readonly VideoMetadata _metadata;

  private MlvContainer(MediaStreamInfo[] streams, CodedPacket[] packets, MlvBlock[] blocks, VideoMetadata metadata) {
    this._streams = streams;
    this._packets = packets;
    this._keyFrames = streams.Select(s => packets.Select((p, i) => (Packet: p, Index: i))
      .Where(e => e.Packet.StreamIndex == s.Index && e.Packet.IsKeyFrame && e.Packet.PresentationTimestamp.HasValue)
      .Select(e => (Timestamp: e.Packet.PresentationTimestamp!.Value, PacketIndex: e.Index))
      .OrderBy(e => e.Timestamp).ThenBy(e => e.PacketIndex).ToArray()).ToArray();
    this.MetadataBlocks = blocks;
    this._metadata = metadata;
  }

  /// <summary>Auxiliary blocks as stored, including repeated exposure settings and dark frames.</summary>
  public IReadOnlyList<MlvBlock> MetadataBlocks { get; }

  public static string PrimaryExtension => ".mlv";
  public static string[] FileExtensions => [".mlv", ".m00", ".m01"];

  internal static readonly CodecTag RawCodec = CodecTag.FromCharacters("MLVR");
  internal static readonly CodecTag Lj92Codec = CodecTag.FromCharacters("LJ92");

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 13 && header[..4].SequenceEqual("MLVI"u8)
       && U32(header, 4) >= 52 && header.Slice(8, 5).SequenceEqual("v2.0\0"u8) ? true : null;

  public static MlvContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static MlvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MlvContainer FromFile(FileInfo file) => FromBytes(ReadSelfContained(file));

  /// <summary>Collects the primary file and its numbered siblings in logical file order.</summary>
  public static byte[] ReadSelfContained(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!File.Exists(file.FullName))
      throw new FileNotFoundException("MLV recording not found.", file.FullName);

    var stem = Path.GetFileNameWithoutExtension(file.Name);
    var parts = new SortedDictionary<int, string>();
    // Signature detection also opens renamed, self-contained files. The MLVI number, not a
    // guessed sibling, identifies whether a file can be the primary recording.
    var supplied = File.ReadAllBytes(file.FullName);
    var suppliedHeader = _ReadHeader(supplied);
    if (suppliedHeader.Number == 0)
      parts.Add(0, file.FullName);
    foreach (var candidate in Directory.EnumerateFiles(file.DirectoryName!)) {
      if (!string.Equals(Path.GetFileNameWithoutExtension(candidate), stem, StringComparison.OrdinalIgnoreCase))
        continue;

      var ext = Path.GetExtension(candidate);
      var part = ext.Equals(".mlv", StringComparison.OrdinalIgnoreCase) ? 0
        : ext.Length == 4 && (ext[1] is 'm' or 'M') && char.IsAsciiDigit(ext[2]) && char.IsAsciiDigit(ext[3])
          ? (ext[2] - '0') * 10 + ext[3] - '0' + 1
          : -1;
      if (part == 0 && parts.TryGetValue(0, out var existing)
          && string.Equals(existing, candidate, StringComparison.Ordinal))
        continue;
      if (part >= 0 && !parts.TryAdd(part, candidate))
        throw new InvalidDataException($"MLV contains two files for recording part {part}.");
    }

    if (!parts.TryGetValue(0, out var primary))
      throw new InvalidDataException("MLV recording is missing its primary .MLV file.");

    var first = string.Equals(primary, file.FullName, StringComparison.Ordinal) ? supplied : File.ReadAllBytes(primary);
    var firstHeader = _ReadHeader(first);
    if (firstHeader.Number != 0)
      throw new InvalidDataException("MLV primary file does not declare part zero.");

    if (parts.Count == 1) {
      if (firstHeader.Count > 1)
        throw new InvalidDataException($"MLV declares {firstHeader.Count} parts but only the primary file exists.");
      return first;
    }

    using var joined = new MemoryStream();
    joined.Write(first);
    var expected = 1;
    var declared = (int)firstHeader.Count;
    foreach (var (number, path) in parts) {
      if (number == 0)
        continue;
      if (number != expected++)
        throw new InvalidDataException($"MLV recording is missing a part before {Path.GetFileName(path)}.");

      var bytes = string.Equals(path, file.FullName, StringComparison.Ordinal) ? supplied : File.ReadAllBytes(path);
      var header = _ReadHeader(bytes);
      _CheckPart(firstHeader, header, number);
      declared = Math.Max(declared, header.Count);
      if (joined.Length + bytes.Length > int.MaxValue)
        throw new NotSupportedException("MLV recording exceeds the byte-array container API's size limit.");
      joined.Write(bytes);
    }

    if (declared > parts.Count)
      throw new InvalidDataException($"MLV declares {declared} parts but only {parts.Count} exist.");
    return joined.ToArray();
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MlvContainer container) => container._streams;
  public static VideoMetadata Metadata(MlvContainer container) => container._metadata;

  public static IEnumerable<CodedPacket> ReadPackets(MlvContainer container) {
    foreach (var packet in container._packets)
      yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(MlvContainer container, int streamIndex) {
    foreach (var packet in container._packets)
      if (packet.StreamIndex == streamIndex)
        yield return packet;
  }

  /// <summary>Starts a packet walk at the nearest key frame at or before a stream timestamp.</summary>
  /// <remarks>The key-frame index is built from checked block offsets, not untrusted XREF entries.
  /// A stream with no preceding key frame yields no packets.</remarks>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(MlvContainer container, int streamIndex, long timestamp) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)streamIndex >= (uint)container._keyFrames.Length)
      throw new ArgumentOutOfRangeException(nameof(streamIndex));
    var index = container._keyFrames[streamIndex];
    var lo = 0;
    var hi = index.Length;
    while (lo < hi) {
      var mid = lo + (hi - lo) / 2;
      if (index[mid].Timestamp <= timestamp)
        lo = mid + 1;
      else
        hi = mid;
    }
    if (lo == 0)
      yield break;
    for (var i = index[lo - 1].PacketIndex; i < container._packets.Length; ++i)
      if (container._packets[i].StreamIndex == streamIndex)
        yield return container._packets[i];
  }

  private static MlvContainer _Open(ReadOnlyMemory<byte> data) {
    var first = _ReadHeader(data.Span);
    if (first.Number != 0)
      throw new InvalidDataException("MLV byte buffer must start with the primary part.");
    if (first.VideoClass == 0 && first.AudioClass == 0)
      throw new InvalidDataException("MLV declares no video or audio stream.");

    var blocks = new List<MlvBlock>();
    var frames = new List<Frame>();
    using var privateData = new MemoryStream();
    var header = data[..first.Size];
    privateData.Write(header.Span);
    long videoCount = first.VideoCount, audioCount = first.AudioCount;
    var expectedPart = 1;
    var declaredParts = (int)first.Count;
    var raw = ReadOnlyMemory<byte>.Empty;
    var wave = ReadOnlyMemory<byte>.Empty;

    foreach (var block in Blocks(data[first.Size..])) {
      var span = block.Data.Span;
      switch (block.Type) {
        case "MLVI":
          var part = _ReadHeader(span);
          _CheckPart(first, part, expectedPart++);
          declaredParts = Math.Max(declaredParts, part.Count);
          videoCount += part.VideoCount;
          audioCount += part.AudioCount;
          break;
        case "VIDF":
        case "AUDF":
          var video = block.Type == "VIDF";
          if (video ? first.VideoClass == 0 : first.AudioClass == 0)
            throw new InvalidDataException($"MLV contains {block.Type} but declares no corresponding stream.");
          var minimum = video ? 32 : 24;
          if (span.Length < minimum || U32(span, minimum - 4) > span.Length - minimum)
            throw new InvalidDataException($"MLV {block.Type} has an invalid frame header or alignment length.");
          var payload = minimum + (int)U32(span, minimum - 4);
          frames.Add(new(video, U32(span, 16), block.Timestamp, block.Data[..payload], block.Data[payload..]));
          break;
        default:
          blocks.Add(block);
          if (block.Type is not ("NULL" or "XREF"))
            privateData.Write(span);
          if (block.Type == "RAWI") {
            if (span.Length < 180)
              throw new InvalidDataException("MLV RAWI block is shorter than its 180-byte layout.");
            if (!raw.IsEmpty && !span[16..].SequenceEqual(raw.Span[16..]))
              throw new NotSupportedException("MLV changes RAWI geometry or calibration within a stream.");
            raw = block.Data;
          } else if (block.Type == "WAVI") {
            if (span.Length < 32)
              throw new InvalidDataException("MLV WAVI block is shorter than its 32-byte layout.");
            if (!wave.IsEmpty && !span[16..].SequenceEqual(wave.Span[16..]))
              throw new NotSupportedException("MLV changes WAVI format within a stream.");
            wave = block.Data;
          }
          break;
      }
    }

    if (declaredParts > expectedPart)
      throw new InvalidDataException($"MLV declares {declaredParts} parts but the buffer contains {expectedPart}.");

    var streams = new List<MediaStreamInfo>(2);
    var preserved = privateData.ToArray();
    var rawClass = (first.VideoClass & 0x0f) == 1;
    if (first.VideoClass != 0) {
      if (first.FpsNumerator == 0 || first.FpsDenominator == 0)
        throw new InvalidDataException("MLV declares a zero video frame rate.");
      if (rawClass && raw.IsEmpty)
        throw new InvalidDataException("MLV RAW video has no RAWI block.");
      var width = raw.IsEmpty ? 0 : U16(raw.Span, 16);
      var height = raw.IsEmpty ? 0 : U16(raw.Span, 18);
      var depth = raw.IsEmpty ? 0 : I32(raw.Span, 44);
      if (rawClass && (width == 0 || height == 0 || depth is < 1 or > 16))
        throw new InvalidDataException("MLV RAWI declares invalid dimensions or bit depth.");
      streams.Add(new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec(first.VideoClass),
        CodecId = $"MLV video class 0x{first.VideoClass:X4}",
        Width = width, Height = height, BitsPerPixel = depth,
        FrameRate = new(first.FpsNumerator, first.FpsDenominator),
        TimeBase = new(first.FpsDenominator, first.FpsNumerator),
        DeclaredFrameCount = videoCount,
        CodecPrivateData = raw,
        ContainerPrivateData = preserved,
      });
    }

    if (first.AudioClass != 0) {
      if ((first.AudioClass & 0x7f) == 1 && wave.IsEmpty)
        throw new InvalidDataException("MLV WAVE audio has no WAVI block.");
      var format = wave.IsEmpty ? 0 : U16(wave.Span, 16);
      var sampleRate = wave.IsEmpty ? 0 : I32(wave.Span, 20);
      var channels = wave.IsEmpty ? 0 : U16(wave.Span, 18);
      var depth = wave.IsEmpty ? 0 : U16(wave.Span, 30);
      if (!wave.IsEmpty && (sampleRate <= 0 || channels == 0 || U16(wave.Span, 28) == 0))
        throw new InvalidDataException("MLV WAVI declares invalid audio geometry.");
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Audio,
        Codec = first.AudioClass == 1 ? new((uint)format) : CodecTag.FromCharacters("MLVA"),
        CodecId = $"MLV audio class 0x{first.AudioClass:X4}, WAVE format {format}",
        SampleRate = sampleRate, Channels = channels, BitsPerSample = depth,
        TimeBase = sampleRate > 0 ? new(1, sampleRate) : new(1, 1_000_000),
        DeclaredFrameCount = audioCount,
        CodecPrivateData = wave.IsEmpty ? wave : wave[16..],
        ContainerPrivateData = streams.Count == 0 ? preserved : default,
      });
    }

    var packets = new CodedPacket[frames.Count];
    var index = 0;
    foreach (var frame in frames.OrderBy(f => f.Timestamp).ThenBy(f => f.Number).ThenByDescending(f => f.Video)) {
      var streamIndex = frame.Video || first.VideoClass == 0 ? 0 : 1;
      var stream = streams[streamIndex];
      var time = frame.Video ? (Int128)frame.Number
        : (Int128)frame.Timestamp * stream.TimeBase.Denominator / 1_000_000;
      if (time > long.MaxValue)
        throw new InvalidDataException("MLV audio timestamp exceeds the supported time range.");
      long? duration = frame.Video ? 1 : null;
      if (!frame.Video && first.AudioClass == 1 && !wave.IsEmpty) {
        var align = U16(wave.Span, 28);
        if (frame.Payload.Length % align != 0)
          throw new InvalidDataException("MLV audio packet ends inside a WAVE sample.");
        duration = frame.Payload.Length / align;
      }

      packets[index++] = new(streamIndex, frame.Payload, (long)time, (long)time, duration,
        frame.Video ? first.VideoClass is 1 or 2 or 3 or 0x21 : first.AudioClass == 1,
        ContainerPrivateData: frame.Prefix);
    }

    var metadata = _Metadata(first, streams, blocks);
    return new(streams.ToArray(), packets, blocks.ToArray(), metadata);
  }

  private static VideoMetadata _Metadata(Header header, List<MediaStreamInfo> streams, List<MlvBlock> blocks) {
    var entries = new List<TextMetadataEntry> { new("guid", $"0x{header.Guid:x16}") };
    foreach (var block in blocks) {
      var span = block.Data.Span;
      switch (block.Type) {
        case "EXPO" when span.Length >= 32:
          entries.Add(new("isoMode", U32(span, 16) == 0 ? "manual" : "auto"));
          _Number("isoValue", U32(span, 20));
          _Number("isoAnalog", U32(span, 24));
          _Number("digitalGain", U32(span, 28));
          if (span.Length >= 40) _Number("shutterValue", U64(span, 32));
          break;
        case "LENS" when span.Length >= 64:
          _Number("focalLength", U16(span, 16));
          _Number("focalDist", U16(span, 18));
          _Number("aperture", U16(span, 20));
          _Number("stabilizerMode", span[22]);
          _Number("autofocusMode", span[23]);
          _Number("flags", U32(span, 24));
          _Number("lensID", U32(span, 28));
          _Text("lensName", span.Slice(32, 32));
          if (span.Length >= 96) _Text("lensSerial", span.Slice(64, 32));
          break;
        case "IDNT" when span.Length >= 52:
          _Text("cameraName", span.Slice(16, 32));
          _Number("cameraModel", U32(span, 48));
          if (span.Length >= 84) _Text("cameraSerial", span.Slice(52, 32));
          break;
        case "WBAL" when span.Length >= 44:
          _Number("wb_mode", U32(span, 16));
          _Number("kelvin", U32(span, 20));
          _Number("wbgain_r", U32(span, 24));
          _Number("wbgain_g", U32(span, 28));
          _Number("wbgain_b", U32(span, 32));
          entries.Add(new("wbs_gm", I32(span, 36).ToString(CultureInfo.InvariantCulture)));
          entries.Add(new("wbs_ba", I32(span, 40).ToString(CultureInfo.InvariantCulture)));
          break;
        case "RTCI" when span.Length >= 36:
          entries.Add(new("time", FormattableString.Invariant(
            $"{1900 + U16(span, 26):D4}-{1 + U16(span, 24):D2}-{U16(span, 22):D2} {U16(span, 20):D2}:{U16(span, 18):D2}:{U16(span, 16):D2}")));
          break;
        case "INFO":
          _Text("info", span[16..]);
          break;
        case "DARK" when span.Length >= 20:
          _Number("samplesAveraged", U32(span, 16));
          break;
        case "STYL" when span.Length >= 52:
          _Number("picStyleId", U32(span, 16));
          _Signed("contrast", I32(span, 20));
          _Signed("sharpness", I32(span, 24));
          _Signed("saturation", I32(span, 28));
          _Signed("colortone", I32(span, 32));
          _Text("picStyleName", span.Slice(36, 16));
          break;
        case "VERS" when span.Length >= 20:
          _Text("version", span.Slice(20, (int)Math.Min(U32(span, 16), (uint)(span.Length - 20))));
          break;
        case "RAWC" when span.Length >= 32:
          _Number("sensorResX", U16(span, 16));
          _Number("sensorResY", U16(span, 18));
          _Number("sensorCrop", U16(span, 20));
          _Number("binningX", span[24]);
          _Number("skippingX", span[25]);
          _Number("binningY", span[26]);
          _Number("skippingY", span[27]);
          // SHRT_MIN stands for an unknown crop offset.
          if (I16(span, 28) != short.MinValue) _Signed("offsetX", I16(span, 28));
          if (I16(span, 30) != short.MinValue) _Signed("offsetY", I16(span, 30));
          break;
        case "DISO" when span.Length >= 24:
          _Number("dualMode", U32(span, 16));
          _Number("dualIsoValue", U32(span, 20));
          break;
        case "ELVL" when span.Length >= 24:
          _Number("roll", U32(span, 16));
          _Number("pitch", U32(span, 20));
          break;
        case "MARK" when span.Length >= 20:
          entries.Add(new("marker", FormattableString.Invariant($"{U32(span, 16)} at {block.Timestamp}")));
          break;
      }
    }

    TimeSpan? duration = null;
    var video = streams.FirstOrDefault(s => s.Kind == MediaStreamKind.Video);
    if (video?.DeclaredFrameCount is { } count && video.TimeBase.IsKnown) {
      var ticks = (Int128)count * video.TimeBase.Numerator * TimeSpan.TicksPerSecond / video.TimeBase.Denominator;
      if (ticks <= long.MaxValue)
        duration = TimeSpan.FromTicks((long)ticks);
    }

    return new() {
      Streams = streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
      TextEntries = entries,
      Title = entries.Where(e => e.Keyword == "info").Select(e => e.Text).FirstOrDefault(),
      Duration = duration,
    };

    void _Number(string key, ulong value) => entries.Add(new(key, value.ToString(CultureInfo.InvariantCulture)));
    void _Signed(string key, long value) => entries.Add(new(key, value.ToString(CultureInfo.InvariantCulture)));
    void _Text(string key, ReadOnlySpan<byte> bytes) {
      var end = bytes.IndexOf((byte)0);
      if (end >= 0) bytes = bytes[..end];
      if (!bytes.IsEmpty) entries.Add(new(key, Encoding.UTF8.GetString(bytes)));
    }
  }

  internal static IEnumerable<MlvBlock> Blocks(ReadOnlyMemory<byte> data) {
    for (var at = 0; at < data.Length;) {
      var span = data.Span[at..];
      if (span.Length < 16)
        throw new InvalidDataException($"Truncated MLV block header at {at}.");
      var size = U32(span, 4);
      if (size < 16 || size > span.Length)
        throw new InvalidDataException($"Invalid MLV block length {size} at {at}.");
      var type = Encoding.ASCII.GetString(span[..4]);
      yield return new(type, type == "MLVI" ? 0 : U64(span, 8), data.Slice(at, (int)size));
      at += (int)size;
    }
  }

  internal static Header _ReadHeader(ReadOnlySpan<byte> span) {
    if (span.Length < 52 || MatchesSignature(span) != true || U32(span, 4) > span.Length)
      throw new InvalidDataException("MLV does not begin with a complete v2.0 MLVI header.");
    return new((int)U32(span, 4), U64(span, 16), U16(span, 24), U16(span, 26),
      U16(span, 32), U16(span, 34), U32(span, 36), U32(span, 40), U32(span, 44), U32(span, 48));
  }

  private static void _CheckPart(Header first, Header part, int number) {
    if (part.Guid != first.Guid || part.Number != number || part.VideoClass != first.VideoClass
        || part.AudioClass != first.AudioClass || part.FpsNumerator != first.FpsNumerator || part.FpsDenominator != first.FpsDenominator)
      throw new InvalidDataException($"MLV part {number} does not match the primary recording header.");
  }

  internal static CodecTag VideoCodec(ushort videoClass) => videoClass switch {
    1 => RawCodec,
    2 => CodecTag.FromCharacters("I420"),
    3 => CodecTag.FromCharacters("MJPG"),
    4 => CodecTag.FromCharacters("H264"),
    0x21 => Lj92Codec,
    _ => CodecTag.FromCharacters("MLV?"),
  };

  internal static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
  internal static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
  internal static short I16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
  internal static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
  internal static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);

  internal readonly record struct Header(int Size, ulong Guid, ushort Number, ushort Count,
    ushort VideoClass, ushort AudioClass, uint VideoCount, uint AudioCount, uint FpsNumerator, uint FpsDenominator);
  private readonly record struct Frame(bool Video, uint Number, ulong Timestamp,
    ReadOnlyMemory<byte> Prefix, ReadOnlyMemory<byte> Payload);
}
