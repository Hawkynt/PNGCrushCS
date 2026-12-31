using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.JpegXs;
using FileFormat.Core;
using FileFormat.JpegXs;

namespace FileFormat.JpegXsVideo;

/// <summary>Raw JPEG XS video: the codestreams of a film one after the other, as JPEG XS encoders write them.</summary>
/// <remarks>
/// Such a file has no header, no frame rate and no word on colours or fields; every codestream is a packet. One with a
/// single codestream is a picture and left to the image formats. The codestreams are found by the lengths they state.
/// </remarks>
public sealed class JpegXsVideoContainer : IVideoContainerReader<JpegXsVideoContainer> {

  private readonly MediaStreamInfo[] _streams;

  private JpegXsVideoContainer(ReadOnlyMemory<byte> data, MediaStreamInfo stream) => (this.Data, this._streams) = (data, [stream]);

  /// <summary>The codestreams.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  public static string PrimaryExtension => ".jxs";
  public static string[] FileExtensions => [".jxs", ".jxsc"];

  /// <summary>True where a second codestream follows the first within the data at hand; one alone is a picture.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (!JpegXsPicture.Starts(header))
      return false;

    try {
      return JpegXsPicture.Starts(header[JpegXsCodestreamInfo.Read(header).Length..]) ? true : null;
    } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
      return null; // The first codestream is longer than the data at hand, or damaged.
    }
  }

  /// <summary>Whether a second codestream follows the first in a file, whose pictures may be far longer than a probe of its start.</summary>
  internal static bool MatchesFile(Stream stream) {
    Span<byte> start = stackalloc byte[44];
    stream.Position = 0;
    if (stream.ReadAtLeast(start, start.Length, false) < start.Length || !JpegXsPicture.Starts(start) || start[4] != 0 || start[5] > 32)
      return false;

    // The picture header follows the capabilities and begins with the length of the codestream, or 0 where that varies.
    var header = start[(4 + start[5])..];
    if (header is not [0xFF, 0x12, 0, 26, ..])
      return false;

    long length = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
    if (length == 0) {
      stream.Position = 0;
      var data = new byte[(int)Math.Min(stream.Length, Array.MaxLength)];
      stream.ReadExactly(data);
      return MatchesSignature(data) == true;
    }

    if (length > stream.Length - 4)
      return false;

    stream.Position = length;
    stream.ReadExactly(start[..4]);
    return JpegXsPicture.Starts(start[..4]);
  }

  public static JpegXsVideoContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static JpegXsVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static JpegXsVideoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JPEG XS video file not found.", file.FullName);

    return _Open(File.ReadAllBytes(file.FullName));
  }

  private static JpegXsVideoContainer _Open(byte[] data) {
    if (!JpegXsPicture.Starts(data))
      throw new InvalidDataException("The file does not begin with a JPEG XS codestream.");

    var first = JpegXsCodestreamInfo.Read(data);
    if (!JpegXsPicture.Starts(data.AsSpan(first.Length)))
      throw new InvalidDataException("The file holds one JPEG XS codestream, which makes it a picture and not a film.");

    return new(data, new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = JpegXsVideoInfo.Codec, CodecId = "jpegxs", Width = first.Width, Height = first.Height,
    });
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(JpegXsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <exception cref="InvalidDataException">A codestream is damaged or cut off, or something else follows it.</exception>
  public static IEnumerable<CodedPacket> ReadPackets(JpegXsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Split(container.Data);
  }

  public static IEnumerable<CodedPacket> ReadPackets(JpegXsVideoContainer container, int streamIndex) => streamIndex == 0 ? ReadPackets(container) : [];

  private static IEnumerable<CodedPacket> _Split(ReadOnlyMemory<byte> data) {
    for (long number = 0; !data.IsEmpty; ++number) {
      var info = JpegXsCodestreamInfo.Read(data.Span);
      yield return new(0, data[..info.Length], number, number, IsKeyFrame: number == 0 || !info.IsTemporal);
      data = data[info.Length..];
    }
  }

  public static VideoMetadata Metadata(JpegXsVideoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, JpegXsVideoInfo.Codec)] };
  }
}
