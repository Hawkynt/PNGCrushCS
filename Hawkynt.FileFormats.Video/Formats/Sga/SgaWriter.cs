using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Sga;

/// <summary>Writes sectorless SGA from already coded chunks, without encoding pictures or sound.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class SgaWriter : IVideoContainerWriter<SgaWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly byte[] _branches;
  private readonly long[] _next;
  private readonly bool[] _seen;
  private readonly MemoryStream _output = new();
  private int _nextStream;
  private bool _finished;

  private SgaWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("SGA requires at least one media stream.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null
        || metadata.EncodedBy != null || metadata.CreationTime != null || metadata.Duration != null
        || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0
        || metadata.Streams.Any(s => s.Language != null || s.Name != null))
      throw new NotSupportedException("SGA has no supported representation for this metadata.");

    var keys = new HashSet<(MediaStreamKind Kind, byte Branch)>();
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i || !(stream.Kind == MediaStreamKind.Video && stream.Codec == SgaContainer.VideoCodec
          || stream.Kind == MediaStreamKind.Audio && stream.Codec == SgaContainer.AudioCodec))
        throw new NotSupportedException($"SGA cannot mux stream {stream.Index} ({stream.Kind}, {stream.Codec}).");
      if (stream.ContainerPrivateData.Length > 1 || !stream.CodecPrivateData.IsEmpty
          || stream.Language != null || stream.Name != null)
        throw new NotSupportedException("SGA packet copy requires the original branch identifier and no extraneous metadata.");
      if (!keys.Add((stream.Kind, _Branch(stream))))
        throw new NotSupportedException("SGA cannot distinguish streams with the same media kind and branch identifier.");
    }

    this._streams = streams.ToArray();
    this._branches = streams.Select(_Branch).ToArray();
    this._next = new long[streams.Count];
    this._seen = new bool[streams.Count];
  }

  // A stream from an encoder rather than from an SGA file has no branch identifier; that is branch 0.
  private static byte _Branch(MediaStreamInfo stream)
    => stream.ContainerPrivateData.IsEmpty ? (byte)0 : stream.ContainerPrivateData.Span[0];

  // Without audio SGA video always plays at 15 frames a second. A declared rate is accepted when its
  // frame lasts 1/15 s to within a millisecond, which takes in FLIC's whole-millisecond delays (66 and
  // 67 ms). A time base that is not itself that frame duration is then only a tick unit.
  private static bool _FitsFifteenFps(MediaStreamInfo stream) {
    var rate = stream.FrameRate;
    if (rate.IsKnown)
      return _IsFifteenthOfASecond(rate.Denominator, rate.Numerator);
    return !stream.TimeBase.IsKnown || _IsFifteenthOfASecond(stream.TimeBase.Numerator, stream.TimeBase.Denominator);
  }

  // |seconds / unit - 1/15| <= 1/1000, in exact integer arithmetic.
  private static bool _IsFifteenthOfASecond(long seconds, long unit)
    => seconds > 0 && unit > 0 && Int128.Abs((Int128)seconds * 15 - unit) * 1000 <= (Int128)unit * 15;

  public static string PrimaryExtension => SgaContainer.PrimaryExtension;
  public static string[] FileExtensions => SgaContainer.FileExtensions;

  public static SgaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The SGA writer is already finished.");
    var index = packet.StreamIndex;
    if ((uint)index >= (uint)this._streams.Count)
      throw new InvalidDataException($"SGA has no stream {index}.");

    var stream = this._streams[index];
    var audio = stream.Kind == MediaStreamKind.Audio;
    var header = audio ? packet.ContainerPrivateData.Span : packet.Data.Span;
    if (header.Length < SgaContainer.HeaderSize || audio && header.Length != SgaContainer.HeaderSize
        || !audio && !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("SGA packet copy needs its original media header.");
    SgaContainer.ValidateHeader(header);
    if (SgaContainer.IsAudio(header[0]) != audio || header[1] != this._branches[index])
      throw new InvalidDataException("SGA chunk type or branch does not match the declared stream.");
    if (SgaContainer.ChunkSize(header) != packet.Data.Length + (audio ? (long)SgaContainer.HeaderSize : 0))
      throw new InvalidDataException("SGA chunk length does not match its packet.");
    if (audio && (stream.SampleRate != SgaContainer.SampleRate(header) || stream.Channels != 1 || stream.BitsPerSample != 8))
      throw new NotSupportedException("SGA audio header does not match the declared PCM geometry.");
    if (!audio && !this._seen[index] && header[0] is not (0xD1 or 0xD4)
        && (stream.Width != header[10] * 8 || stream.Height != header[11] * 8))
      throw new NotSupportedException("SGA video header does not match the declared tile dimensions.");

    var duration = audio ? packet.Data.Length : 1;
    if (packet.PresentationTimestamp is { } pts && pts != this._next[index]
        || packet.DecodeTimestamp is { } dts && dts != this._next[index]
        || packet.Duration is { } declared && declared != duration)
      throw new NotSupportedException("SGA cannot represent noncontiguous packet timing.");
    if (!this._seen[index]) {
      if (index != this._nextStream)
        throw new NotSupportedException("SGA streams must first appear in their declared order.");
      this._seen[index] = true;
      ++this._nextStream;
    }

    if (audio)
      this._output.Write(header);
    this._output.Write(packet.Data.Span);
    if ((this._output.Position & 1) != 0)
      this._output.WriteByte(0);
    this._next[index] += duration;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The SGA writer is already finished.");
    this._finished = true;
    if (this._nextStream != this._streams.Count)
      throw new NotSupportedException("SGA cannot represent an empty declared stream.");

    var bytes = this._output.ToArray();
    // SGA has no global time base: the first audio header determines video timing.
    var actual = SgaContainer.Streams(SgaContainer.FromBytes(bytes));
    if (actual.Count != this._streams.Count)
      throw new InvalidDataException("SGA output stream discovery differs from the declared streams.");
    var silent = actual.All(static s => s.Kind != MediaStreamKind.Audio);
    for (var i = 0; i < actual.Count; ++i) {
      var expected = this._streams[i];
      if (silent && expected.Kind == MediaStreamKind.Video ? !_FitsFifteenFps(expected)
          : expected.TimeBase.IsKnown && !expected.TimeBase.Equals(actual[i].TimeBase)
            || expected.FrameRate.IsKnown && !expected.FrameRate.Equals(actual[i].FrameRate))
        throw new NotSupportedException("SGA cannot represent the declared stream time base or frame rate.");
    }

    return bytes;
  }
}
