using System;
using System.Collections.Generic;
using System.IO;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class ViewerSettingsTests {

  private static Func<string, string?> _Environment(Dictionary<string, string>? variables = null)
    => name => variables != null && variables.TryGetValue(name, out var value) ? value : null;

  private static ViewerSettingsStore _UserStore(ScratchFolder scratch)
    => ViewerSettingsStore.Locate(
      scratch.Sub("program").FullName,
      SettingsPlatform.Linux,
      _Environment(new() { ["XDG_CONFIG_HOME"] = Path.Combine(scratch.Directory.FullName, "config") }),
      scratch.Sub("home").FullName,
      string.Empty);

  [Test]
  public void Load_WithNoFile_WritesTheDefaultsAndReturnsThem() {
    using var scratch = new ScratchFolder("settings-missing");
    var store = _UserStore(scratch);
    Assert.That(File.Exists(store.FilePath), Is.False);

    var settings = store.Load();

    Assert.That(settings, Is.EqualTo(new ViewerSettings()));
    Assert.That(File.Exists(store.FilePath), Is.True, "a first run leaves a settings file behind");
    Assert.That(store.FilePath, Is.EqualTo(Path.Combine(scratch.Directory.FullName, "config", "CrushViewer", "settings.json")));
    Assert.That(store.IsPortable, Is.False);
  }

  [Test]
  public void Load_WithACorruptFile_SetsItAsideAndStartsFromTheDefaults() {
    using var scratch = new ScratchFolder("settings-corrupt");
    var store = _UserStore(scratch);
    Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
    File.WriteAllText(store.FilePath, "{ \"windowWidth\": 1000, oops");

    var settings = store.Load();

    Assert.That(settings, Is.EqualTo(new ViewerSettings()));
    Assert.That(File.ReadAllText(store.FilePath + ViewerSettingsStore.CorruptSuffix), Does.Contain("oops"), "the unreadable file is kept");
    Assert.That(store.Load(), Is.EqualTo(new ViewerSettings()), "the replacement reads back");
  }

  [TestCase("")]
  [TestCase("null")]
  [TestCase("[1, 2, 3]")]
  [TestCase("{ \"windowWidth\": \"wide\" }")]
  public void Load_WithAnUnusableDocument_StartsFromTheDefaults(string content) {
    using var scratch = new ScratchFolder("settings-unusable");
    var store = _UserStore(scratch);
    Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
    File.WriteAllText(store.FilePath, content);

    Assert.That(store.Load(), Is.EqualTo(new ViewerSettings()));
  }

  [Test]
  public void SaveThenLoad_RoundTrips() {
    using var scratch = new ScratchFolder("settings-roundtrip");
    var store = _UserStore(scratch);
    var settings = new ViewerSettings {
      WindowWidth = 1500,
      WindowHeight = 900,
      Maximized = true,
      BrowserWidth = 333,
      ShowThumbnails = false,
      WrapAround = true,
      SlideshowSeconds = 7,
      LastFolder = scratch.Directory.FullName,
    };

    Assert.That(store.Save(settings), Is.True);
    Assert.That(store.Load(), Is.EqualTo(settings));
  }

  [Test]
  public void Load_WithMissingAndOutOfRangeMembers_KeepsWhatItCanUse() {
    using var scratch = new ScratchFolder("settings-partial");
    var store = _UserStore(scratch);
    Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
    File.WriteAllText(store.FilePath, "{ \"wrapAround\": true, \"windowWidth\": 5, \"slideshowSeconds\": 99999, \"unknown\": 1 }");

    var settings = store.Load();

    Assert.That(settings.WrapAround, Is.True);
    Assert.That(settings.WindowWidth, Is.EqualTo(ViewerSettings.MinimumWindowWidth));
    Assert.That(settings.SlideshowSeconds, Is.EqualTo(600));
    Assert.That(settings.WindowHeight, Is.EqualTo(new ViewerSettings().WindowHeight));
  }

  [Test]
  public void Locate_WithAPortableMarker_KeepsTheSettingsNextToTheProgram() {
    using var scratch = new ScratchFolder("settings-marker");
    var program = scratch.Sub("program");
    File.WriteAllText(Path.Combine(program.FullName, ViewerSettingsStore.PortableMarker), string.Empty);

    var store = ViewerSettingsStore.Locate(program.FullName, SettingsPlatform.Linux, _Environment(), scratch.Sub("home").FullName, string.Empty);
    store.Load();

    Assert.That(store.IsPortable, Is.True);
    Assert.That(store.FilePath, Is.EqualTo(Path.Combine(program.FullName, ViewerSettingsStore.PortableFileName)));
    Assert.That(File.Exists(store.FilePath), Is.True);
    Assert.That(Directory.Exists(Path.Combine(scratch.Directory.FullName, "home", ".config")), Is.False, "nothing is written to the user's folders");
  }

  [Test]
  public void Locate_WithASettingsFileNextToTheProgram_UsesIt() {
    using var scratch = new ScratchFolder("settings-portable-file");
    var program = scratch.Sub("program");
    File.WriteAllText(Path.Combine(program.FullName, ViewerSettingsStore.PortableFileName), "{ \"slideshowSeconds\": 12 }");

    var store = ViewerSettingsStore.Locate(program.FullName, SettingsPlatform.Windows, _Environment(), scratch.Sub("home").FullName, scratch.Sub("appdata").FullName);

    Assert.That(store.IsPortable, Is.True);
    Assert.That(store.Load().SlideshowSeconds, Is.EqualTo(12));
  }

  [Test]
  public void Locate_PerPlatform_FollowsThePlatformsConvention() {
    using var scratch = new ScratchFolder("settings-platforms");
    var program = scratch.Sub("program").FullName;
    var home = scratch.Sub("home").FullName;
    var appData = scratch.Sub("appdata").FullName;

    Assert.That(
      ViewerSettingsStore.Locate(program, SettingsPlatform.Windows, _Environment(), home, appData).FilePath,
      Is.EqualTo(Path.Combine(appData, "CrushViewer", "settings.json")));
    Assert.That(
      ViewerSettingsStore.Locate(program, SettingsPlatform.MacOS, _Environment(), home, string.Empty).FilePath,
      Is.EqualTo(Path.Combine(home, "Library", "Application Support", "CrushViewer", "settings.json")));
    Assert.That(
      ViewerSettingsStore.Locate(program, SettingsPlatform.Linux, _Environment(), home, string.Empty).FilePath,
      Is.EqualTo(Path.Combine(home, ".config", "CrushViewer", "settings.json")));
    Assert.That(
      ViewerSettingsStore.Locate(program, SettingsPlatform.Linux, _Environment(new() { ["XDG_CONFIG_HOME"] = "relative/path" }), home, string.Empty).FilePath,
      Is.EqualTo(Path.Combine(home, ".config", "CrushViewer", "settings.json")),
      "a relative XDG_CONFIG_HOME is ignored, as the base directory specification says");
  }

  [Test]
  public void Load_WhenTheFolderCannotBeWritten_StillAnswersWithTheDefaults() {
    using var scratch = new ScratchFolder("settings-unwritable");
    var blocker = Path.Combine(scratch.Directory.FullName, "config");
    File.WriteAllText(blocker, "a file where the settings folder would have to be");

    var store = _UserStore(scratch);

    Assert.That(store.Load(), Is.EqualTo(new ViewerSettings()));
    Assert.That(store.Save(new ViewerSettings()), Is.False);
  }
}
