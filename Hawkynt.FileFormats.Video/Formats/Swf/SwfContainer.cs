using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Swf;

/// <summary>Embedded media in a Shockwave Flash movie, without executing its display list or scripts.</summary>
[FormatMimeType("application/x-shockwave-flash")]
public sealed class SwfContainer : IVideoContainerReader<SwfContainer> {

  private const int _MAX_BODY = 256 * 1024 * 1024;
  private readonly ReadOnlyMemory<byte> _body;
  private readonly int _firstTag;
  private readonly ushort _rate;
  private readonly ushort _frames;
  private readonly List<MediaStreamInfo> _streams = [];
  private readonly Dictionary<int, int> _videoIds = [];
  private readonly Dictionary<int, int> _audioHeads = [];
  private int _jpeg = -1;

  private SwfContainer(ReadOnlyMemory<byte> body) {
    this._body = body;
    if (body.IsEmpty)
      throw new InvalidDataException("Missing SWF RECT.");
    var bits = body.Span[0] >> 3;
    this._firstTag = (5 + 4 * bits + 7) / 8 + 4;
    if (this._firstTag > body.Length)
      throw new InvalidDataException("Incomplete SWF movie header.");
    this._rate = _U16(body, this._firstTag - 4);
    this._frames = _U16(body, this._firstTag - 2);
    if (this._rate == 0)
      throw new InvalidDataException("SWF frame rate is zero.");

    // Discover declarations without retaining a packet index. A broken final tag is reported
    // by the packet iterator after the complete preceding packets have been returned.
    using var tags = this._Tags().GetEnumerator();
    while (true) {
      try {
        if (!tags.MoveNext())
          break;
      } catch (InvalidDataException) {
        break;
      }
      var tag = tags.Current;
      var data = tag.Data;
      switch (tag.Code) {
        case 60 when data.Length >= 10:
          var id = _U16(data, 0);
          if (this._videoIds.ContainsKey(id))
            throw new InvalidDataException($"Duplicate SWF video character {id}.");
          this._videoIds.Add(id, this._streams.Count);
          this._streams.Add(new() {
            Index = this._streams.Count, Kind = MediaStreamKind.Video,
            Codec = _VideoCodec(data.Span[9]), Handler = new(data.Span[9]),
            Width = _U16(data, 4), Height = _U16(data, 6),
            DeclaredFrameCount = _U16(data, 2), TimeBase = new(256, this._rate),
            FrameRate = new(this._rate, 256), ContainerPrivateData = data.Slice(8, 1),
          });
          break;
        case 18 or 45 when data.Length >= 4 && (data.Span[1] >> 4 != 2 || data.Length >= 6):
          var flags = data.Span[1];
          var rate = (flags >> 2 & 3) switch { 0 => 5512, 1 => 11025, 2 => 22050, _ => 44100 };
          this._audioHeads.Add(tag.Offset, this._streams.Count);
          this._streams.Add(new() {
            Index = this._streams.Count, Kind = MediaStreamKind.Audio,
            Codec = _AudioCodec(flags), Handler = new((uint)(flags >> 4)),
            SampleRate = rate, Channels = (flags & 1) + 1, BitsPerSample = (flags & 2) != 0 ? 16 : 8,
            TimeBase = new(1, rate), ContainerPrivateData = data,
          });
          break;
        case 21 or 35 when this._jpeg < 0:
          this._jpeg = this._streams.Count;
          this._streams.Add(new() {
            Index = this._jpeg, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
            TimeBase = new(256, this._rate), FrameRate = new(this._rate, 256),
          });
          break;
      }
    }
  }

