using System;
using System.Drawing;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.NativeForms;
using Hawkynt.NativeForms.Backends;
using Hawkynt.NativeForms.Backends.Gtk;
using Hawkynt.NativeForms.Backends.MacOS;
using Hawkynt.NativeForms.Backends.Windows;

namespace Crush.Viewer;

internal static class Program {

  [STAThread]
  public static int Main(string[] args) {
    _UseInvariantCultureWithoutIcu();
    BackendRegistry.Register(new Win32Backend());
    BackendRegistry.Register(new GtkBackend());
    BackendRegistry.Register(new CocoaBackend());

    var options = ViewerLaunchOptions.Parse(args);

    // Browsing a folder allocates large pictures on a dozen threads at once, and a blocking full
    // collection then holds the window's thread along with every other. In this mode the collector
    // does its full collections in the background and blocks only when memory runs short.
    GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
    if (options.ScreenshotPath == null && Array.IndexOf(args, "--screenshot") >= 0) {
      Console.Error.WriteLine("--screenshot needs a usable file path to write the picture to.");
      return 2;
    }

    // The toolkit ships a macOS package for completeness whose every entry point throws, so on macOS
    // there is nothing to put on screen. Saying so and leaving is the honest answer; resolving a
    // backend that reports itself unsupported and building a window on it only moves the failure.
    IPlatformBackend backend;
    try {
      backend = BackendRegistry.Resolve();
      if (!backend.IsSupported)
        return _NoBackend($"the {backend.Name} backend reports this platform as unsupported", options);
    } catch (Exception ex) {
      return _NoBackend(ex.Message, options);
    }

    try {
      return options.ScreenshotPath != null
        ? _RunScreenshot(backend, options)
        : _RunInteractive(backend, options);
    } catch (PlatformNotSupportedException ex) {
      // A backend may call itself supported and still refuse to make anything: the macOS package
      // answers every call this way. The refusal arrives at the first widget, not at Resolve.
      return _NoBackend(ex.Message, options);
    }
  }

  /// <summary>Runs without culture data rather than not at all on a Linux machine that has no ICU.</summary>
  /// <remarks>
  /// <para>
  /// The runtime takes its culture data from the system's ICU on Linux and refuses to start without
  /// it unless invariant mode was asked for. The viewer ships as one executable meant to run on any
  /// desktop, and a minimal one may not carry ICU; showing sizes with a decimal point rather than the
  /// local decimal comma is a far smaller loss than not opening. Where ICU is present nothing
  /// changes.
  /// </para>
  /// <para>
  /// This has to run before anything touches a culture, because the runtime decides the mode once,
  /// on first use. The probe mirrors the runtime's own: an explicit CLR_ICU_VERSION_OVERRIDE is the
  /// only version it will load, otherwise the unversioned name and then the major versions it knows.
  /// Windows and macOS always have ICU (or NLS) and are left alone.
  /// </para>
  /// </remarks>
  private static void _UseInvariantCultureWithoutIcu() {
    if (!OperatingSystem.IsLinux() && !OperatingSystem.IsFreeBSD())
      return;

    if (AppContext.TryGetSwitch("System.Globalization.Invariant", out var invariant) && invariant)
      return;

    if (Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") is { } variable
        && (variable == "1" || variable.Equals("true", StringComparison.OrdinalIgnoreCase)))
      return;

    if (!_HasIcu())
      AppContext.SetSwitch("System.Globalization.Invariant", true);
  }

  private static bool _HasIcu() {
    var pinned = Environment.GetEnvironmentVariable("CLR_ICU_VERSION_OVERRIDE");
    if (!string.IsNullOrEmpty(pinned))
      return _CanLoad($"libicuuc.so.{pinned}") || _CanLoad($"libicuuc.so.{pinned.Split('.')[0]}");

    if (_CanLoad("libicuuc.so"))
      return true;

    // The runtime accepts 50 to 255. Today's distributions carry a version in the seventies, so the
    // two-digit range is walked first and newest first, which stops after a handful of attempts.
    for (var major = 99; major >= 50; --major)
      if (_CanLoad($"libicuuc.so.{major}"))
        return true;

    for (var major = 100; major <= 255; ++major)
      if (_CanLoad($"libicuuc.so.{major}"))
        return true;

    return false;
  }

  private static bool _CanLoad(string library) {
    if (!NativeLibrary.TryLoad(library, out var handle))
      return false;

    NativeLibrary.Free(handle);
    return true;
  }

  private static int _NoBackend(string reason, ViewerLaunchOptions options) {
    Console.Error.WriteLine($"No user-interface backend supports this platform: {reason}.");
    if (!options.SmokeTest)
      return 3;

    // A start-up check cannot demand a window where no backend can make one. It has still proved
    // that the application starts, reads its command line and exits cleanly, which is what it is for.
    Console.Error.WriteLine("Start-up check passed without a window; nothing was drawn.");
    return 0;
  }

