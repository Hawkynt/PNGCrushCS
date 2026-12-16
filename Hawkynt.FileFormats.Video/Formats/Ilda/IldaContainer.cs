using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Ilda;

/// <summary>Demultiplexes ILDA image data transfer sections without discarding vector data.</summary>
[FormatMimeType("application/x-ilda")]
public sealed class IldaContainer : IVideoContainerReader<IldaContainer> {

  private readonly ReadOnlyMemory<byte> _data;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly Dictionary<byte, int> _projectors;

  private IldaContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    this._projectors = new();
    var totals = new List<ushort>();
    var frameSeen = new List<bool>();
    if (data.IsEmpty)
      throw new InvalidDataException("An ILDA file must contain at least one section header.");
    var at = 0;
    // Real ShowNET files may end exactly at the last complete section without an EOF header.
    while (at < data.Length) {
      var section = IldaSection.Read(data.Span[at..]);
      at += section.Length;
      if (section.IsTerminal) {
        if (at != data.Length)
          throw new InvalidDataException("ILDA has trailing bytes after its end marker.");
        break;
      }
      if (!this._projectors.TryGetValue(section.Projector, out var index)) {
        index = this._projectors.Count;
        this._projectors.Add(section.Projector, index);
        totals.Add(0);
        frameSeen.Add(false);
      }
      if (!section.IsPalette && !frameSeen[index]) {
        totals[index] = section.Total;
        frameSeen[index] = true;
      }
    }

    var streams = new MediaStreamInfo[this._projectors.Count];
    foreach (var (projector, index) in this._projectors)
      streams[index] = new() {
        Index = index,
        Kind = MediaStreamKind.Video,
        Codec = IldaSection.Tag,
        Width = 1024,
        Height = 1024,
        FrameRate = new Rational(10, 1),
        TimeBase = new Rational(1, 10),
        DeclaredFrameCount = totals[index] == 0 ? null : totals[index],
        ContainerPrivateData = new byte[] { projector },
        Name = $"Projector {projector}",
      };
    this._streams = streams;
  }

  public static string PrimaryExtension => ".ild";
  public static string[] FileExtensions => [".ild"];
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 4 && header[..4].SequenceEqual("ILDA"u8) ? true : null;

  public static IldaContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static IldaContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IldaContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(IldaContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(IldaContainer container) {
    var data = container._data;
    var hasPalette = new bool[container._streams.Count];
    for (var at = 0; at < data.Length;) {
      var section = IldaSection.Read(data.Span[at..]);
      if (section.IsTerminal)
        yield break;
      var index = container._projectors[section.Projector];
      // A restart must restore palette state for subsequent indexed frames, even after true color.
      var independent = section.IsPalette || !hasPalette[index];
      if (section.IsPalette)
        hasPalette[index] = true;
      yield return new(index, data.Slice(at, section.Length), section.Number, section.Number,
        Duration: section.IsPalette ? 0 : 1, IsKeyFrame: independent);
      at += section.Length;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(IldaContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(IldaContainer container)
    => new() { Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec, Name: s.Name)).ToArray() };
}
