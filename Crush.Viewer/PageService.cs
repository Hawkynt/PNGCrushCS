using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer;

/// <summary>The pages, frames and sub-images inside one file.</summary>
/// <remarks>
/// <para>
/// Thirty-five registered formats hold more than one picture — icon files, animations, fax and
/// document formats — and the registry exposes them through <see cref="FormatEntry.GetImageCount"/>,
/// <see cref="FormatEntry.LoadRawImageAtIndex"/> and <see cref="FormatEntry.LoadAllRawImages"/>.
/// </para>
/// <para>
/// Going the other way is not possible yet. <c>IMultiImageFileFormat</c> declares
/// <c>ImageCount</c>, <c>ToRawImage</c> and <c>ToRawImages</c> and nothing that takes a list of
/// pictures, and <see cref="FormatEntry.ConvertFromRawImage"/> encodes exactly one picture, so no
/// registered writer can be handed a second page. Assembling a multi-page file needs a writing
/// counterpart on the format side first; guessing at a container here would mean writing an encoder
/// the library already owns the right place for.
/// </para>
/// </remarks>
internal static class PageService {

  /// <summary>Why a multi-page file cannot be assembled, in a sentence fit for a tooltip.</summary>
  internal const string AssemblyUnavailable =
    "The format registry reads multi-page files but cannot write them: IMultiImageFileFormat has no "
    + "counterpart that takes several pictures, and every registered writer encodes exactly one.";

  /// <summary>How many pictures a file holds; 1 for an ordinary single-picture file.</summary>
  internal static int PageCount(FileInfo file, FormatEntry? entry) {
    if (entry == null && VideoService.Open(file) is { } video)
      return video.FrameCount;

    if (entry?.GetImageCount == null)
      return 1;

    try {
      return Math.Max(1, entry.GetImageCount(file));
    } catch {
      return 1;
    }
  }

  /// <summary>Reads one page out of a file.</summary>
  internal static RawImage? LoadPage(FileInfo file, FormatEntry? entry, int index) {
    if (entry == null && VideoService.Open(file) is { } video)
      return video.Frame(index);

    if (entry?.LoadRawImageAtIndex is { } atIndex)
      return atIndex(file, index);

    return index <= 0 ? FormatRegistry.Read(file) : null;
  }

  /// <summary>Writes every page of <paramref name="source"/> into its own file.</summary>
  internal static IReadOnlyList<ConversionResult> ExtractPages(
    FileInfo source,
    FormatEntry? sourceEntry,
    FormatEntry target,
    DirectoryInfo destination,
    bool overwrite,
    Action<int, int>? progress = null,
    CancellationToken token = default) {
    // A video's frames are decoded one at a time on the way out rather than all held at once.
    if (sourceEntry == null && VideoService.Open(source) is { } video)
      return VideoService.ExtractFrames(video, target, destination, overwrite, progress, token);

    destination.Create();
    var stem = Path.GetFileNameWithoutExtension(source.Name);
    var results = new List<ConversionResult>();

    var pages = _ReadAll(source, sourceEntry);
    for (var i = 0; i < pages.Count; ++i) {
      token.ThrowIfCancellationRequested();
      progress?.Invoke(i, pages.Count);

      var file = ConversionService.PageFile(destination, stem, i, pages.Count, target.PrimaryExtension);
      file.Refresh();
      if (!overwrite && file.Exists) {
        results.Add(new(source, file.FullName, false, "A file of that name is already there."));
        continue;
      }

      var page = pages[i];
      results.Add(page == null
        ? new ConversionResult(source, file.FullName, false, $"Page {i + 1} could not be decoded.")
        : ConversionService.Write(page, target, file, source));
    }

    progress?.Invoke(pages.Count, pages.Count);
    return results;
  }