  private static int _RunInteractive(IPlatformBackend backend, ViewerLaunchOptions options) {
    if (options.Benchmark)
      return _RunBenchmark(backend, options);

    // Only a window somebody uses remembers anything: the settings are read (and written with the
    // defaults on a first run) here, never for a capture or a benchmark, which must start the same
    // way every time whatever the last interactive session left behind.
    var shell = new ViewerShell(backend, ViewerSettingsStore.ForThisProgram());
    _SelectTab(shell, options);
    if (options.InitialPath != null)
      shell.Load += (_, _) => shell.OpenPath(options.InitialPath);

    if (options.SmokeTest)
      _CloseAfter(shell, 400);

    Application.Run(shell, backend);
    return 0;
  }

  /// <summary>Times browsing the folder the command line named, in the real window, and closes.</summary>
  private static int _RunBenchmark(IPlatformBackend backend, ViewerLaunchOptions options) {
    if (options.InitialPath == null || !Directory.Exists(options.InitialPath)) {
      Console.Error.WriteLine("--benchmark needs a folder of pictures to browse.");
      return 2;
    }

    var shell = new ViewerShell(backend);
    ViewerBenchmark.Attach(shell, new(options.InitialPath), report => {
      if (options.ReportPath != null)
        File.WriteAllText(options.ReportPath, report);

      shell.Close();
    });

    Application.Run(shell, backend);
    return 0;
  }

  private static int _RunScreenshot(IPlatformBackend backend, ViewerLaunchOptions options) {
    if (!WindowCapture.IsSupported) {
      Console.Error.WriteLine(WindowCapture.UnsupportedReason);
      return 4;
    }

    DirectoryInfo? fixture = null;
    var status = 5;
    try {
      var path = options.InitialPath;
      if (path == null) {
        fixture = _CreateScreenshotFixture();
        path = fixture.FullName;
      }

      var shell = new ViewerShell(backend);
      if (!_SelectTab(shell, options))
        return 2;

      if (options.Command != null && !ViewerShell.KnowsCommand(options.Command)) {
        Console.Error.WriteLine(
          $"--command '{options.Command}' names no pixel command; they are Resample, {string.Join(", ", Array.ConvertAll(PixelCommands.All, c => c.Text.TrimEnd('…')))}.");
        return 2;
      }

      _FitToScreen(shell);
      var opened = path;
      shell.Load += (_, _) => shell.OpenPath(opened);

      // Run once the picture is on the canvas, which is after Load now that pictures are decoded off
      // the window's thread, and posted: a command with settings opens a modal dialog, and a modal
      // loop started from inside the window's own event never gets to paint.
      Action? atFirstPicture = options.Command is { } command
        ? () => shell.RunCommand(command, options.CommandWithoutAsking)
        : options.RedEyeArea is { } eye
          ? () => shell.ReduceRedEye(eye)
          : null;
      if (atFirstPicture != null) {
        void OnShown(int _) {
          shell.PictureShown -= OnShown;
          shell.BeginInvoke(atFirstPicture);
        }

        shell.PictureShown += OnShown;
      }

      // The window has to be mapped and painted before the screen holds anything worth reading, and
      // the thumbnail decoder needs a moment to fill the browser, so the capture waits rather than
      // firing from Load. How long that takes is not something to guess at once: a capture that
      // comes back empty is tried again before it is called a failure. A command still running in
      // the background is waited for the same way, so the capture shows its result.
      var attempts = 0;
      var timer = new Timer { Interval = _CAPTURE_DELAY_MS };
      timer.Tick += (_, _) => {
        ++attempts;
        var last = attempts >= _CAPTURE_ATTEMPTS;
        if (shell.IsBusy && !last)
          return;

        var dialog = shell.OpenDialog;
        var captured = dialog != null
          ? _Capture(dialog, options.ScreenshotPath!, reportFailure: last)
          : _Capture(shell, options.ScreenshotPath!, reportFailure: last);
        if (!captured && !last)
          return;

        timer.Stop();
        status = captured ? 0 : 5;
        if (dialog != null) {
          // The window is closed from its own loop once the dialog's has ended; closing it from
          // inside the dialog's loop would leave that loop running over a closed owner.
          dialog.DialogResult = DialogResult.Cancel;
          shell.BeginInvoke(shell.Close);
          return;
        }

        shell.Close();
      };
      timer.Start();

      Application.Run(shell, backend);
      return status;
    } catch (Exception ex) {
      Console.Error.WriteLine($"The viewer could not be captured: {ex.Message}");
      return 5;
    } finally {
      if (fixture != null)
        try {
          fixture.Delete(true);
        } catch (IOException) {
          // A leftover folder under the temporary directory is not worth failing the run over.
        }
    }
  }

