using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer;

/// <summary>What the arrow keys do when they run out of folder.</summary>
internal enum WalkMode {

  /// <summary>Stop on the first and last picture.</summary>
  Stop,

  /// <summary>Carry on from the other end.</summary>
  Wrap,
}

/// <summary>The readable pictures in one folder, in the order a person expects to see them.</summary>
internal sealed class FolderModel {

  private static readonly Lazy<HashSet<string>> _claimedExtensions = new(() =>
    FormatRegistry.SupportedReadFormats.SelectMany(e => e.AllExtensions)
      .Concat(VideoService.Extensions)
      .ToHashSet(StringComparer.OrdinalIgnoreCase));

  /// <summary>The extensions that are enough to list a file. <c>.hex</c> is mostly the contents of a memory chip, so its bytes decide.</summary>
  private static readonly Lazy<HashSet<string>> _readableExtensions = new(() =>
    _claimedExtensions.Value.Where(static extension => !extension.Equals(".hex", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase));

  private FileInfo[] _files = [];

  /// <summary>The folder currently listed, or <c>null</c> before anything is opened.</summary>
  internal DirectoryInfo? Folder { get; private set; }

  /// <summary>The listed pictures, sorted the way a file manager sorts them.</summary>
  internal IReadOnlyList<FileInfo> Files => this._files;

  /// <summary>The picture being shown, or -1 when none of the listed ones is.</summary>
  internal int Index { get; private set; } = -1;

  /// <summary>Whether walking past an end continues from the other one.</summary>
  internal WalkMode WalkMode { get; set; } = WalkMode.Stop;

  /// <summary>The picture being shown, or <c>null</c>.</summary>
  internal FileInfo? Current => (uint)this.Index < (uint)this._files.Length ? this._files[this.Index] : null;

  /// <summary>Every extension any registered picture reader or video container claims.</summary>
  internal static IReadOnlySet<string> ReadableExtensions => _claimedExtensions.Value;

  /// <summary>Whether a registered reader could open this file.</summary>
  /// <remarks>
  /// A file is what its bytes say it is, not what its name says: <see cref="FormatRegistry.Read(FileInfo)"/>
  /// identifies a picture by its magic bytes and only falls back to the extension, so a PNG saved as
  /// <c>.dat</c> opens perfectly well. Listing by extension alone would hide exactly the files the
  /// reader is happiest with. The order here is the cheap test first — a name a reader claims needs
  /// no disk access at all — and a header read only for the ones it does not.
  /// </remarks>
  internal static bool IsReadable(FileInfo file)
    => (!file.Extension.Equals(".dat", StringComparison.OrdinalIgnoreCase) && _readableExtensions.Value.Contains(file.Extension))
       || _HasReadableHeader(file);

  /// <summary>Lists a folder and selects <paramref name="select"/> in it if it is there.</summary>
  internal void Open(DirectoryInfo folder, FileInfo? select = null) {
    this.Folder = folder;
    this._files = _Enumerate(folder);
    this.Select(select);
  }

  /// <summary>Lists a folder without taking the listing in, so it can be done off the window's thread.</summary>
  /// <remarks>Touches nothing of any model: hand the result to <see cref="Assign"/> on the thread that owns this one.</remarks>
  internal static FileInfo[] List(DirectoryInfo folder) => _Enumerate(folder);

  /// <summary>Takes in a listing made by <see cref="List"/> and selects <paramref name="select"/> in it if it is there.</summary>
  internal void Assign(DirectoryInfo folder, FileInfo[] files, FileInfo? select) {
    this.Folder = folder;
    this._files = files;
    this.Select(select);
  }

  /// <summary>Forgets the folder, for a picture whose folder is still being listed.</summary>
  internal void Clear() {
    this.Folder = null;
    this._files = [];
    this.Index = -1;
  }

  /// <summary>Lists the folder again, keeping the current picture selected if it survived.</summary>
  internal void Refresh() {
    if (this.Folder == null)
      return;

    var current = this.Current;
    this._files = _Enumerate(this.Folder);
    this.Select(current);
  }

  /// <summary>Points at a file by path, or at nothing when it is not in the listing.</summary>
  internal void Select(FileInfo? file)
    => this.Index = file == null
      ? -1
      : Array.FindIndex(this._files, f => string.Equals(f.FullName, file.FullName, StringComparison.OrdinalIgnoreCase));

  /// <summary>Points at a file by position.</summary>
  internal void SelectIndex(int index) => this.Index = (uint)index < (uint)this._files.Length ? index : -1;

  /// <summary>
  /// The position <paramref name="delta"/> steps away under the current <see cref="WalkMode"/>,
  /// or -1 when there is nowhere to go.
  /// </summary>
  internal int Step(int delta) => this.StepFrom(this.Index, delta);

  /// <summary>
  /// The position <paramref name="delta"/> steps away from <paramref name="index"/> under the current
  /// <see cref="WalkMode"/>, or -1 when there is nowhere to go — where the picture after next is, say.
  /// </summary>
  internal int StepFrom(int index, int delta) {
    if (this._files.Length == 0)
      return -1;

    if (index < 0)
      return delta >= 0 ? 0 : this._files.Length - 1;

    var next = index + delta;
    if (this.WalkMode == WalkMode.Wrap)
      return (next % this._files.Length + this._files.Length) % this._files.Length;

    return next < 0 || next >= this._files.Length ? -1 : next;
  }

  /// <summary>How much of a file the signature table is offered. Every known signature fits.</summary>
  private const int _HEADER_BYTES = 1024;

  /// <summary>Whether the first bytes of the file name a format some registered reader handles.</summary>
  private static bool _HasReadableHeader(FileInfo file) {
    if (file.Length < 2)
      return false;

    try {
      using var stream = file.OpenRead();
      var header = new byte[(int)Math.Min(_HEADER_BYTES, file.Length)];
      var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
      var format = FormatRegistry.DetectFromBytes(header.AsSpan(0, read));
      return (format != ImageFormat.Unknown && FormatRegistry.GetEntry(format)?.SupportsRead == true)
        || VideoService.HasVideoHeader(header.AsSpan(0, read))
        || ((file.Extension.Equals(".dat", StringComparison.OrdinalIgnoreCase) || header.AsSpan(0, read).StartsWith("luo "u8))
            && Hawkynt.FileFormats.Video.VideoFormatRegistry.Detect(file) is Hawkynt.FileFormats.Video.VideoFormat.LuoDat
              or Hawkynt.FileFormats.Video.VideoFormat.Interspective);
    } catch (IOException) {
      return false;
    } catch (UnauthorizedAccessException) {
      return false;
    }
  }

  /// <remarks>
  /// The header reads run in parallel: a folder holding a few hundred files a reader does not claim
  /// costs one small read each, and doing them one after another is what would make opening such a
  /// folder feel slow. <c>AsOrdered</c> is deliberately absent — the sort that follows decides the
  /// order, so the partitions may finish in any order they like. The sort itself runs on the result
  /// rather than inside the parallel query: the parallel <c>OrderBy</c> recurses through generic
  /// types the native-code compiler cannot finish expanding, and would throw at run time there.
  /// Names the natural order calls equal (<c>a01</c>, <c>a1</c>) fall back to ordinal order, so the
  /// listing does not depend on which partition finished first.
  /// </remarks>
  private static FileInfo[] _Enumerate(DirectoryInfo folder) {
    if (!folder.Exists)
      return [];

    try {
      var files = folder
        .EnumerateFiles()
        .AsParallel()
        .Where(IsReadable)
        .ToArray();
      Array.Sort(files, static (a, b) => NaturalStringComparer.Instance.Compare(a.Name, b.Name) is var order and not 0
        ? order
        : string.CompareOrdinal(a.Name, b.Name));
      return files;
    } catch (UnauthorizedAccessException) {
      return [];
    } catch (IOException) {
      return [];
    } catch (AggregateException) {
      // A refusal from the directory walk itself arrives wrapped once it is behind a partitioner,
      // so the same answer as the unwrapped case has to be given to the wrapped one.
      return [];
    }
  }
}

/// <summary>Orders names the way a file manager does, so image10 follows image9 rather than image1.</summary>
internal sealed class NaturalStringComparer : IComparer<string> {

  internal static readonly NaturalStringComparer Instance = new();

  public int Compare(string? x, string? y) {
    if (ReferenceEquals(x, y)) return 0;
    if (x == null) return -1;
    if (y == null) return 1;

    int ix = 0, iy = 0;
    while (ix < x.Length && iy < y.Length) {
      if (char.IsDigit(x[ix]) && char.IsDigit(y[iy])) {
        long nx = 0, ny = 0;
        while (ix < x.Length && char.IsDigit(x[ix])) nx = Math.Min(long.MaxValue / 10, nx) * 10 + (x[ix++] - '0');
        while (iy < y.Length && char.IsDigit(y[iy])) ny = Math.Min(long.MaxValue / 10, ny) * 10 + (y[iy++] - '0');
        var digits = nx.CompareTo(ny);
        if (digits != 0) return digits;
        continue;
      }

      var letters = char.ToUpperInvariant(x[ix++]).CompareTo(char.ToUpperInvariant(y[iy++]));
      if (letters != 0) return letters;
    }

    return x.Length.CompareTo(y.Length);
  }
}
