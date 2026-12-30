using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Visio;

/// <summary>A drawing as its file has it.</summary>
internal sealed class VisioDocument {

  public List<VisioPage> Pages { get; } = [];
  public SortedDictionary<int, VisioPage> Masters { get; } = [];
  public Dictionary<int, VisioSheet> Sheets { get; } = [];
  public VisioTheme? Theme { get; set; }

  /// <summary>Titles, names and the like, under the names of <see cref="TextMetadataEntry"/>.</summary>
  public List<TextMetadataEntry> Texts { get; } = [];

  /// <summary>
  /// What there is to look at: the pages, then those that lie under others, or the masters where there
  /// are no pages.
  /// </summary>
  public IReadOnlyList<VisioPage> Pictures
    => field ??= this.Pages.Count > 0
      ? [.. this.Pages.Where(page => !page.IsBackground), .. this.Pages.Where(page => page.IsBackground)]
      : [.. this.Masters.Values.Where(master => master.Shapes.Count > 0)];
}