  /// <summary>Parks the window at the corner of the screen and keeps it inside it.</summary>
  /// <remarks>
  /// The capture reads the screen, so anything hanging off it is not there to be read. Capture
  /// machines are small — a 1024x768 session is normal — and the viewer's default window is larger
  /// than that, so it is sized down for the shot rather than photographed in pieces.
  /// </remarks>
  private static void _FitToScreen(Form shell) {
    var screen = WindowCapture.ScreenSize;
    if (screen.Width < 1 || screen.Height < 1)
      return;

    shell.StartPosition = FormStartPosition.Manual;
    shell.ClientSize = new(
      Math.Min(shell.ClientSize.Width, screen.Width),
      Math.Min(shell.ClientSize.Height, Math.Max(240, screen.Height - _TITLE_BAR_ALLOWANCE)));
    shell.Location = new(0, 0);
  }

  private const int _TITLE_BAR_ALLOWANCE = 48;
  private const int _CAPTURE_DELAY_MS = 1500;
  private const int _CAPTURE_ATTEMPTS = 6;

  private static bool _Capture(Form shell, string path, bool reportFailure) {
    var origin = shell.PointToScreen(new Point(0, 0));
    var size = shell.ClientSize;
    var captured = WindowCapture.Capture(origin.X, origin.Y, size.Width, size.Height);
    if (captured == null) {
      if (reportFailure)
        Console.Error.WriteLine(
          $"No pixels came back for {size.Width} x {size.Height} at {origin.X},{origin.Y}: either the platform "
          + "refused the read, or the window in front there belongs to another application.");
      return false;
    }

    // A capture that reads one flat colour caught the desktop behind the window, or a window that
    // never painted. Writing it anyway would leave a screenshot job that looks green and produces a
    // black rectangle, which is worse than a job that says it failed.
    if (WindowCapture.IsBlank(captured)) {
      if (reportFailure)
        Console.Error.WriteLine($"The capture at {origin.X},{origin.Y} ({size.Width} x {size.Height}) is one flat colour; the viewer window was not on screen there.");
      return false;
    }

    var target = new FileInfo(Path.GetFullPath(path));
    target.Directory?.Create();
    if (FormatRegistry.Write(captured, ImageFormat.Png, target))
      return true;

    Console.Error.WriteLine("The PNG writer refused the captured window.");
    return false;
  }

  /// <summary>Opens the ribbon on the tab the command line named, and says so when it names none.</summary>
  /// <remarks>
  /// A capture of the wrong tab looks exactly like a successful capture, so a name that matches no
  /// tab is an error rather than a quiet fall back to the first.
  /// </remarks>
  private static bool _SelectTab(ViewerShell shell, ViewerLaunchOptions options) {
    if (options.Tab == null || shell.SelectTab(options.Tab))
      return true;

    Console.Error.WriteLine($"--tab '{options.Tab}' names no ribbon tab; the tabs are {string.Join(", ", shell.TabNames)}.");
    return false;
  }

  private static void _CloseAfter(Form form, int milliseconds) {
    // Closing from Load runs before the platform's event loop exists and wedges it; the close has to
    // come from inside the loop.
    var timer = new Timer { Interval = milliseconds };
    timer.Tick += (_, _) => {
      timer.Stop();
      form.Close();
    };
    timer.Start();
  }

  /// <summary>Writes a handful of deterministic pictures so a capture shows a populated window.</summary>
  /// <remarks>
  /// The folder name is fixed because the window shows the path. A random name made every capture
  /// differ from the committed one, so CI committed a fresh screenshot on every pull-request run.
  /// </remarks>
  private static DirectoryInfo _CreateScreenshotFixture() {
    var folder = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "crush-viewer-screenshot"));
    if (folder.Exists)
      folder.Delete(true);

    folder.Create();

    (string Name, int Width, int Height, int Tile)[] plan = [
      ("01-gradient.png", 960, 540, 80),
      ("02-checker.png", 480, 480, 32),
      ("03-bands.png", 640, 400, 16),
      ("04-corner.png", 512, 288, 64),
      ("05-fine.png", 400, 400, 8),
      ("06-wide.png", 800, 300, 40),
    ];

    foreach (var (name, width, height, tile) in plan) {
      var image = _Fixture(width, height, tile);
      if (!FormatRegistry.Write(image, ImageFormat.Png, new FileInfo(Path.Combine(folder.FullName, name))))
        throw new InvalidOperationException("The PNG writer could not create the screenshot fixture.");
    }

    return folder;
  }

  private static RawImage _Fixture(int width, int height, int tile) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = (y * width + x) * 4;
        var checker = (x / tile + y / tile) & 1;
        var fx = x / (double)(width - 1);
        var fy = y / (double)(height - 1);
        pixels[i] = (byte)(35 + 150 * fy + checker * 18);
        pixels[i + 1] = (byte)(45 + 145 * fx);
        pixels[i + 2] = (byte)(160 + 70 * (1 - fy));
        pixels[i + 3] = 255;
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = pixels };
  }
}
