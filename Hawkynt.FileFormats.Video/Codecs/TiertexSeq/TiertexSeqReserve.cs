using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.TiertexSeq;

/// <summary>What the chunks of a film can bring for the next picture, so that the writer always finds a place for what the encoder makes.</summary>
/// <remarks>
/// The data of a picture starts after the chunk that shows the 28th picture before it, so at most 28 are under way, and the format
/// has 30 buffers. A picture counts as at least half a chunk, because a chunk takes three pieces.
/// </remarks>
internal sealed class TiertexSeqReserve {

  private const int _PICTURES = 28;

  /// <summary>The bytes a chunk has for picture data beside its header and sound.</summary>
  private const int _ROOM = 6144 - 16 - 1764;

  private const int _PALETTE = 768;

  /// <summary>As much as all buffers of the largest real film hold together; what the game could hold beyond that is not known.</summary>
  private const int _MOST = 177_591;

  /// <summary>The chunks that show the last 28 pictures; before the film they stand for the start of the lead-in.</summary>
  private readonly Queue<long> _shown = new();

  private long _last = -1;
  private long _left = _MOST;

  internal TiertexSeqReserve() {
    for (var i = 0; i < _PICTURES; ++i)
      this._shown.Enqueue(-101);
  }

  /// <summary>The bytes the picture shown in <paramref name="chunk"/> may take.</summary>
  internal int RoomAt(long chunk) {
    chunk = Math.Clamp(chunk, this._last + 1, this._last + int.MaxValue);
    var window = (chunk - this._shown.Dequeue()) * _ROOM - _PICTURES * _PALETTE;
    this._left = Math.Min(Math.Min(_MOST, window), this._left + (chunk - this._last) * _ROOM - _PALETTE);
    this._shown.Enqueue(chunk);
    this._last = chunk;
    return (int)this._left;
  }

  internal void Spend(int bytes) => this._left -= Math.Max(bytes, _ROOM / 2);
}