  public static string PrimaryExtension => ".swf";
  public static string[] FileExtensions => [".swf"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[0] is (byte)'F' or (byte)'C' or (byte)'Z'
      && header[1] == (byte)'W' && header[2] == (byte)'S' && header[3] != 0 ? true : null;

  public static SwfContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static SwfContainer FromFile(FileInfo file) => FromBytes(File.ReadAllBytes(file.FullName));

  public static SwfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < 8 || MatchesSignature(data) != true)
      throw new InvalidDataException("Invalid SWF file header.");
    var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
    if (length < 8 || length - 8 > _MAX_BODY)
      throw new InvalidDataException("SWF body length is outside the supported bound.");
    var size = (int)length - 8;
    if (data[0] == 'F')
      return new(data.AsMemory(8, Math.Min(size, data.Length - 8)));
    if (data[0] == 'Z') {
      if (data.Length < 17 || data[3] < 13)
        throw new InvalidDataException("Incomplete or invalid SWF ZWS header.");
      var compressedLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
      // Adobe-era encoders have used lengths both including and excluding the property bytes.
      if (compressedLength != data.Length - 17 && compressedLength != data.Length - 12)
        throw new InvalidDataException("SWF ZWS compressed length does not match the file.");
      return new(SwfLzma.Decode(data.AsMemory(17), data.AsSpan(12, 5), size));
    }
    using var input = new MemoryStream(data, 8, data.Length - 8, writable: false);
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    // Grow only as bytes are actually decompressed; never allocate the claimed size upfront.
    using var output = new MemoryStream();
    var buffer = new byte[8192];
    while (true) {
      var read = zlib.Read(buffer, 0, (int)Math.Min(buffer.Length, size - output.Length + 1));
      if (read == 0)
        break;
      if (output.Length + read > size)
        throw new InvalidDataException("SWF zlib body exceeds its declared length.");
      output.Write(buffer, 0, read);
    }
    return new(output.ToArray());
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SwfContainer container) => container._streams;

  public static VideoMetadata Metadata(SwfContainer container) => new() {
    Duration = TimeSpan.FromSeconds(container._frames * 256.0 / container._rate),
    Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray(),
  };

  public static IEnumerable<CodedPacket> ReadPackets(SwfContainer container) => container._Packets();

  public static IEnumerable<CodedPacket> ReadPackets(SwfContainer container, int streamIndex)
    => container._Packets().Where(p => p.StreamIndex == streamIndex);

  private IEnumerable<CodedPacket> _Packets() {
    var audio = -1;
    long samples = 0;
    long jpegFrame = 0;
    foreach (var tag in this._Tags()) {
      var data = tag.Data;
      switch (tag.Code) {
        case 60:
          if (data.Length < 10)
            throw new InvalidDataException("Incomplete SWF DefineVideoStream.");
          break;
        case 61:
          if (data.Length < 4)
            throw new InvalidDataException("Incomplete SWF VideoFrame.");
          if (!this._videoIds.TryGetValue(_U16(data, 0), out var index))
            throw new InvalidDataException("SWF VideoFrame references an undeclared video character.");
          var frame = _U16(data, 2);
          var payload = data[4..];
          var video = this._streams[index];
          ReadOnlyMemory<byte> framing = default;
          // FFmpeg and some Flash encoders use the FLV frame-type/codec byte for Screen Video.
          // The published SWF structure has no such byte, so recognize raw grid geometry first.
          if (video.Handler.Value == 3 && !payload.IsEmpty
              && (payload.Span[0] & 15) == 3 && (payload.Span[0] >> 4) is 1 or 2
              && !_ScreenGeometry(payload, video)) {
            framing = payload[..1];
            payload = payload[1..];
          }
          yield return new(index, payload, frame, frame, 1,
            framing.IsEmpty ? _IsKey(video.Handler.Value, payload, frame) : (framing.Span[0] >> 4) == 1,
            ContainerPrivateData: framing);
          break;
        case 18 or 45:
          if (!this._audioHeads.TryGetValue(tag.Offset, out audio))
            throw new InvalidDataException("Incomplete SWF SoundStreamHead.");
          samples = 0;
          break;
        case 19:
          if (audio < 0)
            throw new InvalidDataException("SWF SoundStreamBlock has no stream header.");
          var stream = this._streams[audio];
          var count = (long)_U16(stream.ContainerPrivateData, 2);
          var prefix = 0;
          if (stream.Handler.Value == 2) {
            if (data.Length < 4)
              throw new InvalidDataException("Incomplete SWF MP3 block header.");
            count = _U16(data, 0);
            prefix = 4;
          } else if (stream.Handler.Value is 0 or 3) {
            var bytesPerSample = stream.Channels * stream.BitsPerSample / 8;
            count = data.Length / bytesPerSample;
          }
          yield return new(audio, data[prefix..], samples, samples, count, true,
            ContainerPrivateData: data[..prefix]);
          samples += count;
          break;
        case 21 or 35:
          var start = tag.Code == 35 ? 6 : 2;
          if (data.Length < start)
            throw new InvalidDataException("Incomplete SWF JPEG tag.");
          var size = tag.Code == 35 ? BinaryPrimitives.ReadUInt32LittleEndian(data.Span[2..]) : (uint)(data.Length - start);
          if (size > data.Length - start)
            throw new InvalidDataException("SWF JPEG image length exceeds its tag.");
          var image = data.Slice(start, (int)size);
          if (image.Span.StartsWith(new byte[] { 0xFF, 0xD9, 0xFF, 0xD8 })
              || image.Span.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }))
            image = image[4..];
          if (!image.Span.StartsWith(new byte[] { 0xFF, 0xD8 }))
            throw new NotSupportedException("SWF JPEG tag contains a non-JPEG bitmap.");
          yield return new(this._jpeg, image, jpegFrame, jpegFrame++, 1, true,
            ContainerPrivateData: data.Slice(start + (int)size));
          break;
      }
    }
  }

  private IEnumerable<(int Code, int Offset, ReadOnlyMemory<byte> Data)> _Tags() {
    var at = this._firstTag;
    while (at < this._body.Length) {
      var offset = at;
      if (at > this._body.Length - 2)
        throw new InvalidDataException("Incomplete SWF tag header.");
      var header = _U16(this._body, at);
      at += 2;
      uint size = (uint)(header & 63);
      if (size == 63) {
        if (at > this._body.Length - 4)
          throw new InvalidDataException("Incomplete SWF long tag header.");
        size = BinaryPrimitives.ReadUInt32LittleEndian(this._body.Span[at..]);
        at += 4;
      }
      if (size > this._body.Length - at)
        throw new InvalidDataException("SWF tag extends past the available movie body.");
      if (header >> 6 == 0)
        yield break;
      yield return (header >> 6, offset, this._body.Slice(at, (int)size));
      at += (int)size;
    }
    throw new InvalidDataException("SWF movie has no complete End tag.");
  }

  private static ushort _U16(ReadOnlyMemory<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data.Span[offset..]);

  internal static CodecTag _VideoCodec(uint codec) => codec switch {
    2 => CodecTag.FromCharacters("FLV1"), 3 => CodecTag.FromCharacters("FSV1"),
    4 => CodecTag.FromCharacters("VP6F"), 5 => CodecTag.FromCharacters("VP6A"),
    6 => CodecTag.FromCharacters("FSV2"), _ => new(codec),
  };

  internal static CodecTag _AudioCodec(byte flags) => (flags >> 4) switch {
    0 => new(0), // Native-endian PCM (endianness is not specified by the file).
    3 => CodecTag.FromCharacters((flags & 2) == 0 ? "raw " : "sowt"),
    1 => new(1), 2 or 14 => CodecTag.FromCharacters(".mp3"),
    _ => new((uint)(flags >> 4)),
  };

  private static bool _IsKey(uint codec, ReadOnlyMemory<byte> data, ushort frame) {
    if (data.IsEmpty)
      return false;
    return codec switch {
      2 => _SparkKey(data.Span),
      3 => _ScreenKey(data.Span),
      4 => (data.Span[0] & 0x80) == 0,
      5 => data.Length > 3 && (data.Span[3] & 0x80) == 0,
      _ => frame == 0,
    };
  }
  private static bool _ScreenGeometry(ReadOnlyMemory<byte> data, MediaStreamInfo stream)
    => data.Length >= 4
       && (BinaryPrimitives.ReadUInt16BigEndian(data.Span) & 4095) == stream.Width
       && (BinaryPrimitives.ReadUInt16BigEndian(data.Span[2..]) & 4095) == stream.Height;

  private static bool _ScreenKey(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      return false;
    var width = BinaryPrimitives.ReadUInt16BigEndian(data) & 4095;
    var height = BinaryPrimitives.ReadUInt16BigEndian(data[2..]) & 4095;
    if (width == 0 || height == 0)
      return false;
    var cellWidth = ((data[0] >> 4) + 1) * 16;
    var cellHeight = ((data[2] >> 4) + 1) * 16;
    var cells = ((width + cellWidth - 1) / cellWidth) * ((height + cellHeight - 1) / cellHeight);
    var at = 4;
    for (var i = 0; i < cells; ++i) {
      if (at > data.Length - 2)
        return false;
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      at += 2;
      if (length == 0 || length > data.Length - at)
        return false;
      at += length;
    }
    return true;
  }

  private static bool _SparkKey(ReadOnlySpan<byte> data) {
    // PSC (17), version (5), temporal reference (8), size code (3), optional dimensions,
    // then the two-bit picture type; zero is intra.
    if (data.Length < 5 || data[0] != 0 || data[1] != 0 || (data[2] & 0x80) == 0)
      return false;
    var format = (data[3] & 3) << 1 | data[4] >> 7;
    var bit = 33 + (format == 0 ? 16 : format == 1 ? 32 : 0);
    return bit + 2 <= data.Length * 8L
      && ((data[bit / 8] >> (7 - bit % 8)) & 1) == 0
      && ((data[(bit + 1) / 8] >> (7 - (bit + 1) % 8)) & 1) == 0;
  }
}
