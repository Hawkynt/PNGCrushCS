using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crush.Viewer;

/// <summary>What the viewer remembers between runs: the window, the panes and the browsing choices.</summary>
/// <remarks>
/// Every member has a default that is what a first run shows, so a file written by an older viewer,
/// one missing members, or no file at all all read as a complete set. Values out of range are pulled
/// back in by <see cref="Sanitised"/> rather than refused: a hand-edited file with one bad number
/// keeps the rest of what it says. The properties have setters rather than <c>init</c> accessors on
/// purpose: the generated reader sets init-only properties through an object initializer, which
/// gives a member the file leaves out its type's default instead of the one declared here.
/// </remarks>
internal sealed record ViewerSettings {

  internal const int MinimumWindowWidth = 720;
  internal const int MinimumWindowHeight = 520;
  internal const int MinimumBrowserWidth = 160;
  private const int _MAXIMUM_WINDOW_EDGE = 32768;
  private const int _MINIMUM_SLIDESHOW_SECONDS = 1;
  private const int _MAXIMUM_SLIDESHOW_SECONDS = 600;

  /// <summary>The window's client width when it is neither maximised nor full screen.</summary>
  public int WindowWidth { get; set; } = 1280;

  /// <summary>The window's client height when it is neither maximised nor full screen.</summary>
  public int WindowHeight { get; set; } = 820;

  /// <summary>Whether the window was maximised when it was closed.</summary>
  public bool Maximized { get; set; }

  /// <summary>The width of the thumbnail browser down the left-hand side.</summary>
  public int BrowserWidth { get; set; } = 270;

  /// <summary>Whether the thumbnail browser is shown.</summary>
  public bool ShowThumbnails { get; set; } = true;

  /// <summary>Whether walking past the last picture goes on at the first.</summary>
  public bool WrapAround { get; set; }

  /// <summary>How long the slideshow shows each picture, offered again the next time it is started.</summary>
  public int SlideshowSeconds { get; set; } = 3;

  /// <summary>The folder last browsed; where the open dialogs start when nothing is open yet.</summary>
  public string? LastFolder { get; set; }

  /// <summary>The same settings with every value pulled into the range the viewer can use.</summary>
  internal ViewerSettings Sanitised() => this with {
    WindowWidth = Math.Clamp(this.WindowWidth, MinimumWindowWidth, _MAXIMUM_WINDOW_EDGE),
    WindowHeight = Math.Clamp(this.WindowHeight, MinimumWindowHeight, _MAXIMUM_WINDOW_EDGE),
    BrowserWidth = Math.Clamp(this.BrowserWidth, MinimumBrowserWidth, _MAXIMUM_WINDOW_EDGE),
    SlideshowSeconds = Math.Clamp(this.SlideshowSeconds, _MINIMUM_SLIDESHOW_SECONDS, _MAXIMUM_SLIDESHOW_SECONDS),
    LastFolder = string.IsNullOrWhiteSpace(this.LastFolder) ? null : this.LastFolder,
  };
}

/// <summary>The settings file's JSON, written at build time so nothing is looked up by reflection.</summary>
[JsonSourceGenerationOptions(
  WriteIndented = true,
  PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
  ReadCommentHandling = JsonCommentHandling.Skip,
  AllowTrailingCommas = true,
  NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(ViewerSettings))]
internal sealed partial class ViewerSettingsJson : JsonSerializerContext;

/// <summary>The operating systems whose conventions decide where the settings live.</summary>
internal enum SettingsPlatform {
  Linux,
  Windows,
  MacOS,
}

/// <summary>Finds, reads and writes the viewer's settings file.</summary>
/// <remarks>
/// <para>
/// The viewer is one executable that is meant to be carried around, so it looks next to itself
/// first: when <see cref="PortableFileName"/> or a file called <see cref="PortableMarker"/> sits in
/// the executable's folder, the settings are kept there and nothing is written anywhere else.
/// Otherwise they go where the platform keeps a user's application settings:
/// <c>$XDG_CONFIG_HOME/CrushViewer</c> (or <c>~/.config/CrushViewer</c>) on Linux,
/// <c>%APPDATA%\CrushViewer</c> on Windows and <c>~/Library/Application Support/CrushViewer</c> on
/// macOS. The thumbnail cache is not settings and stays in the user's cache directory either way.
/// </para>
/// <para>
/// Nothing here may stop the viewer from starting. A missing file is written with the defaults; a
/// file that does not parse is moved aside to <c>.corrupt</c> and replaced with the defaults; a
/// folder that cannot be written to leaves the viewer running on the defaults in memory.
/// </para>
/// </remarks>
internal sealed class ViewerSettingsStore {

