using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.MpJpeg;

/// <summary>A saved multipart/x-mixed-replace JPEG response body.</summary>
[FormatMimeType("multipart/x-mixed-replace")]
public sealed class MpJpegContainer : IVideoContainerReader<MpJpegContainer> {

  private static readonly CodecTag _codec = CodecTag.FromCharacters("MJPG");
  private readonly ReadOnlyMemory<byte> _data;
  private readonly byte[] _boundary;

  private MpJpegContainer(ReadOnlyMemory<byte> data, byte[] boundary) {
    this._data = data;
    this._boundary = boundary;
  }

  public static string PrimaryExtension => ".mpjpeg";
  public static string[] FileExtensions => [".mpjpeg", ".mjpg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    var at = 0;
    var boundary = _FirstBoundary(header, ref at);
    return !boundary.IsEmpty && _Headers(header, ref at, out var type, out _, out _)
      && string.Equals(type, "image/jpeg", StringComparison.OrdinalIgnoreCase);
  }

  public static MpJpegContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MpJpegContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MpJpegContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  private static MpJpegContainer _Open(ReadOnlyMemory<byte> data) {
    var at = 0;
    var boundary = _FirstBoundary(data.Span, ref at);
    if (boundary.IsEmpty)
      throw new InvalidDataException("MIME multipart JPEG needs an initial boundary line.");

    return new(data[FindBoundary(data.Span, 0, boundary)..], boundary.ToArray());
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MpJpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var (width, height) = _Dimensions(container);
    return [new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = _codec,
      Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    }];
  }

  public static VideoMetadata Metadata(MpJpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, _codec)] };
  }

  public static IEnumerable<CodedPacket> ReadPackets(MpJpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var boundary = container._boundary;
    var at = 0;
    var ordinal = 0L;
    while (at < data.Length) {
      if (!_Delimiter(data.Span, at, boundary, out var after, out var closing) || closing)
        yield break;
      var start = after;
      var headers = _Headers(data.Span, ref start, out var type, out var length, out var transfer);
      var next = FindBoundary(data.Span, headers ? start : after, boundary);
      at = next < 0 ? data.Length : next;
      if (!headers)
        continue;
      if (!string.Equals(type, "image/jpeg", StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException($"MIME multipart JPEG part type '{type ?? "(missing)"}' is not image/jpeg.");
      if (transfer != null && !string.Equals(transfer, "binary", StringComparison.OrdinalIgnoreCase)
          && !string.Equals(transfer, "8bit", StringComparison.OrdinalIgnoreCase))
        throw new NotSupportedException($"MIME multipart JPEG transfer encoding '{transfer}' is not binary.");

      var end = at;
      if (end > start && data.Span[end - 1] == (byte)'\n') {
        --end;
        if (end > start && data.Span[end - 1] == (byte)'\r')
          --end;
      }
      var size = end - start;
      if (size <= 0 || (length.HasValue && length.Value != size) || !IsCompleteJpeg(data.Span.Slice(start, size)))
        continue;

      yield return new(0, data.Slice(start, size), ordinal, ordinal, IsKeyFrame: true);
      ++ordinal;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(MpJpegContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  // Geometry is carried by the first JPEG's SOF, not by the MIME headers.
  // Read only that packet and reuse the JPEG segment layout; never decode pixels to discover size.
  private static (int Width, int Height) _Dimensions(MpJpegContainer container) {
    using var packets = ReadPackets(container).GetEnumerator();
    if (!packets.MoveNext())
      return default;
    var frame = packets.Current.Data.Span;
    foreach (var chunk in JpegChunkLayout.Enumerate(frame)) {
      if (!chunk.Name.StartsWith("SOF", StringComparison.Ordinal) || chunk.Length < 10)
        continue;
      var header = frame.Slice((int)chunk.Offset, 10);
      return (BinaryPrimitives.ReadUInt16BigEndian(header[7..]), BinaryPrimitives.ReadUInt16BigEndian(header[5..]));
    }
    return default;
  }

  internal static bool IsCompleteJpeg(ReadOnlySpan<byte> frame)
    => frame.Length >= 4 && frame[0] == 0xFF && frame[1] == 0xD8
      && frame[^2] == 0xFF && frame[^1] == 0xD9
      && JpegChunkLayout.FirstImageLength(frame) == frame.Length;

  private static ReadOnlySpan<byte> _FirstBoundary(ReadOnlySpan<byte> data, scoped ref int at) {
    ReadOnlySpan<byte> line;
    do {
      if (!_Line(data, ref at, out line))
        return default;
    } while (line.IsEmpty);
    line = _Trim(line);
    if (line.Length is < 3 or > 72 || !line.StartsWith("--"u8))
      return default;
    foreach (var b in line[2..])
      if (!(b is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9'
          || "'()+_,-./:=? "u8.Contains(b)))
        return default;
    return line;
  }

  private static bool _Line(ReadOnlySpan<byte> data, scoped ref int at, out ReadOnlySpan<byte> line) {
    line = default;
    var end = data[at..].IndexOf((byte)'\n');
    if (end < 0 || end > 8192)
      return false;
    line = data.Slice(at, end);
    at += end + 1;
    if (!line.IsEmpty && line[^1] == (byte)'\r')
      line = line[..^1];
    return true;
  }

  private static ReadOnlySpan<byte> _Trim(ReadOnlySpan<byte> line) {
    while (!line.IsEmpty && line[^1] is (byte)' ' or (byte)'\t')
      line = line[..^1];
    return line;
  }

  private static bool _Headers(ReadOnlySpan<byte> data, ref int at, out string? type, out int? length, out string? transfer) {
    type = transfer = null;
    length = null;
    var begin = at;
    while (at - begin < 65536 && _Line(data, ref at, out var line)) {
      if (line.IsEmpty)
        return true;
      var colon = line.IndexOf((byte)':');
      if (colon <= 0)
        return false;
      var name = Encoding.ASCII.GetString(line[..colon]).Trim();
      var value = Encoding.ASCII.GetString(line[(colon + 1)..]).Trim();
      if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
        type = value.Split(';', 2)[0].Trim();
      else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) {
        if (length.HasValue || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
          return false;
        length = count;
      } else if (name.Equals("Content-Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
        transfer = value;
    }
    return false;
  }

  private static bool _Delimiter(ReadOnlySpan<byte> data, int at, ReadOnlySpan<byte> boundary, out int after, out bool closing) {
    after = at;
    closing = false;
    if (!data[at..].StartsWith(boundary))
      return false;
    if (!_Line(data, ref after, out var line)) {
      line = data[at..];
      if (line.Length > boundary.Length + 2)
        return false;
      after = data.Length;
    }
    var suffix = _Trim(line[boundary.Length..]);
    closing = suffix.SequenceEqual("--"u8);
    return suffix.IsEmpty || closing;
  }

  internal static int FindBoundary(ReadOnlySpan<byte> data, int at, ReadOnlySpan<byte> boundary) {
    while (at < data.Length) {
      var index = data[at..].IndexOf(boundary);
      if (index < 0)
        return -1;
      at += index;
      if ((at == 0 || data[at - 1] == (byte)'\n') && _Delimiter(data, at, boundary, out _, out _))
        return at;
      ++at;
    }
    return -1;
  }
}
