using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ilda;

/// <summary>Copies native ILDA point and palette sections into a new IDTF file.</summary>
// No VerifiedBy claim: Librempeg with ILDA support has not yet read this writer's output.
public sealed class IldaWriter : IVideoContainerWriter<IldaWriter> {

  private readonly Dictionary<int, byte> _projectors = new();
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
      if (!used.Add(projector) || !this._projectors.TryAdd(stream.Index, projector))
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
    if (!this._projectors.TryGetValue(packet.StreamIndex, out var projector) || projector != section.Projector)
      throw new InvalidDataException($"ILDA packet projector {section.Projector} does not match stream {packet.StreamIndex}.");
    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The ILDA writer has already been finished.");
    this._finished = true;
    Span<byte> header = stackalloc byte[IldaSection.HeaderSize];
    header.Clear();
    "ILDA"u8.CopyTo(header);
    this._output.Write(header);
    return this._output.ToArray();
  }
}
