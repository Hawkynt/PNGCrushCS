using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Dpeg;

/// <summary>Packet reader for the documented Escal DPEG framing; coded pictures remain opaque.</summary>
[FormatMimeType("video/x-dpeg")]
[FormatDetectionPriority(180)]
public sealed class DpegContainer : IVideoContainerReader<DpegContainer> {

  internal const int HeaderSize = 256;
  internal const int PrefixSize = 5;
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("dpeg");
  internal static readonly CodecTag AudioTag = CodecTag.FromCharacters("dpad");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly uint _trailerOffset;

  private DpegContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this.Width = _Word(data.Span, 0x5A);
    this.Height = _Word(data.Span, 0x5C);
    this.SampleRate = _Word(data.Span, 0x6C);
    this.Channels = _Word(data.Span, 0x6E);
    this._trailerOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[0x8C..]);
    if ((this.SampleRate == 0) != (this.Channels == 0))
      throw new InvalidDataException("DPEG audio rate and channel count must both be present or both absent.");
    if (this._trailerOffset != 0 && this._trailerOffset < HeaderSize + PrefixSize)
      throw new InvalidDataException("DPEG trailer offset overlaps the header or terminator.");
  }

  public int Width { get; }
  public int Height { get; }
  public int SampleRate { get; }
  public int Channels { get; }
  public ReadOnlyMemory<byte> Header => this._data[..HeaderSize];

  public static string PrimaryExtension => ".dpg";
  public static string[] FileExtensions => [".dpg"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize && _String(header[..0x28]) && _String(header[0x28..0x50])
       && header[0x50] == 7 && _Word(header, 0x5A) > 0 && _Word(header, 0x5C) > 0
      ? true : null;

  public static DpegContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static DpegContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < HeaderSize)
      throw new InvalidDataException("DPEG's 256-byte header is truncated.");
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("The header does not match the documented DPEG layout.");
    return new(data);
  }

  public static DpegContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag,
      Width = container.Width, Height = container.Height, BitsPerPixel = 8,
      ContainerPrivateData = container.Header,
    };
    return container.Channels == 0 ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "DPEG IMA ADPCM",
      SampleRate = container.SampleRate, Channels = container.Channels,
      TimeBase = new Rational(1, container.SampleRate),
    }];
  }

  public static VideoMetadata Metadata(DpegContainer container)
    => new() { Streams = Streams(container).Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  public static IEnumerable<CodedPacket> ReadPackets(DpegContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var limit = container._trailerOffset == 0 ? data.Length : (int)Math.Min(container._trailerOffset, (uint)data.Length);
    var offset = HeaderSize;
    int? sizeBias = null;
    long frame = 0, sample = 0;
    while (true) {
      if (limit - offset < PrefixSize)
        throw new InvalidDataException($"DPEG record prefix at {offset} is truncated.");
      var prefix = data.Slice(offset, PrefixSize);
      var size = BinaryPrimitives.ReadUInt32LittleEndian(prefix.Span);
      var flags = prefix.Span[4];
      if (size == 0 && flags == 0) {
        if (container._trailerOffset != 0 && container._trailerOffset > data.Length)
          throw new InvalidDataException("DPEG trailer offset extends beyond the file.");
        if (offset + PrefixSize != limit)
          throw new NotSupportedException("DPEG contains undocumented bytes between the terminator and trailer.");
        yield break;
      }

      _ValidateFlags(flags);
      var payloadAt = offset + PrefixSize;
      var audioLength = 0;
      var audioPrefix = container.Channels == 0 ? 0 : 2;
      if (audioPrefix != 0) {
        if (limit - payloadAt < audioPrefix)
          throw new InvalidDataException("DPEG audio size is truncated.");
        audioLength = _Word(data.Span, payloadAt);
      } else if ((flags & 1) != 0)
        throw new InvalidDataException("DPEG frame declares audio but the header does not.");

      if (sizeBias == null) {
        if ((flags & 2) == 0)
          throw new NotSupportedException("DPEG framing cannot be established without an initial raw intra picture.");
        var knownLength = _IntraLength(container.Width, container.Height, flags) + audioPrefix + audioLength;
        var bias = (long)size - knownLength;
        if (bias is not (0 or 1 or 5))
          throw new InvalidDataException("DPEG initial intra record size does not match its raw picture geometry.");
        sizeBias = (int)bias;
      }

      var payloadLength = (long)size - sizeBias.Value;
      if (payloadLength <= audioPrefix + audioLength || payloadLength > limit - payloadAt)
        throw new InvalidDataException($"DPEG record at {offset} has an invalid or truncated payload.");
      var pictureLength = (int)payloadLength - audioPrefix - audioLength;
      if ((flags & 2) != 0 && pictureLength != _IntraLength(container.Width, container.Height, flags))
        throw new InvalidDataException("DPEG intra picture length does not match its raw geometry.");

      if (audioLength != 0) {
        if (audioLength < 4)
          throw new InvalidDataException("DPEG audio block is shorter than its predictor header.");
        var audio = data.Slice(payloadAt + audioPrefix, audioLength);
        var count = _Word(audio.Span, 0);
        if (container.Channels == 1) {
          if (count == 0 || audio.Span[3] > 88 || (count - 1 + 1) / 2 > audioLength - 4)
            throw new InvalidDataException("DPEG mono IMA block has an invalid sample count or step index.");
          yield return new(1, audio, sample, sample, count, true);
          sample += count;
        } else
          yield return new(1, audio);
      }

      yield return new(0, data.Slice(payloadAt + audioPrefix + audioLength, pictureLength),
        frame, frame, IsKeyFrame: (flags & 2) != 0, ContainerPrivateData: prefix);
      ++frame;
      offset = payloadAt + (int)payloadLength;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(DpegContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  internal static void _ValidateFlags(byte flags) {
    if ((flags & 0xF0) != 0 || (flags & 0x0E) is not (2 or 6 or 8))
      throw new NotSupportedException($"DPEG frame flags 0x{flags:X2} are not a documented video mode.");
  }

  private static long _IntraLength(int width, int height, byte flags) {
    if ((flags & 4) == 0)
      return 768L + (long)width * height;
    if ((width & 1) != 0)
      throw new InvalidDataException("DPEG horizontally doubled intra picture needs an even width.");
    return 768L + (long)(width / 2) * height;
  }

  private static int _Word(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

  private static bool _String(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    if (end < 0)
      end = field.Length;
    if (end == 0)
      return false;
    foreach (var value in field[..end])
      if (value is < 0x20 or > 0x7E)
        return false;
    return true;
  }
}
