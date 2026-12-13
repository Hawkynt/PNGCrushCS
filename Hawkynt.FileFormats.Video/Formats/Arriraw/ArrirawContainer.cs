using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Arriraw;

/// <summary>Read-only legacy ARRIRAW and direct-HDE frame files.</summary>
/// <remarks>Each frame is one opaque packet. Explicit numbered sequences load later frames on demand.
/// ARX is limited to the structurally verifiable direct-bitstream profile; other wrapping is refused.</remarks>
public sealed class ArrirawContainer : IVideoContainerReader<ArrirawContainer> {
  private readonly string[]? _files;

  private ArrirawContainer(ArrirawFrame first, string[]? files = null) {
    this.FirstFrame = first;
    this._files = files;
  }

  /// <summary>Metadata and image data of the first frame.</summary>
  public ArrirawFrame FirstFrame { get; }

  /// <summary>Legacy frame file extension.</summary>
  public static string PrimaryExtension => ".ari";
  /// <summary>Supported file extensions.</summary>
  public static string[] FileExtensions => [".ari", ".arx"];

  /// <summary>Check the legacy ARRI or CDXA magic and byte-order marker.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => ArrirawFrame.Matches(header) ? true : null;

  /// <summary>Open a single frame from a copied span.</summary>
  public static ArrirawContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Open a single frame without copying its input array.</summary>
  public static ArrirawContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(ArrirawFrame.Parse(data));
  }

  /// <summary>Open a single frame file.</summary>
  public static ArrirawContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Open the contiguous sequence sharing the selected frame's prefix and numeric suffix width.</summary>
  /// <remarks>Frames are sorted numerically. Gaps are rejected; later frames are checked when read.</remarks>
  public static ArrirawContainer FromSequence(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ARRIRAW frame not found.", file.FullName);
    var extension = file.Extension;
    if (!extension.Equals(".ari", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".arx", StringComparison.OrdinalIgnoreCase))
      throw new NotSupportedException("Only .ari and .arx numbered frame sequences are supported.");
    var stem = Path.GetFileNameWithoutExtension(file.Name);
    var start = stem.Length;
    while (start > 0 && char.IsAsciiDigit(stem[start - 1]))
      --start;
    if (start == stem.Length || !ulong.TryParse(stem.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out _))
      throw new ArgumentException("ARRIRAW sequence requires a numeric filename suffix.", nameof(file));

    var prefix = stem[..start];
    var frames = new List<(ulong Number, string Path)>();
    foreach (var path in Directory.EnumerateFiles(file.DirectoryName!)) {
      if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
        continue;
      var name = Path.GetFileNameWithoutExtension(path);
      if (name.Length != stem.Length || !name.StartsWith(prefix, StringComparison.Ordinal))
        continue;
      if (ulong.TryParse(name.AsSpan(start), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        frames.Add((number, path));
    }

    frames.Sort(static (a, b) => a.Number.CompareTo(b.Number));
    if (frames.Count == 0)
      throw new InvalidDataException("ARRIRAW sequence is empty.");
    for (var i = 1; i < frames.Count; ++i)
      if (frames[i].Number - frames[i - 1].Number != 1)
        throw new InvalidDataException("ARRIRAW sequence has a missing or duplicate frame number.");

    var files = frames.Select(static f => f.Path).ToArray();
    var first = ArrirawFrame.Parse(File.ReadAllBytes(files[0]));
    if (first.IsHde != extension.Equals(".arx", StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException("ARRIRAW sequence extension does not match the first frame's coding mode.");
    return new(first, files);
  }

  /// <summary>Enumerate individual frames and their metadata in sequence order.</summary>
  public IEnumerable<ArrirawFrame> ReadFrames() {
    yield return this.FirstFrame;
    if (this._files is null)
      yield break;
    for (var i = 1; i < this._files.Length; ++i) {
      var frame = ArrirawFrame.Parse(File.ReadAllBytes(this._files[i]));
      if (frame.IsHde != this.FirstFrame.IsHde || frame.Width != this.FirstFrame.Width || frame.Height != this.FirstFrame.Height ||
          frame.ProjectFramesPerSecondMilli != this.FirstFrame.ProjectFramesPerSecondMilli)
        throw new InvalidDataException($"ARRIRAW sequence frame {this._files[i]} changes coding mode, geometry or project rate.");
      yield return frame;
    }
  }

  /// <summary>Describe the single ARRIRAW picture stream.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(ArrirawContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var frame = container.FirstFrame;
    var rate = frame.ProjectFramesPerSecondMilli.GetValueOrDefault();
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters(frame.IsHde ? "AH12" : "AR12"),
      CodecId = frame.IsHde ? "ARRIRAW HDE" : "ARRIRAW",
      Width = frame.Width,
      Height = frame.Height,
      BitsPerPixel = 12,
      FrameRate = rate == 0 ? Rational.Unknown : new(rate, 1000),
      TimeBase = rate == 0 ? Rational.Unknown : new(1000, rate),
      DeclaredFrameCount = container._files?.Length ?? 1,
    }];
  }

  /// <summary>Enumerate independently coded pictures without unpacking their photosites.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ArrirawContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    long index = 0;
    foreach (var frame in container.ReadFrames()) {
      yield return new(StreamIndex: 0, Data: frame.ImageData,
        PresentationTimestamp: index, DecodeTimestamp: index, Duration: 1,
        IsKeyFrame: true, ContainerPrivateData: frame.ContainerBytes);
      ++index;
    }
  }

  /// <summary>Enumerate packets for the selected stream.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ArrirawContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Describe the picture stream in the common metadata model.</summary>
  public static VideoMetadata Metadata(ArrirawContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return new() { Streams = [new(0, MediaStreamKind.Video, CodecTag.FromCharacters(container.FirstFrame.IsHde ? "AH12" : "AR12"))] };
  }
}
