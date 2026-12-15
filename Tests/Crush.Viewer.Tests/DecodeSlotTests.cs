using System;
using System.IO;
using System.Threading;

namespace Crush.Viewer.Tests;

/// <summary>The slot every decode of an untrusted file runs in: results, failures, and decodes that never end.</summary>
[TestFixture]
[NonParallelizable]
public sealed class DecodeSlotTests {

  [Test]
  [Category("Unit")]
  public void Run_HandsBackWhatTheWorkReturned() {
    using var slot = new DecodeSlot("test", background: false);
    Assert.That(slot.Run(() => 6 * 7, TimeSpan.FromSeconds(10)), Is.EqualTo(42));
    Assert.That(slot.Run(() => "again", TimeSpan.FromSeconds(10)), Is.EqualTo("again"), "the same slot runs the next decode");
  }

  [Test]
  [Category("Unit")]
  public void Run_ThrowsWhatTheWorkThrew() {
    using var slot = new DecodeSlot("test", background: false);
    Assert.That(() => slot.Run<int>(() => throw new InvalidDataException("broken"), TimeSpan.FromSeconds(10)),
      Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("broken"));
    Assert.That(slot.Run(() => 1, TimeSpan.FromSeconds(10)), Is.EqualTo(1), "a failure leaves the slot usable");
  }

  [Test]
  [Category("Unit")]
  public void Run_GivesUpOnWorkThatOverrunsAndStaysUsable() {
    using var release = new ManualResetEventSlim();
    using var slot = new DecodeSlot("test", background: true);
    var before = DecodeSlot.Runaways;

    Assert.That(() => slot.Run(() => release.Wait(TimeSpan.FromSeconds(30)), TimeSpan.FromMilliseconds(100)), Throws.TypeOf<DecodeTimeoutException>());
    Assert.That(DecodeSlot.Runaways, Is.EqualTo(before + 1), "the overrunning decode is counted while it runs on");
    Assert.That(slot.Run(() => 2, TimeSpan.FromSeconds(10)), Is.EqualTo(2), "the next decode gets a fresh thread");

    release.Set();
    Assert.That(SpinWait.SpinUntil(() => DecodeSlot.Runaways == before, TimeSpan.FromSeconds(10)), Is.True, "and is no longer counted once it ends");
  }

  [Test]
  [Category("Unit")]
  public void Run_WithTheRunawayCapReached_RefusesInsteadOfStartingMoreThreads() {
    using var release = new ManualResetEventSlim();
    var before = DecodeSlot.Runaways;
    var slots = new DecodeSlot[DecodeSlot.MaxRunaways - before + 1];
    try {
      for (var i = 0; i < slots.Length - 1; ++i) {
        slots[i] = new("stuck", background: true);
        var slot = slots[i];
        Assert.That(() => slot.Run(() => release.Wait(TimeSpan.FromSeconds(60)), TimeSpan.FromMilliseconds(50)), Throws.TypeOf<DecodeTimeoutException>());
      }

      Assert.That(DecodeSlot.Runaways, Is.EqualTo(DecodeSlot.MaxRunaways));

      // A slot that has a thread keeps using it; only a fresh thread is held back by the cap.
      slots[^1] = new("fresh", background: true);
      Assert.That(() => slots[^1].Run(() => 3, TimeSpan.FromMilliseconds(200)), Throws.TypeOf<DecodeTimeoutException>(), "no thread is started past the cap");

      release.Set();
      Assert.That(slots[^1].Run(() => 3, TimeSpan.FromSeconds(10)), Is.EqualTo(3), "once the stuck decodes end, decoding goes on");
      Assert.That(SpinWait.SpinUntil(() => DecodeSlot.Runaways == before, TimeSpan.FromSeconds(10)), Is.True);
    } finally {
      release.Set();
      foreach (var slot in slots)
        slot?.Dispose();
    }
  }
}
