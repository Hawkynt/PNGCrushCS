using System.Threading;

namespace FileFormat.Jpeg;

/// <summary>Decides whether a decode spreads its work over the thread pool.</summary>
/// <remarks>
/// <para>
/// A large picture's inverse DCT, upsampling and colour conversion run on several threads; a small
/// one's are done before the pool's threads would have woken.
/// </para>
/// <para>
/// A caller that lowered its thread's priority below normal is decoding in the background — a
/// viewer preparing the next picture, say, while someone looks at the current one. Handing that
/// work to the pool, whose threads run at normal priority, would let it compete on equal terms
/// with the decode somebody is waiting for, so it stays on the caller's thread.
/// </para>
/// </remarks>
internal static class JpegParallel {

  /// <summary>How many samples a stage needs before it is spread over threads.</summary>
  internal const long Samples = 1 << 20;

  /// <summary>Whether a stage over <paramref name="samples"/> samples is spread over the thread pool.</summary>
  internal static bool Spread(long samples)
    => samples >= Samples && Thread.CurrentThread.Priority >= ThreadPriority.Normal;
}