  private static IReadOnlyList<RawImage?> _ReadAll(FileInfo source, FormatEntry? entry) {
    if (entry?.LoadAllRawImages != null)
      try {
        if (entry.LoadAllRawImages(source) is { Count: > 0 } all) {
          var decoded = new RawImage?[all.Count];
          for (var i = 0; i < all.Count; ++i)
            decoded[i] = all[i];
          return decoded;
        }
      } catch {
        // Fall through to the per-page reader, which reports the failing page rather than the file.
      }

    var count = PageCount(source, entry);
    var pages = new RawImage?[count];
    for (var i = 0; i < count; ++i)
      try {
        pages[i] = LoadPage(source, entry, i);
      } catch {
        pages[i] = null;
      }

    return pages;
  }
}

/// <summary>The pages of the file on screen, decoded once and kept while they fit a memory budget.</summary>
/// <remarks>
/// <para>
/// <see cref="FormatEntry.LoadRawImageAtIndex"/> reads and parses the whole file for every page it is
/// asked for: turning through a forty-frame animation decoded the animation forty times, and a
/// twelve-page scan took seconds a page. Here the first page asked for decodes every page in one pass
/// with <see cref="FormatEntry.LoadAllRawImages"/>, which the format contract defines as the same
/// pictures, and the pages after it come from that. Turns that arrive while the pass is under way wait
/// for it rather than start one of their own.
/// </para>
/// <para>
/// The pages are kept only if they fit <c>budgetBytes</c>; a document too large for it hands out the
/// page from its one pass and is read a page at a time after that. With a budget of 0 nothing is
/// decoded ahead. Only one file is held: asking for another drops the previous one's pages.
/// </para>
/// </remarks>
internal sealed class PageCache {

  private readonly object _gate = new();
  private string? _path;
  private (long Length, long Ticks) _stamp;
  private Lazy<IReadOnlyList<RawImage>?>? _pass;
  private IReadOnlyList<RawImage>? _pages;
  private bool _tooLarge;

  /// <summary>One page of <paramref name="file"/>, from the kept pages when they are there.</summary>
  /// <param name="file">The file.</param>
  /// <param name="entry">Its registry entry, or <c>null</c> for a video.</param>
  /// <param name="index">The page.</param>
  /// <param name="budgetBytes">The most the kept pages may take; 0 to keep none.</param>
  internal RawImage? Load(FileInfo file, FormatEntry? entry, int index, long budgetBytes) {
    var stamp = _Stamp(file);
    Lazy<IReadOnlyList<RawImage>?>? pass = null;
    lock (this._gate) {
      if (this._path != file.FullName || this._stamp != stamp) {
        this._path = file.FullName;
        this._stamp = stamp;
        this._pass = null;
        this._pages = null;
        this._tooLarge = false;
      }

      if (this._pages != null)
        return (uint)index < (uint)this._pages.Count ? this._pages[index] : null;

      if (!this._tooLarge && budgetBytes > 0 && entry?.LoadAllRawImages is { } loadAll) {
        this._pass ??= new(() => {
          try {
            return loadAll(file);
          } catch (Exception) {
            return null;
          }
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        pass = this._pass;
      }
    }

    if (pass == null)
      return PageService.LoadPage(file, entry, index);

    var pages = pass.Value;
    if (pages == null || pages.Count == 0)
      return PageService.LoadPage(file, entry, index);

    long bytes = 0;
    foreach (var page in pages)
      bytes += page.PixelData?.LongLength ?? 0;

    lock (this._gate)
      if (this._path == file.FullName && this._stamp == stamp && ReferenceEquals(this._pass, pass)) {
        this._pass = null;
        if (bytes <= budgetBytes)
          this._pages = pages;
        else
          this._tooLarge = true;
      }

    return (uint)index < (uint)pages.Count ? pages[index] : null;
  }

  /// <summary>Lets go of the kept pages.</summary>
  internal void Clear() {
    lock (this._gate) {
      this._path = null;
      this._pass = null;
      this._pages = null;
      this._tooLarge = false;
    }
  }

  private static (long, long) _Stamp(FileInfo file) {
    var fresh = new FileInfo(file.FullName);
    return fresh.Exists ? (fresh.Length, fresh.LastWriteTimeUtc.Ticks) : (-1, 0);
  }
}
