using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.InteractivePicturesVid;

/// <summary>Demultiplexes the documented Interactive Pictures VID frame envelope without decoding tiles.</summary>
[FormatMimeType("video/x-interactive-pictures-vid")]
public sealed class InteractivePicturesVidContainer : IVideoContainerReader<InteractivePicturesVidContainer> {

  internal const int HeaderSize = 256;
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("IVD ");
  internal static readonly CodecTag AudioTag = CodecTag.FromCharacters("IVDA");

  private readonly ReadOnlyMemory<byte> _data;
  private readonly int _paletteSize;
  private readonly int _width;
  private readonly int _height;
  private readonly int _fps;
  private readonly int _sampleRate;
  private readonly uint _frameCount;

  private InteractivePicturesVidContainer(ReadOnlyMemory<byte> data) {
    if (data.Length < HeaderSize || MatchesSignature(data.Span) != true)
      throw new InvalidDataException("Interactive Pictures VID header is missing or invalid.");
    this._data = data;
    var header = data.Span;
    this._width = BinaryPrimitives.ReadUInt16LittleEndian(header[13..]);
    this._height = BinaryPrimitives.ReadUInt16LittleEndian(header[15..]);
    this._fps = header[18];
    this._frameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    this._paletteSize = 3 * BinaryPrimitives.ReadUInt16LittleEndian(header[19..]);
    var rate = BinaryPrimitives.ReadUInt32LittleEndian(header[21..]);
    if (this._fps == 0 || this._paletteSize > 768 || rate > int.MaxValue)
      throw new InvalidDataException("Interactive Pictures VID has an invalid frame rate, palette count or audio rate.");
    if (data.Length - HeaderSize < this._paletteSize)
      throw new InvalidDataException("Interactive Pictures VID initial palette is truncated.");
    this._sampleRate = (int)rate;
  }

  public static string PrimaryExtension => ".evd";
  public static string[] FileExtensions => [".evd", ".fvd", ".gvd"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 17 && header.StartsWith("VID\u0001"u8)
      && BinaryPrimitives.ReadUInt16LittleEndian(header[13..]) is >= 8 and <= 320
      && BinaryPrimitives.ReadUInt16LittleEndian(header[15..]) is >= 8 and <= 240;

  public static InteractivePicturesVidContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static InteractivePicturesVidContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static InteractivePicturesVidContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(InteractivePicturesVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var timeBase = new Rational(1, container._fps);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag, CodecId = "ivd",
      Width = container._width, Height = container._height, BitsPerPixel = 8,
      TimeBase = timeBase, FrameRate = new(container._fps, 1),
      DeclaredFrameCount = container._frameCount,
      CodecPrivateData = container._data.Slice(HeaderSize, container._paletteSize),
      ContainerPrivateData = container._data[..HeaderSize],
    };
    return container._sampleRate == 0 ? [video] : [video, new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioTag, CodecId = "ivd-audio",
      SampleRate = container._sampleRate, TimeBase = timeBase,
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(InteractivePicturesVidContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    var at = HeaderSize + container._paletteSize;
    // Each payload follows its own length: audio (only when the header declares an audio rate),
    // then the palette update, then the video.
    var hasAudio = container._sampleRate != 0;
    for (long frame = 0; frame < container._frameCount; ++frame) {
      var audio = hasAudio ? _Length(data.Span, ref at, frame) : 0;
      if (audio != 0)
        yield return new(1, data.Slice(at, audio), frame, frame, 1);
      at += audio;

      var palette = _Length(data.Span, ref at, frame);
      if (palette > 768 || palette % 3 != 0)
        throw new InvalidDataException($"Interactive Pictures VID frame {frame} has an invalid palette update.");
      var paletteAt = at;
      at += palette;
      var video = _Length(data.Span, ref at, frame);

      // Preserve the frame-local palette update together with its coded video.
      var packet = new byte[2 + palette + video];
      BinaryPrimitives.WriteUInt16LittleEndian(packet, (ushort)palette);
      data.Span.Slice(paletteAt, palette).CopyTo(packet.AsSpan(2));
      data.Span.Slice(at, video).CopyTo(packet.AsSpan(2 + palette));
      yield return new(0, packet, frame, frame, 1);
      at += video;
    }
    if (at != data.Length)
      throw new InvalidDataException("Interactive Pictures VID has bytes after its declared frame count.");
  }

  // Reads a 16-bit payload length and checks that the payload follows in full.
  private static int _Length(ReadOnlySpan<byte> data, ref int at, long frame) {
    if (data.Length - at < 2)
      throw new InvalidDataException($"Interactive Pictures VID frame {frame} header is truncated.");
    var length = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    at += 2;
    if (length > data.Length - at)
      throw new InvalidDataException($"Interactive Pictures VID frame {frame} payload is truncated.");
    return length;
  }

  public static VideoMetadata Metadata(InteractivePicturesVidContainer container) {
    var streams = Streams(container);
    var metadata = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      metadata[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);
    return new() {
      Streams = metadata,
      Duration = new Rational(1, container._fps).Scale(container._frameCount),
    };
  }
}
