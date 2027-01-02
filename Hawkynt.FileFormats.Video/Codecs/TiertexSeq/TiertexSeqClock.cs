using System;
using FileFormat.Core;

namespace FileFormat.Codecs.TiertexSeq;

/// <summary>Turns the timestamps of a stream into the 25 chunks a second of a Tiertex SEQ film.</summary>
internal readonly struct TiertexSeqClock {

  internal const int ChunksPerSecond = 25;

  private readonly Rational _tick;

  internal TiertexSeqClock(MediaStreamInfo stream) => this._tick = stream.TimeBase.IsKnown
    ? stream.TimeBase
    : stream.FrameRate.IsKnown ? new(stream.FrameRate.Denominator, stream.FrameRate.Numerator) : Rational.Unknown;

  internal bool IsKnown => this._tick is { Numerator: > 0, Denominator: > 0 };

  /// <summary>The chunk nearest to a timestamp that is not negative.</summary>
  internal long ChunkAt(long timestamp) {
    var (numerator, denominator) = ((Int128)timestamp * this._tick.Numerator * ChunksPerSecond, (Int128)this._tick.Denominator);
    return (long)Int128.Min(long.MaxValue, (2 * numerator + denominator) / (2 * denominator));
  }
}
