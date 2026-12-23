using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.FlicVideo;

namespace FileFormat.Stargunner;

/// <summary>Writes an Autodesk FLC animation in the Stargunner PGBP envelope.</summary>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class StargunnerWriter : IVideoContainerWriter<StargunnerWriter> {

  private readonly FliWriter _writer;

  private StargunnerWriter(FliWriter writer) => this._writer = writer;

  /// <summary>The original game uses the FLC extension for animations.</summary>
  public static string PrimaryExtension => StargunnerContainer.PrimaryExtension;

  /// <summary>Recognised filename extensions.</summary>
  public static string[] FileExtensions => StargunnerContainer.FileExtensions;

  /// <summary>Starts an indexed or RGB555 animation from coded FLIC packets.</summary>
  public static StargunnerWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(FliWriter.CreateAutodesk(streams, metadata));

  /// <summary>Wraps a complete Autodesk AF12 file and preserves its inner bytes.</summary>
  public static byte[] PackFlic(ReadOnlySpan<byte> flic) => StargunnerPacking.Pack(flic);

  /// <summary>Appends one coded picture.</summary>
  public void WritePacket(CodedPacket packet) => this._writer.WritePacket(packet);

  /// <summary>Builds and compresses the FLC animation.</summary>
  public byte[] Finish() => PackFlic(this._writer.Finish());
}
