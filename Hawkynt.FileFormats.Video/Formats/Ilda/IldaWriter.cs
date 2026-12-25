using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Ilda;

/// <summary>Writes native ILDA sections and assembles raster-encoded frames into an IDTF file.</summary>
public sealed class IldaWriter : IVideoContainerWriter<IldaWriter> {

  private sealed record Projector(byte Number, byte? RasterFormat, List<int>? RasterFrames);

  private readonly Dictionary<int, Projector> _projectors = new();
  private readonly MemoryStream _output = new();
  private bool _finished;

  private IldaWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count > 256)
      throw new NotSupportedException("ILDA supports at most 256 projectors.");
    var used = new HashSet<byte>();
    foreach (var stream in streams) {
      if (stream.Kind != MediaStreamKind.Video || !stream.Codec.EqualsIgnoringCase(IldaSection.Tag))
        throw new NotSupportedException($"ILDA writes native point lists only, not stream {stream.Index} ({stream.Codec}).");
      if (stream.ContainerPrivateData.Length > 1 || stream.Index is < 0 or > 255)
        throw new NotSupportedException("ILDA requires a single projector byte and stream index between 0 and 255.");

      var projector = stream.ContainerPrivateData.IsEmpty ? (byte)stream.Index : stream.ContainerPrivateData.Span[0];
      var format = IldaSection.RasterFormat(stream.CodecId);
      if (!used.Add(projector) || !this._projectors.TryAdd(stream.Index, new(projector, format, format.HasValue ? [] : null)))
        throw new InvalidDataException("ILDA projector and stream identities must be unique.");
    }
  }

  public static string PrimaryExtension => ".ild";
  public static string[] FileExtensions => [".ild"];

  public static IldaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The ILDA writer has already been finished.");
    var section = IldaSection.ReadPacket(packet.Data.Span);
    if (!this._projectors.TryGetValue(packet.StreamIndex, out var projector) || projector.Number != section.Projector)
      throw new InvalidDataException($"ILDA packet projector {section.Projector} does not match stream {packet.StreamIndex}.");
    if (projector.RasterFrames is { } frames) {
      if (section.Format != projector.RasterFormat)
        throw new InvalidDataException($"ILDA raster packet format {section.Format} does not match stream {packet.StreamIndex}.");
      if (frames.Count >= ushort.MaxValue)
        throw new InvalidDataException("An ILDA sequence can contain at most 65535 frames per projector.");
      if (frames.Count == 0 && !section.IsTrueColor) {
        var colors = IldaVideoDecoder.DefaultColors;
        Span<byte> header = stackalloc byte[IldaSection.HeaderSize];
        IldaSection.WriteHeader(header, 2, (ushort)(colors.Length / 3), 0, 0, projector.Number);
        this._output.Write(header);
        this._output.Write(colors);
      }
      frames.Add(checked((int)this._output.Position));
    }
    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The ILDA writer has already been finished.");
    this._finished = true;
    Span<byte> header = stackalloc byte[IldaSection.HeaderSize];
    IldaSection.WriteHeader(header, 0, 0, 0, 0, 0);
    this._output.Write(header);
    var result = this._output.ToArray();
    foreach (var projector in this._projectors.Values)
      if (projector.RasterFrames is { } frames)
        for (var i = 0; i < frames.Count; ++i) {
          var fields = result.AsSpan(frames[i] + 26);
          BinaryPrimitives.WriteUInt16BigEndian(fields, (ushort)i);
          BinaryPrimitives.WriteUInt16BigEndian(fields[2..], (ushort)frames.Count);
        }
    return result;
  }
}
