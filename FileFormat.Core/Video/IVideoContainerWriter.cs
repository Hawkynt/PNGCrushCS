using System.Collections.Generic;

namespace FileFormat.Core;

/// <summary>
/// Assembles coded packets into a container. The fourth of the four things a video pipeline is made
/// of: mux.
/// </summary>
/// <remarks>
/// A muxer takes packets and never makes them. It is handed the stream descriptions up front —
/// either the ones a demuxer read out of another file or the ones an encoder produced — and from
/// then on it only places bytes and keeps the index straight.
/// <para/>
/// That is what makes the four-part split worth having: with a demuxer on one end and a muxer on the
/// other, remuxing a film into another container is those two and no codec in between, and the
/// picture that comes out the far side is bit for bit the one that went in. Put decoding in the
/// container reader and that is impossible — everything becomes a re-encode.
/// </remarks>
public interface IVideoContainerWriter<TSelf> : IVideoFormatMetadata<TSelf> where TSelf : IVideoContainerWriter<TSelf> {

  /// <summary>
  /// Begins a container holding the given streams, described as a demuxer or an encoder describes
  /// them, and carrying the given metadata as far as this container can hold it.
  /// </summary>
  static abstract TSelf Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata);

  /// <summary>Whether this writer can preserve nonempty packet-local codec side data.</summary>
  static virtual bool SupportsPacketCodecPrivateData => false;

  /// <summary>Places one packet. Its <see cref="CodedPacket.StreamIndex"/> selects the stream.</summary>
  void WritePacket(CodedPacket packet);

  /// <summary>Closes the container — indices, sizes, header counts — and returns the finished file.</summary>
  byte[] Finish();

  /// <summary>
  /// Closes the container as the set of files it is stored as on disk, the first being the one
  /// named <paramref name="fileName"/>.
  /// </summary>
  /// <remarks>
  /// One file for nearly every container, and then it is exactly <see cref="Finish"/>. A streaming
  /// manifest is the exception: an HLS playlist or a DASH MPD is a text file naming segment files
  /// beside it, and the honest form of it on disk is the manifest plus those segments. Every other
  /// name is relative to the folder the first file is written to.
  /// </remarks>
  /// <param name="fileName">The name the first file will be stored under, without a folder.</param>
  IReadOnlyList<ContainerFile> FinishFiles(string fileName) => [new(fileName, this.Finish())];
}

/// <summary>One file of a container that is stored as several.</summary>
/// <param name="Name">The file's name, relative to the folder the container is written to.</param>
/// <param name="Data">Its bytes.</param>
public sealed record ContainerFile(string Name, byte[] Data);
