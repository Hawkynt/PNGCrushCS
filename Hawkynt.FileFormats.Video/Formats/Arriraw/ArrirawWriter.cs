using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Arriraw;

/// <summary>Writes legacy version-3 ARRIRAW frame files: packed <c>.ari</c> or direct-HDE <c>.arx</c>, one frame a file.</summary>
/// <remarks>
/// A packet that still carries the non-image bytes its reader kept (the original 4096-byte header and any
/// look curve) is put back into exactly that frame, so a demux and remux reproduces the camera file byte
/// for byte. A packet without them gets a new RDD 30 header that states only the stored geometry and the
/// image interval; unset metadata keeps its all-one bits. A clip of several frames is a numbered frame
/// sequence, which <see cref="FinishFiles"/> writes; <see cref="Finish"/> holds one frame.
/// No independent reader of ARI or ARX files runs in CI. dcraw 9.28 has read the packed frames this
/// writer produces; the ARRI Reference Tool has not been run.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class ArrirawWriter : IVideoContainerWriter<ArrirawWriter> {
  private const int _HEADER_SIZE = 4096;

  private readonly MediaStreamInfo _stream;
  private readonly bool _hde;
  private readonly List<byte[]> _frames = [];

  private ArrirawWriter(MediaStreamInfo stream, bool hde) {
    this._stream = stream;
    this._hde = hde;
  }

  /// <summary>Legacy frame file extension.</summary>
  public static string PrimaryExtension => ArrirawContainer.PrimaryExtension;
  /// <summary>Supported file extensions.</summary>
  public static string[] FileExtensions => ArrirawContainer.FileExtensions;

  /// <summary>Begins a frame sequence for one 12-bit AR12 / ARRIRAW or AH12 / ARRIRAW HDE stream.</summary>
  public static ArrirawWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Kind != MediaStreamKind.Video || streams[0].Index != 0)
      throw new NotSupportedException("An ARRIRAW frame file holds exactly one picture stream.");
    var stream = streams[0];
    var tag = stream.Codec.ToString().ToUpperInvariant();
    var hde = tag == "AH12" && string.Equals(stream.CodecId, "ARRIRAW HDE", StringComparison.OrdinalIgnoreCase);
    var packed = tag is "AR12" or "ARRI" && string.Equals(stream.CodecId, "ARRIRAW", StringComparison.OrdinalIgnoreCase);
    if ((!hde && !packed) || stream.BitsPerPixel != 12)
      throw new NotSupportedException("Legacy ARRIRAW frames carry 12-bit AR12 / ARRIRAW packing or AH12 / ARRIRAW HDE; "
        + "13-bit and reverse-packed essence exist only in MXF.");
    var samples = (long)stream.Width * stream.Height;
    if (stream.Width <= 0 || stream.Height <= 0 || samples > Array.MaxLength / 2 || (hde ? (stream.Width | stream.Height) & 1 : samples & 7) != 0)
      throw new InvalidDataException("ARRIRAW frames need positive dimensions: whole 32-bit words when packed, even sides for HDE.");
    return new(stream, hde);
  }

  /// <summary>Places one frame.</summary>
  public void WritePacket(CodedPacket packet) {
    if (packet.StreamIndex != 0)
      throw new ArgumentException("ARRIRAW frame files carry only stream 0.", nameof(packet));
    var image = packet.Data.Span;
    var kept = packet.ContainerPrivateData.Span;
    var bytes = kept.IsEmpty ? ArrirawFrame.Compose(this._stream.Width, this._stream.Height, image, this._hde) : _Restore(kept, image);
    var frame = ArrirawFrame.Parse(bytes);
    if (frame.IsHde != this._hde || frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("ARRIRAW frame does not match the stream's coding mode or geometry.");
    this._frames.Add(bytes);
  }

  /// <summary>Returns the single frame file.</summary>
  public byte[] Finish() => this._frames.Count switch {
    0 => throw new InvalidOperationException("No ARRIRAW frame was written."),
    1 => this._frames[0],
    _ => throw new NotSupportedException("ARRIRAW stores one frame a file; write a clip with FinishFiles and a numbered file name."),
  };

  /// <summary>Returns the frame files, numbered on from the digits that end <paramref name="fileName"/>'s stem.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    if (this._frames.Count <= 1)
      return [new(fileName, this.Finish())];

    var extension = Path.GetExtension(fileName);
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var start = stem.Length;
    while (start > 0 && char.IsAsciiDigit(stem[start - 1]))
      --start;
    if (start == stem.Length || !ulong.TryParse(stem.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out var first))
      throw new ArgumentException("A clip of ARRIRAW frames needs a file name ending in a frame number, such as A001C001.0000000.ari.", nameof(fileName));
    var digits = stem.Length - start;
    var last = first + (ulong)(this._frames.Count - 1);
    if (last.ToString(CultureInfo.InvariantCulture).Length > digits)
      throw new ArgumentException("The frame numbers of this clip do not fit the digits of the file name.", nameof(fileName));

    var files = new ContainerFile[this._frames.Count];
    for (var i = 0; i < files.Length; ++i)
      files[i] = new(stem[..start] + (first + (ulong)i).ToString(new string('0', digits), CultureInfo.InvariantCulture) + extension, this._frames[i]);
    return files;
  }

  /// <summary>Puts the image back between the header and the trailing bytes its reader kept.</summary>
  private static byte[] _Restore(ReadOnlySpan<byte> kept, ReadOnlySpan<byte> image) {
    if (kept.Length < _HEADER_SIZE)
      throw new InvalidDataException("Kept ARRIRAW frame bytes are shorter than the 4096-byte header.");
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(kept[68..]);
    var size = BinaryPrimitives.ReadUInt32LittleEndian(kept[72..]);
    if (offset < _HEADER_SIZE || offset > kept.Length)
      throw new InvalidDataException("Kept ARRIRAW header places its image outside the kept bytes.");
    var trailing = kept[(int)offset..];
    // A different payload size moves whatever follows the image; only a frame ending in its image can absorb it.
    if (size != image.Length && !trailing.IsEmpty)
      throw new NotSupportedException("A re-encoded ARRIRAW image of another size cannot keep a look curve stored after it.");
    var bytes = new byte[checked(kept.Length + image.Length)];
    kept[..(int)offset].CopyTo(bytes);
    image.CopyTo(bytes.AsSpan((int)offset));
    trailing.CopyTo(bytes.AsSpan((int)offset + image.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(72), (uint)image.Length);
    return bytes;
  }
}
