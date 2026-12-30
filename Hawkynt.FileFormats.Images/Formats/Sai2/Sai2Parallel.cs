using System;
using System.Threading.Tasks;

namespace FileFormat.Sai2;

/// <summary>Runs independent work side by side, and lets the first failure out as it is.</summary>
internal static class Sai2Parallel {

  public static void For(int count, Action<int> work) {
    try {
      Parallel.For(0, count, work);
    } catch (AggregateException failures) when (failures.InnerExceptions.Count > 0) {
      throw failures.InnerExceptions[0];
    }
  }
}