  /// <summary>The marker file that makes the executable's folder the settings folder.</summary>
  internal const string PortableMarker = "portable";

  /// <summary>The settings file's name when it sits next to the executable.</summary>
  internal const string PortableFileName = "CrushViewer.settings.json";

  /// <summary>The settings file's name inside the per-user settings folder.</summary>
  internal const string FileName = "settings.json";

  /// <summary>The per-user settings folder's name.</summary>
  internal const string FolderName = "CrushViewer";

  /// <summary>The suffix a settings file that could not be read is renamed with.</summary>
  internal const string CorruptSuffix = ".corrupt";

  private ViewerSettingsStore(string path, bool isPortable) {
    this.FilePath = path;
    this.IsPortable = isPortable;
  }

  /// <summary>The settings file this store reads and writes.</summary>
  internal string FilePath { get; }

  /// <summary>Whether the settings are kept next to the executable.</summary>
  internal bool IsPortable { get; }

  /// <summary>The store for this run of the viewer, on the platform it runs on.</summary>
  internal static ViewerSettingsStore ForThisProgram()
    => Locate(
      AppContext.BaseDirectory,
      OperatingSystem.IsWindows() ? SettingsPlatform.Windows
      : OperatingSystem.IsMacOS() ? SettingsPlatform.MacOS
      : SettingsPlatform.Linux,
      Environment.GetEnvironmentVariable,
      Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
      Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

  /// <summary>Decides where the settings live, from everything that decides it.</summary>
  /// <param name="programDirectory">The folder the executable is in.</param>
  /// <param name="platform">Whose conventions apply.</param>
  /// <param name="environment">Reads an environment variable; null when it is not set.</param>
  /// <param name="home">The user's home folder.</param>
  /// <param name="applicationData">The roaming application-data folder, used on Windows.</param>
  internal static ViewerSettingsStore Locate(
    string programDirectory,
    SettingsPlatform platform,
    Func<string, string?> environment,
    string home,
    string applicationData) {
    if (!string.IsNullOrEmpty(programDirectory)) {
      var portable = Path.Combine(programDirectory, PortableFileName);
      if (File.Exists(portable) || File.Exists(Path.Combine(programDirectory, PortableMarker)))
        return new(portable, true);
    }

    var folder = platform switch {
      SettingsPlatform.Windows => !string.IsNullOrEmpty(applicationData)
        ? applicationData
        : Path.Combine(home, "AppData", "Roaming"),
      SettingsPlatform.MacOS => Path.Combine(home, "Library", "Application Support"),
      _ => environment("XDG_CONFIG_HOME") is { Length: > 0 } xdg && Path.IsPathRooted(xdg)
        ? xdg
        : Path.Combine(home, ".config"),
    };

    return new(Path.Combine(folder, FolderName, FileName), false);
  }

  /// <summary>Reads the settings, writing the defaults first when there are none to read.</summary>
  /// <remarks>Never throws: whatever goes wrong, the answer is a usable set of settings.</remarks>
  internal ViewerSettings Load() {
    byte[] bytes;
    try {
      if (!File.Exists(this.FilePath)) {
        var defaults = new ViewerSettings();
        this.Save(defaults);
        return defaults;
      }

      bytes = File.ReadAllBytes(this.FilePath);
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      return new();
    }

    try {
      if (JsonSerializer.Deserialize(bytes, ViewerSettingsJson.Default.ViewerSettings) is { } settings)
        return settings.Sanitised();
    } catch (JsonException) {
      // Falls through to replacing the file; a "null" document lands there too.
    }

    this._SetAside();
    var replacement = new ViewerSettings();
    this.Save(replacement);
    return replacement;
  }

  /// <summary>Writes the settings; false when they could not be written.</summary>
  /// <remarks>
  /// The file is written under a temporary name and moved into place, so a viewer that dies halfway
  /// through leaves the previous settings rather than half of the new ones.
  /// </remarks>
  internal bool Save(ViewerSettings settings) {
    var temporary = this.FilePath + ".tmp";
    try {
      Directory.CreateDirectory(Path.GetDirectoryName(this.FilePath)!);
      File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(settings.Sanitised(), ViewerSettingsJson.Default.ViewerSettings));
      File.Move(temporary, this.FilePath, true);
      return true;
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      try {
        File.Delete(temporary);
      } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) {
        // Nothing more can be done about a folder that refuses both.
      }

      return false;
    }
  }

  /// <summary>Keeps an unreadable file for whoever wants to see what was in it.</summary>
  private void _SetAside() {
    try {
      File.Move(this.FilePath, this.FilePath + CorruptSuffix, true);
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // Save overwrites it in place instead.
    }
  }
}
