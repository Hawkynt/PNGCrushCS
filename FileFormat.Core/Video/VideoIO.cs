using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Core;

/// <summary>
/// Generic entry points for video I/O, and the one place the four independent video pipeline stages
/// are joined up when a caller wants that convenience. The counterpart of <see cref="FormatIO"/> for
/// containers.
/// </summary>
/// <remarks>
/// Every method here dispatches through static interface members on the type parameters, so the
/// joining costs nothing at run time and there is no reflection anywhere in it. The joins live here
/// rather than inside either interface precisely so that neither side has to know the other exists.
/// </remarks>
public static class VideoIO {

  // --- Demux ---

  public static TContainer Read<TContainer>(ReadOnlySpan<byte> data) where TContainer : IVideoContainerReader<TContainer>
    => TContainer.FromSpan(data);

  public static TContainer Read<TContainer>(byte[] data) where TContainer : IVideoContainerReader<TContainer> {
    ArgumentNullException.ThrowIfNull(data);

    return TContainer.FromBytes(data);
  }

  public static TContainer Read<TContainer>(FileInfo file) where TContainer : IVideoContainerReader<TContainer> {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Video file not found.", file.FullName);

    return TContainer.FromFile(file);
  }

  public static TContainer Read<TContainer>(Stream stream) where TContainer : IVideoContainerReader<TContainer> {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.CanSeek) {
      var data = new byte[stream.Length - stream.Position];
      stream.ReadExactly(data);
      return TContainer.FromSpan(data);
    }

    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return TContainer.FromSpan(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
  }

  /// <summary>The first stream of the container that carries pictures, or <c>null</c> when it has none.</summary>
  public static MediaStreamInfo? FirstVideoStream<TContainer>(TContainer container) where TContainer : IVideoContainerReader<TContainer> {
    foreach (var stream in TContainer.Streams(container))
      if (stream.Kind == MediaStreamKind.Video)
        return stream;

    return null;
  }

  // --- Mux ---

  /// <summary>Begins a writer for a container without involving a codec.</summary>
  public static TWriter CreateWriter<TWriter>(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata? metadata = null)
    where TWriter : IVideoContainerWriter<TWriter> {
    ArgumentNullException.ThrowIfNull(streams);

    return TWriter.Create(streams, metadata ?? VideoMetadata.Empty);
  }

  /// <summary>Writes coded packets into a container and returns the finished file.</summary>
  /// <remarks>
  /// No decoder or encoder is constructed. This is the packet-level remux path: stream descriptions
  /// and coded bytes go from one container contract to another unchanged unless the destination
  /// container itself has a representation rule it must enforce.
  /// </remarks>
  public static byte[] Mux<TWriter>(
    IReadOnlyList<MediaStreamInfo> streams,
    IEnumerable<CodedPacket> packets,
    VideoMetadata? metadata = null)
    where TWriter : IVideoContainerWriter<TWriter> {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(packets);

    var writer = TWriter.Create(streams, metadata ?? VideoMetadata.Empty);
    foreach (var packet in packets) {
      if (!packet.CodecPrivateData.IsEmpty && !TWriter.SupportsPacketCodecPrivateData)
        throw new NotSupportedException($"{typeof(TWriter).Name} cannot preserve codec side data on stream {packet.StreamIndex}; transcode instead.");
      writer.WritePacket(packet);
    }

    return writer.Finish();
  }

  /// <summary>Writes coded packets into a container file without constructing a codec.</summary>
  public static void Mux<TWriter>(
    FileInfo file,
    IReadOnlyList<MediaStreamInfo> streams,
    IEnumerable<CodedPacket> packets,
    VideoMetadata? metadata = null)
    where TWriter : IVideoContainerWriter<TWriter> {
    ArgumentNullException.ThrowIfNull(file);

    WriteFiles(file, MuxFiles<TWriter>(file.Name, streams, packets, metadata));
  }

  /// <summary>
  /// Writes coded packets into a container and returns it as the files it is stored as on disk —
  /// one for nearly every container, a manifest and its segments for a streaming one.
  /// </summary>
  public static IReadOnlyList<ContainerFile> MuxFiles<TWriter>(
    string fileName,
    IReadOnlyList<MediaStreamInfo> streams,
    IEnumerable<CodedPacket> packets,
    VideoMetadata? metadata = null)
    where TWriter : IVideoContainerWriter<TWriter> {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(packets);

    var writer = TWriter.Create(streams, metadata ?? VideoMetadata.Empty);
    foreach (var packet in packets) {
      if (!packet.CodecPrivateData.IsEmpty && !TWriter.SupportsPacketCodecPrivateData)
        throw new NotSupportedException($"{typeof(TWriter).Name} cannot preserve codec side data on stream {packet.StreamIndex}; transcode instead.");
      writer.WritePacket(packet);
    }

    return writer.FinishFiles(fileName);
  }

