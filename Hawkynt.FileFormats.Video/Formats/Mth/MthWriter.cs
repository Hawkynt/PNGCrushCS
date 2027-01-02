using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Thp;

namespace FileFormat.Mth;

/// <summary>Writes MTH films from THP pictures, a whole number of them a second and without sound.</summary>
/// <remarks>Both real films come out byte for byte as they went in. No independent program reads MTH files, FFmpeg included.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MthWriter : IVideoContainerWriter<MthWriter> {

  private readonly MediaStreamInfo _video;
  private readonly uint _rate;
  private readonly List<ReadOnlyMemory<byte>> _pictures = [];
  private bool _finished;

  private MthWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || !ThpVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("MTH holds one stream of THP pictures and no sound.");
    this._video = streams[0];
    if (this._video.Width is < 1 or > ushort.MaxValue || this._video.Height is < 1 or > ushort.MaxValue)
      throw new NotSupportedException($"MTH cannot state a picture of {this._video.Width}x{this._video.Height}.");
    var rate = ThpBytes.RateOf(this._video);
    if (rate.Numerator % rate.Denominator != 0 || rate.Numerator / rate.Denominator > 1000)
      throw new NotSupportedException($"MTH states whole pictures a second, not {rate}.");
    this._rate = (uint)(rate.Numerator / rate.Denominator);
  }

  public static string PrimaryExtension => ".mth";
  public static string[] FileExtensions => [".mth"];

  public static MthWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MTH writer has already been finished.");
    if (packet.StreamIndex != this._video.Index)
      throw new InvalidDataException($"The film has no stream {packet.StreamIndex}.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("MTH has no empty pictures.");
    this._pictures.Add(packet.Data);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MTH writer has already been finished.");
    if (this._pictures.Count == 0)
      throw new InvalidDataException("An MTH film needs at least one picture.");
    this._finished = true;

    var sizes = this._pictures.Select(static p => ThpBytes.Align32(checked(p.Length + 4))).ToArray();
    var total = MthContainer.HeaderSize + sizes.Sum(static s => (long)s);
    if (total > Array.MaxLength)
      throw new NotSupportedException("The MTH film would be larger than two gigabytes.");

    var file = new byte[total];
    "MTHP"u8.CopyTo(file);
    ReadOnlySpan<uint> header = [
      MthContainer.Version, 2, (uint)sizes.Max(), (uint)this._video.Width, (uint)this._video.Height, this._rate,
      (uint)sizes.Length, MthContainer.HeaderSize, 0, (uint)sizes[0],
    ];
    for (var i = 0; i < header.Length; ++i)
      ThpBytes.Write32(file, 4 + 4 * i, header[i], false);

    var at = MthContainer.HeaderSize;
    for (var i = 0; i < sizes.Length; ++i) {
      ThpBytes.Write32(file, at, (uint)sizes[(i + 1) % sizes.Length], false);
      this._pictures[i].Span.CopyTo(file.AsSpan(at + 4));
      at += sizes[i];
    }
    return file;
  }
}
