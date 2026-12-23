using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Codecs;

namespace FileFormat.Defcon5;

/// <summary>Writes Defcon 5 VID from coded pictures and, for packet copies, the original opaque audio.</summary>
/// <remarks>
/// A stream carrying the original header (container private data) is rebuilt around that header. A
/// freshly encoded stream gets a header whose per-record palette range is the whole palette, which
/// reads the same whether the header's initial palette is taken as 256 entries (NihAV Game Tool) or
/// as the update range (MultimediaWiki). Records always store the header's range: entries a packet
/// does not update are repeated from the running palette.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class Defcon5Writer : IVideoContainerWriter<Defcon5Writer> {

  private readonly byte[] _prefix;
  private readonly Defcon5Container.Prefix _layout;
  private readonly byte[] _palette;
  private readonly List<byte[]> _records = [];
  private byte[]? _pendingAudio;
  private long _totalLength;
  private bool _finished;

  private Defcon5Writer(byte[] prefix, byte[] palette) {
    this._prefix = prefix;
    this._layout = Defcon5Container.ReadPrefix(prefix);
    this._palette = palette;
    this._totalLength = prefix.Length;
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  public static Defcon5Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || !Defcon5VideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("Defcon 5 VID only accepts its coded video and optional original audio stream.");

    if (!metadata.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID does not carry independent descriptive metadata.");

    var video = streams[0];
    if (video.Language != null || video.Name != null || video.Handler.Value != 0 || video.BitsPerPixel is not (0 or 8)
        || video.SampleRate != 0 || video.Channels != 0 || video.BitsPerSample != 0)
      throw new NotSupportedException("Defcon 5 VID requires plain indexed eight-bit video.");
    if (video.Width is <= 0 or > 255 * 8 || video.Height is <= 0 or > 255 * 8 || video.Width % 8 != 0 || video.Height % 8 != 0)
      throw new NotSupportedException("Defcon 5 VID stores width and height as multiples of eight below 2048.");

    var codec = video.CodecPrivateData.Span;
    Defcon5VideoDecoder.ReadSquareSizes(codec);
    byte[] prefix;
    if (video.ContainerPrivateData.IsEmpty) {
      prefix = new byte[Defcon5Container.FixedHeaderSize + codec.Length];
      // The frame count is provisional until Finish.
      BinaryPrimitives.WriteUInt16LittleEndian(prefix, 1);
      BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(2), (ushort)(video.Width / 8));
      BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(4), (ushort)(video.Height / 8));
      BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(14), 256);
      codec.CopyTo(prefix.AsSpan(Defcon5Container.FixedHeaderSize));
    } else {
      prefix = video.ContainerPrivateData.ToArray();
      var original = Defcon5Container.ReadPrefix(prefix);
      if (original.Length != prefix.Length || original.Width != video.Width || original.Height != video.Height
          || !codec.SequenceEqual(prefix.AsSpan(Defcon5Container.FixedHeaderSize)))
        throw new InvalidDataException("Defcon 5 VID stream geometry or original header does not agree.");
    }

    var layout = Defcon5Container.ReadPrefix(prefix);
    if (streams.Count != (layout.AudioBytes == 0 ? 1 : 2))
      throw new NotSupportedException("Defcon 5 VID audio presence must agree with the original header.");
    if (layout.AudioBytes != 0) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.CodecId != "defcon5-audio"
          || audio.Codec.Value != 0 || audio.Channels != 2 || audio.SampleRate != 0 || audio.BitsPerSample != 0
          || audio.Width != 0 || audio.Height != 0 || audio.BitsPerPixel != 0 || !audio.CodecPrivateData.IsEmpty
          || !audio.ContainerPrivateData.IsEmpty || audio.DeclaredFrameCount != null || audio.TimeBase.IsKnown
          || audio.FrameRate.IsKnown || audio.Language != null || audio.Name != null || audio.Handler.Value != 0)
        throw new NotSupportedException("Defcon 5 VID requires its original opaque stereo audio packets.");
    }

    return new(prefix, codec[..Defcon5Container.PaletteSize].ToArray());
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID accepts only unsplit packets without private metadata.");

    if (packet.StreamIndex == 1) {
      if (this._layout.AudioBytes == 0 || packet.Data.Length != this._layout.AudioBytes || this._pendingAudio != null)
        throw new InvalidDataException("Defcon 5 VID requires exactly one fixed-size audio packet per frame.");
      this._pendingAudio = packet.Data.ToArray();
      return;
    }

    if (packet.StreamIndex != 0)
      throw new NotSupportedException("Defcon 5 VID cannot represent the additional packet stream.");
    if (this._layout.AudioBytes != 0 && this._pendingAudio == null)
      throw new InvalidDataException("Defcon 5 VID video packet is missing its preceding audio packet.");

    var data = packet.Data.Span;
    var paletteLength = Defcon5Picture.ReadPaletteLength(data);
    var picture = data[paletteLength..];
    if (picture.IsEmpty || picture.Length > ushort.MaxValue || this._records.Count == ushort.MaxValue)
      throw new InvalidDataException("Defcon 5 VID pictures must be nonempty and fit the 16-bit frame table.");

    var start = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var layout = this._layout;
    if (count != 0 && (start < layout.UpdateStart || start + count > layout.UpdateStart + layout.UpdateCount))
      throw new InvalidDataException("Defcon 5 VID cannot store palette entries outside the header's update range.");
    foreach (var component in data[4..paletteLength])
      if (component > 63)
        throw new InvalidDataException("Defcon 5 VID palette contains a component outside VGA's six-bit range.");

    var recordLength = (long)layout.UpdateBytes + layout.AudioBytes + picture.Length;
    var newLength = this._totalLength + 2 + recordLength;
    if (newLength > Array.MaxLength)
      throw new InvalidDataException("Defcon 5 VID output is too large for a managed byte array.");

    data[4..paletteLength].CopyTo(this._palette.AsSpan(start * 3));
    var record = new byte[(int)recordLength];
    this._palette.AsSpan(layout.UpdateStart * 3, layout.UpdateBytes).CopyTo(record);
    this._pendingAudio?.CopyTo(record, layout.UpdateBytes);
    picture.CopyTo(record.AsSpan(layout.UpdateBytes + layout.AudioBytes));
    this._records.Add(record);
    this._pendingAudio = null;
    this._totalLength = newLength;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (this._records.Count == 0 || this._pendingAudio != null)
      throw new InvalidDataException("Defcon 5 VID requires complete frames with no orphan audio packet.");

    var output = new byte[(int)this._totalLength];
    this._prefix.CopyTo(output, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)this._records.Count);
    var tablePosition = this._prefix.Length;
    var recordPosition = tablePosition + this._records.Count * 2;
    var header = this._layout.UpdateBytes + this._layout.AudioBytes;
    foreach (var record in this._records) {
      BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(tablePosition), (ushort)(record.Length - header));
      tablePosition += 2;
      record.CopyTo(output, recordPosition);
      recordPosition += record.Length;
    }

    this._finished = true;
    return output;
  }
}