  /// <summary>
  /// Stores the files of a container: the first as <paramref name="file"/>, the others beside it
  /// under their relative names.
  /// </summary>
  /// <returns>Every file written, the first one first.</returns>
  public static IReadOnlyList<FileInfo> WriteFiles(FileInfo file, IReadOnlyList<ContainerFile> files) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(files);
    if (files.Count == 0)
      throw new ArgumentException("A container is at least one file.", nameof(files));

    var folder = file.Directory ?? new DirectoryInfo(Directory.GetCurrentDirectory());
    var root = Path.GetFullPath(folder.FullName);
    var written = new List<FileInfo>(files.Count);
    for (var i = 0; i < files.Count; ++i) {
      var target = i == 0 ? file.FullName : Path.GetFullPath(Path.Combine(root, files[i].Name));

      // A companion's name comes from the writer, but it still must not climb out of the folder the
      // caller chose: a relative name is a name beside the first file, never one above it.
      if (i != 0 && !target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        throw new InvalidDataException($"Companion file '{files[i].Name}' would be written outside '{root}'.");

      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.WriteAllBytes(target, files[i].Data);
      written.Add(new(target));
    }

    return written;
  }

  // --- Demux + decode ---

  /// <summary>
  /// Walks the pictures of one stream, decoding each packet as it is reached and no sooner.
  /// </summary>
  /// <remarks>
  /// The decoder is built inside the walk rather than outside it, for two reasons. Nothing is
  /// decoded and no decoder state is allocated until a caller asks for the first frame — a caller
  /// that wants one frame of an hour pays for one frame. And enumerating a second time starts a
  /// second decoder from the beginning, where a shared one would carry the first walk's state into
  /// the second and hand back frames predicted from the wrong reference.
  /// </remarks>
  public static IEnumerable<DecodedFrame> DecodeStream<TContainer, TDecoder>(TContainer container, MediaStreamInfo stream)
    where TContainer : IVideoContainerReader<TContainer>
    where TDecoder : IVideoCodecDecoder<TDecoder> {
    ArgumentNullException.ThrowIfNull(stream);

    return Decode<TDecoder>(TContainer.ReadPackets(container, stream.Index), stream);
  }

  /// <summary>Walks the pictures a sequence of packets decodes to, one packet at a time.</summary>
  public static IEnumerable<DecodedFrame> Decode<TDecoder>(IEnumerable<CodedPacket> packets, MediaStreamInfo stream)
    where TDecoder : IVideoCodecDecoder<TDecoder>
    => Decode(packets, stream, static info => TDecoder.Create(info));

  /// <summary>
  /// Walks the pictures a sequence of packets decodes to, with the codec chosen by the caller.
  /// </summary>
  /// <remarks>
  /// The overload a registry uses: which codec a stream needs is known only once the stream has been
  /// read, so the decoder arrives as a factory rather than as a type parameter. The factory itself
  /// still comes from generated, statically dispatched code — there is no reflection on this path
  /// either.
  /// </remarks>
  public static IEnumerable<DecodedFrame> Decode(
    IEnumerable<CodedPacket> packets, MediaStreamInfo stream, Func<MediaStreamInfo, IVideoFrameDecoder> decoderFactory) {
    ArgumentNullException.ThrowIfNull(packets);
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(decoderFactory);

    return _Decode(packets, stream, decoderFactory);

    static IEnumerable<DecodedFrame> _Decode(
      IEnumerable<CodedPacket> packets, MediaStreamInfo stream, Func<MediaStreamInfo, IVideoFrameDecoder> decoderFactory) {
      var decoder = decoderFactory(stream);
      var lastTimestamp = (long?)null;

      foreach (var packet in packets) {
        if (!decoder.TryDecode(packet, out var picture))
          continue;

        lastTimestamp = packet.PresentationTimestamp;
        yield return new(picture, stream.Index, packet.PresentationTimestamp, packet.IsKeyFrame);
      }

      // Whatever the codec was still holding when the packets ran out. Those frames have no packet
      // of their own to take a timestamp from, so they carry the last one that was seen.
      foreach (var picture in decoder.Flush())
        yield return new(picture, stream.Index, lastTimestamp);
    }
  }
}
