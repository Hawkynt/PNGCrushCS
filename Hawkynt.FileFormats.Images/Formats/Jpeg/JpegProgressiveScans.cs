using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace FileFormat.Jpeg;

/// <summary>Decodes a progressive file's scans, those that do not depend on one another side by side.</summary>
/// <remarks>
/// <para>
/// A progressive file is a dozen scans or so, each adding one band of coefficients, or one more bit
/// of them, for one or more components — and each was decoded only once the one before had finished.
/// But a scan reads and writes nothing outside its own components' coefficients in its own band: the
/// first AC scan of the luma and the scans of the chroma have nothing in common, and neither has a DC
/// scan with any AC scan. So a scan only has to wait for the earlier scans it overlaps — same
/// component, overlapping band — and the rest run at once. On libjpeg's usual script that takes the
/// chroma and the DC scans off the luma's critical path.
/// </para>
/// <para>
/// Every scan sees exactly the coefficients it would have seen decoded in order, so the result is the
/// same. A scan that fails does not stop the others; the exception reported is the one of the first
/// failing scan in file order, which is the one decoding in order would have stopped at, its own
/// predecessors having been decoded just the same.
/// </para>
/// </remarks>
internal static class JpegProgressiveScans {

  /// <summary>A scan to decode: where its data starts, its header, the tables and restart interval in force for it.</summary>
  internal sealed record Scan(int EntropyStart, JpegScanHeader Header, JpegHuffmanTable[] DcTables, JpegHuffmanTable[] AcTables, int RestartInterval);

  public static void Decode(byte[] data, JpegFrameHeader frame, List<Scan> scans, JpegComponentData[] componentData) {
    void Run(Scan scan) {
      if (!JpegProgressiveFast.TryDecodeScan(data, scan.EntropyStart, frame, scan.Header, scan.DcTables, scan.AcTables, componentData, scan.RestartInterval))
        JpegProgressiveDecoder.DecodeScan(data, scan.EntropyStart, frame, scan.Header, scan.DcTables, scan.AcTables, componentData, scan.RestartInterval);
    }

    long samples = 0;
    foreach (var component in componentData)
      samples += (long)component.WidthInBlocks * component.HeightInBlocks * 64;

    if (scans.Count < 2 || !JpegParallel.Spread(samples)) {
      foreach (var scan in scans)
        Run(scan);

      return;
    }

    var tasks = new Task[scans.Count];
    var failures = new ExceptionDispatchInfo?[scans.Count];
    for (var i = 0; i < scans.Count; ++i) {
      var waitFor = new List<Task>();
      for (var j = 0; j < i; ++j)
        if (_Overlap(scans[j].Header, scans[i].Header))
          waitFor.Add(tasks[j]);

      var index = i;
      void Work() {
        try {
          Run(scans[index]);
        } catch (Exception ex) {
          failures[index] = ExceptionDispatchInfo.Capture(ex);
        }
      }

      tasks[i] = waitFor.Count == 0
        ? Task.Run(Work)
        : Task.WhenAll(waitFor).ContinueWith(_ => Work(), TaskScheduler.Default);
    }

    Task.WaitAll(tasks);
    foreach (var failure in failures)
      failure?.Throw();
  }

  /// <summary>Whether two scans share a component and overlap in the coefficients they carry.</summary>
  private static bool _Overlap(JpegScanHeader a, JpegScanHeader b) {
    // A band that ends before it starts is not one this can reason about; it keeps its place in line.
    if (a.SpectralStart > a.SpectralEnd || b.SpectralStart > b.SpectralEnd)
      return true;

    if (a.SpectralEnd < b.SpectralStart || b.SpectralEnd < a.SpectralStart)
      return false;

    foreach (var (first, _, _) in a.Components)
      foreach (var (second, _, _) in b.Components)
        if (first == second)
          return true;

    return false;
  }
}
