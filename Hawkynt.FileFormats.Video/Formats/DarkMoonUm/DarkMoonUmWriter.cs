using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DarkMoonUm;

/// <summary>Copies complete Dark Moon UM frame records without changing the pixels or palettes.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DarkMoonUmWriter : IVideoContainerWriter<DarkMoonUmWriter> {

  private readonly List<byte[]> _records = [];
  private bool _finished;

  private DarkMoonUmWriter() { }

  public static string PrimaryExtension => ".um";
  public static string[] FileExtensions => [".um"];

  public static DarkMoonUmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0] is not {
          Index: 0, Kind: MediaStreamKind.Video, Width: DarkMoonUmContainer.Width,
          Height: DarkMoonUmContainer.Height, BitsPerPixel: 8
        } || streams[0].Codec != DarkMoonUmContainer.Tag)
      throw new NotSupportedException("Dark Moon UM accepts only one 256x128 8-bit UM video stream.");
    if (!streams[0].ContainerPrivateData.IsEmpty || !streams[0].CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Dark Moon UM cannot store stream private data.");
    return new();
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Dark Moon UM writer is finished.");
    if (packet.StreamIndex != 0 || !packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("Dark Moon UM accepts only complete frame packets on stream 0.");
    if (packet.Data.Length != DarkMoonUmContainer.RecordBytes)
      throw new InvalidDataException("Dark Moon UM requires a complete raster and palette in every packet.");
    this._records.Add(packet.Data.ToArray());
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Dark Moon UM writer is finished.");
    if (this._records.Count == 0)
      throw new InvalidDataException("Dark Moon UM requires at least one frame.");
    var output = new byte[checked(this._records.Count * DarkMoonUmContainer.RecordBytes)];
    for (var i = 0; i < this._records.Count; ++i)
      this._records[i].CopyTo(output, i * DarkMoonUmContainer.RecordBytes);
    this._finished = true;
    return output;
  }
}
