using System;
using System.Diagnostics;
using System.IO;

namespace ViewerBench;

/// <summary>
/// <c>generate &lt;folder&gt; [count] [seed]</c> writes the mixed folder,
/// <c>generate-huge &lt;folder&gt; [count] [seed]</c> the many-small-files one, and
/// <c>stages &lt;folder&gt; [full-decodes]</c> times the viewer's window-free stages on a folder.
/// </summary>
internal static class Program {

  public static int Main(string[] args) {
    if (args.Length < 2)
      return _Usage();

    var folder = new DirectoryInfo(args[1]);
    var clock = Stopwatch.StartNew();
    switch (args[0]) {
      case "generate":
        FolderGenerator.Mixed(folder, _Int(args, 2, 1000), _Int(args, 3, 1), Console.WriteLine);
        Console.WriteLine($"Generated in {clock.Elapsed.TotalSeconds:F1} s.");
        return 0;
      case "generate-huge":
        FolderGenerator.Huge(folder, _Int(args, 2, 10000), _Int(args, 3, 1), Console.WriteLine);
        Console.WriteLine($"Generated in {clock.Elapsed.TotalSeconds:F1} s.");
        return 0;
      case "stages":
        Console.Write(StageBenchmark.Run(folder, _Int(args, 2, 24)));
        return 0;
      default:
        return _Usage();
    }
  }

  private static int _Int(string[] args, int index, int fallback)
    => args.Length > index && int.TryParse(args[index], out var value) ? value : fallback;

  private static int _Usage() {
    Console.Error.WriteLine("usage: ViewerBench generate|generate-huge <folder> [count] [seed]");
    Console.Error.WriteLine("       ViewerBench stages <folder> [full-decodes]");
    return 2;
  }
}
