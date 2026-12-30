using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// <c>codec-notes.md</c> is the index of the notes in <c>notes/</c>. A note nobody can find from the
/// index is lost, and an index entry without its note is a dead link, so both are checked here.
/// </summary>
[TestFixture]
public sealed class VideoNotesTests {

  // The start page is an overview. Measurements belong in a note of their own.
  private const int _MAXIMUM_OVERVIEW_WORDS = 900;

  [Test]
  [Category("Unit")]
  public void EveryNoteIsInTheIndexAndEveryIndexEntryHasItsNote() {
    var package = _PackageDirectory();
    var linked = Regex.Matches(_Index(package), @"\]\(notes/([^)#]+)\)").Select(m => m.Groups[1].Value).Distinct().ToList();
    var present = Directory.GetFiles(Path.Combine(package, "notes"), "*.md").Select(p => Path.GetFileName(p)!).ToList();

    Assert.Multiple(() => {
      Assert.That(present.Except(linked, StringComparer.Ordinal), Is.Empty, "Notes missing from the index in codec-notes.md.");
      Assert.That(linked.Except(present, StringComparer.Ordinal), Is.Empty, "Index entries in codec-notes.md without a note.");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheOverviewStaysShort() {
    var index = _Index(_PackageDirectory());
    var overview = index[..index.IndexOf("## Notes by name", StringComparison.Ordinal)];
    var words = Regex.Matches(overview, @"\S+").Count;

    Assert.That(words, Is.LessThanOrEqualTo(_MAXIMUM_OVERVIEW_WORDS), "Put measurements in a file under notes/, not in codec-notes.md.");
  }

  private static string _Index(string package) => File.ReadAllText(Path.Combine(package, "codec-notes.md"));

  private static string _PackageDirectory() {
    for (var current = new DirectoryInfo(AppContext.BaseDirectory); current != null; current = current.Parent) {
      var path = Path.Combine(current.FullName, "Hawkynt.FileFormats.Video");
      if (File.Exists(Path.Combine(path, "codec-notes.md")))
        return path;
    }

    throw new DirectoryNotFoundException($"Could not find Hawkynt.FileFormats.Video walking up from '{AppContext.BaseDirectory}'.");
  }
}
