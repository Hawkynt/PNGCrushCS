using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dsicin;

/// <summary>Delphine Software International CIN, distinct from id Cinematic.</summary>
[FormatMimeType("video/x-dsicin")]
[FormatDetectionPriority(20)]
public sealed class DsicinContainer : IVideoContainerReader<DsicinContainer> {

  internal const uint Magic = 0x55AA0000;
  internal const uint FrameMarker = 0xAA55AA55;
  internal const int HeaderSize = 20;
  internal const int FrameHeaderSize = 16;
  internal static readonly CodecTag VideoCodec = CodecTag.FromCharacters("DSIV");
  internal static readonly CodecTag AudioCodec = CodecTag.FromCharacters("DSIA");

  public required ReadOnlyMemory<byte> Data { get; init; }
  public required int Width { get; init; }
  public required int Height { get; init; }

  public static string PrimaryExtension => ".cin";
  public static string[] FileExtensions => [".cin"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= HeaderSize
       && BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic
       && BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == 22050
       && header[16] == 16 && header[17] == 0 ? true : false;

  public static DsicinContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static DsicinContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
      throw new InvalidDataException("Missing or truncated Delphine CIN header.");
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("Delphine CIN requires 22050 Hz, 16-bit mono DPCM.");
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
    if (width == 0 || height == 0)
      throw new InvalidDataException("Delphine CIN has empty picture dimensions.");
    return new() { Data = data, Width = width, Height = height };
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(DsicinContainer container) => [
    new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoCodec, CodecId = "dsicinvideo",
      Width = container.Width, Height = container.Height, BitsPerPixel = 8,
      TimeBase = new(1, 12), FrameRate = new(12, 1),
      ContainerPrivateData = container.Data.Slice(4, 4),
    },
    new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = AudioCodec, CodecId = "dsicinaudio",
      SampleRate = 22050, Channels = 1, BitsPerSample = 16, TimeBase = new(1, 22050),
      ContainerPrivateData = container.Data.Slice(18, 2),
    },
  ];

  public static VideoMetadata Metadata(DsicinContainer container)
    => new() { Streams = [new(0, MediaStreamKind.Video, VideoCodec), new(1, MediaStreamKind.Audio, AudioCodec)] };

  public static IEnumerable<CodedPacket> ReadPackets(DsicinContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container.Data;
    var at = HeaderSize;
    long videoPts = 0, audioPts = 0;
    var firstAudio = true;
    while (at < data.Length) {
      if (data.Length - at < FrameHeaderSize)
        throw new InvalidDataException($"Truncated Delphine CIN record header at {at}.");
      var header = data.Span.Slice(at, FrameHeaderSize);
      var coding = header[0];
      var audioType = header[1];
      var signedCount = BinaryPrimitives.ReadInt16LittleEndian(header[2..]);
      var count = Math.Abs((int)signedCount);
      var paletteType = signedCount < 0 ? 1 : 0;
      var videoSize = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
      var audioSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
      if (BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) != FrameMarker || (paletteType == 0 && count > 256))
        throw new InvalidDataException($"Invalid Delphine CIN record header at {at}.");
      var payloadAt = at + FrameHeaderSize;
      var videoLength = (long)count * (3 + paletteType) + videoSize;
      if (videoLength + audioSize > data.Length - payloadAt || videoLength > int.MaxValue - 4)
        throw new InvalidDataException($"Truncated Delphine CIN record at {at}.");
      if (firstAudio && audioSize == 1)
        throw new InvalidDataException("Delphine CIN initial DPCM packet is missing its predictor seed.");
      var video = new byte[4 + (int)videoLength];
      video[0] = (byte)paletteType;
      BinaryPrimitives.WriteUInt16LittleEndian(video.AsSpan(1), (ushort)count);
      video[3] = coding;
      data.Span.Slice(payloadAt, (int)videoLength).CopyTo(video.AsSpan(4));
      var key = paletteType == 0 && count == 256 && coding is 9 or 35 or 37 or 38;
      yield return new(0, video, videoPts, videoPts, 1, key, ContainerPrivateData: new byte[] { audioType });
      ++videoPts;
      if (audioSize != 0) {
        var duration = (long)audioSize - (firstAudio ? 1 : 0);
        yield return new(1, data.Slice(payloadAt + (int)videoLength, (int)audioSize), audioPts, audioPts, duration);
        audioPts += duration;
        firstAudio = false;
      }
      at = payloadAt + (int)videoLength + (int)audioSize;
    }
  }
}
