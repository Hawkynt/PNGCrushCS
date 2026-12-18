using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Hds;

/// <summary>The outcome of one <see cref="HdsLiveSession.Poll"/>.</summary>
/// <param name="Media">The fragments that are new since the previous poll, or <c>null</c> when there are none.</param>
/// <param name="Delivered">The fragments read into <paramref name="Media"/>, in order.</param>
/// <param name="Missed">Fragment numbers that left the live window (or were never written) before they could be read.</param>
/// <param name="Accepted">Whether every rendition's newly read bootstrap replaced the one held from earlier polls.</param>
/// <param name="IsLive">Whether any rendition's held bootstrap still declares a live presentation.</param>
public sealed record HdsLivePoll(HdsContainer? Media, IReadOnlyList<HdsFragment> Delivered, IReadOnlyList<uint> Missed, bool Accepted, bool IsLive);

/// <summary>
/// Follows a local live HDS presentation that a packager is still writing, by re-reading its
/// manifest and bootstrap on each <see cref="Poll"/>. The library never opens sockets and never
/// sleeps: the caller decides when to poll, and the files must be local.
/// </summary>
/// <remarks>
/// Which of two bootstraps to keep follows OSMF 2.0's <c>shouldAcceptBootstrapBox</c>, written down
/// as rules rather than taken as code. A bootstrap with no usable runs is rejected. For recorded
/// media the higher BootstrapinfoVersion wins, then the later CurrentMediaTime. For live media the
/// version is ignored: the later CurrentMediaTime wins, then the earlier first fragment, then fewer
/// gap markers, then a completed presentation. One deliberate difference: OSMF rejects a change
/// between live and recorded, but FFmpeg's HDS muxer ends every live presentation by rewriting
/// the bootstrap as recorded (flags 0, the same window), so a recorded bootstrap that is not older
/// than the live one is accepted as its end. Recorded to live stays rejected.
/// <para/>
/// Every fragment the held bootstrap lists with a number above the last one delivered is read once.
/// Fragments that fall out of the window before a poll reaches them are reported as missed.
/// </remarks>
public sealed class HdsLiveSession {
  private sealed class _State {
    internal HdsBootstrap? Bootstrap;
    internal uint Last;
    internal bool Started;
  }

  private readonly FileInfo _manifest;
  private readonly Dictionary<string, _State> _states = new(StringComparer.Ordinal);
  private List<HdsFragment> _delivered = [];
  private List<uint> _missed = [];
  private bool _accepted;

  public HdsLiveSession(FileInfo manifest) {
    ArgumentNullException.ThrowIfNull(manifest);
    this._manifest = manifest;
  }

  /// <summary>Re-reads the manifest and its bootstraps and returns the fragments that are new.</summary>
  public HdsLivePoll Poll() {
    this._delivered = [];
    this._missed = [];
    this._accepted = true;
    this._manifest.Refresh();
    var container = HdsContainer._ForLive(File.ReadAllBytes(this._manifest.FullName), ManifestResources.BaseOf(this._manifest), this);
    var media = container._HasMedia ? container : null;
    return new(media, this._delivered, this._missed, this._accepted, this._states.Values.Any(static s => s.Bootstrap?.IsLive == true));
  }

  /// <summary>Whether <paramref name="candidate"/> should replace <paramref name="held"/> (see the remarks of <see cref="HdsLiveSession"/>).</summary>
  public static bool ShouldAccept(HdsBootstrap? held, HdsBootstrap candidate) {
    ArgumentNullException.ThrowIfNull(candidate);
    if (candidate.Fragments.Count == 0)
      return false;
    if (held == null)
      return true;
    var time = _Compare(candidate, held);
    if (held.IsLive != candidate.IsLive)
      return held.IsLive && time >= 0;
    if (!held.IsLive)
      return candidate.Version != held.Version ? candidate.Version > held.Version : time > 0;
    if (time != 0)
      return time > 0;
    if (candidate.Fragments[0].Number != held.Fragments[0].Number)
      return candidate.Fragments[0].Number < held.Fragments[0].Number;
    if (candidate.GapCount != held.GapCount)
      return candidate.GapCount < held.GapCount;
    return candidate.IsComplete && !held.IsComplete;
  }

  private static int _Compare(HdsBootstrap a, HdsBootstrap b)
    => ((UInt128)a.CurrentMediaTime * Math.Max(1u, b.MediaTimeScale)).CompareTo((UInt128)b.CurrentMediaTime * Math.Max(1u, a.MediaTimeScale));

  internal HdsBootstrap _Accept(string media, HdsBootstrap candidate) {
    if (!this._states.TryGetValue(media, out var state))
      this._states.Add(media, state = new());
    if (ShouldAccept(state.Bootstrap, candidate))
      state.Bootstrap = candidate;
    else
      this._accepted = false;
    return state.Bootstrap!;
  }

  internal IEnumerable<HdsFragment> _Pending(string media, HdsBootstrap table) {
    var state = this._states[media];
    var pending = table.Fragments.Where(f => !state.Started || f.Number > state.Last).ToArray();
    if (state.Started && pending.Length != 0)
      for (var number = state.Last + 1; number < pending[0].Number && this._missed.Count < 1_000_000; ++number)
        this._missed.Add(number);
    return pending;
  }

  internal void _Delivered(string media, HdsFragment fragment) {
    this._Advance(media, fragment.Number);
    this._delivered.Add(fragment);
  }

  internal void _Missed(string media, HdsFragment fragment) {
    this._Advance(media, fragment.Number);
    this._missed.Add(fragment.Number);
  }

  private void _Advance(string media, uint number) {
    var state = this._states[media];
    state.Last = number;
    state.Started = true;
  }
}
