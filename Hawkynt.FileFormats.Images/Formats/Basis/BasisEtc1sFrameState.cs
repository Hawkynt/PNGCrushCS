using System;

namespace FileFormat.Basis;

/// <summary>
/// The per-block endpoint and selector indices of the last decoded video frame, which the next
/// frame's conditional-replenishment blocks copy from — upstream's
/// <c>basisu_transcoder_state::m_prev_frame_indices[is_alpha_slice][level_index]</c>.
/// </summary>
/// <remarks>
/// A caller decoding a video keeps one instance per (mip level, colour-or-alpha slice) and passes it
/// to every frame in order. Each entry packs <c>endpoint | selector &lt;&lt; 16</c> exactly like upstream.
/// The state only advances once a slice decoded completely, so a corrupt frame leaves the previous
/// frame's indices in place instead of a half-written mixture.
/// </remarks>
internal sealed class BasisEtc1sFrameState {

  private uint[] _indices = [];

  /// <summary>Whether a frame has been decoded into this state, i.e. whether a P-frame may follow.</summary>
  public bool HasFrame { get; private set; }

  /// <summary>The block width of the frame the indices belong to.</summary>
  public int BlocksX { get; private set; }

  /// <summary>The block height of the frame the indices belong to.</summary>
  public int BlocksY { get; private set; }

  /// <summary>The packed indices of the last frame, row-major.</summary>
  internal ReadOnlySpan<uint> Indices => this._indices;

  /// <summary>Forgets the previous frame, e.g. when seeking to an I-frame.</summary>
  public void Reset() {
    this._indices = [];
    this.HasFrame = false;
    this.BlocksX = 0;
    this.BlocksY = 0;
  }

  internal bool Matches(int blocksX, int blocksY) => this.HasFrame && this.BlocksX == blocksX && this.BlocksY == blocksY;

  internal void Commit(uint[] indices, int blocksX, int blocksY) {
    this._indices = indices;
    this.BlocksX = blocksX;
    this.BlocksY = blocksY;
    this.HasFrame = true;
  }
}
