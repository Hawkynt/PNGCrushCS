using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text;
using System.Threading.Tasks;
using FileFormat.Core;
using Hawkynt.ColorProcessing.Adapter;
using Hawkynt.FileFormats.Images;
using Hawkynt.ImageProcessing;
using Hawkynt.NativeForms;
using Hawkynt.NativeForms.Backends;
using Hawkynt.NativeForms.Drawing;
using Optimizer.Image;
using ImageRegistry = Hawkynt.FileFormats.Images.FormatRegistry;

namespace Crush.Viewer;

/// <summary>The viewer window: a ribbon, a thumbnail browser, a canvas and an information pane.</summary>
internal sealed class ViewerShell : Form {

  private const int _THUMBNAIL_EDGE = 96;
  private const int _STATUS_HEIGHT = 26;
  private const int _RIBBON_HEIGHT = 148;
  private const string _TITLE = "Crush Viewer";

  /// <summary>How many thumbnails around the shown picture are decoded ahead of the rest.</summary>
  private const int _THUMBNAIL_LOOKAHEAD = 24;

  /// <summary>How often the window looks at the machine's memory and at whether it is minimised or idle.</summary>
  private const int _MEMORY_POLL_MS = 2000;

  /// <summary>How long without walking or scrolling before the pictures not on screen are let go.</summary>
  private const int _IDLE_TRIM_MS = 60_000;

  /// <summary>Freed at once past this, the large-object heap is compacted, so the memory goes back to the system.</summary>
  private const long _COMPACT_AFTER_BYTES = 256L * 1024 * 1024;

  /// <summary>How often the thumbnail list is asked what it shows, so the decoders can follow a scroll.</summary>
  private const int _VISIBILITY_POLL_MS = 40;

  private readonly IPlatformBackend _backend;
  private readonly FolderModel _folder = new();
  private readonly ThumbnailCache? _thumbnailCache;
  private readonly ThumbnailLoader _thumbnailLoader;
  private readonly PictureLoader _pictures;
  private readonly ShortcutTable _shortcuts = new();
  private readonly IconSet _icons = new();

  private readonly Ribbon _ribbon = new() { Dock = DockStyle.Top };
  private readonly StatusStrip _statusBar = new() { Dock = DockStyle.Bottom, Height = _STATUS_HEIGHT };
  private readonly SplitContainer _outer = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
  private readonly SplitContainer _inner = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
  private readonly ListView _browser = new() { Dock = DockStyle.Fill, View = ListViewView.LargeIcon, MultiSelect = false };
  // Thumbnails are pictures, not icon art: on a HiDPI screen the list leaves the enlargement to the
  // platform's smooth filter instead of making a pixel-art (xBRZ) copy of every photograph.
  private readonly ImageList _thumbnails = new(_THUMBNAIL_EDGE) { Scaling = ImageScaling.Smooth };
  private readonly ViewportPanel _viewport = new() { Dock = DockStyle.Fill, MinZoom = 1.0 / 64, MaxZoom = 64 };
  private readonly TextBox _information = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true };
  private readonly Timer _slideshow = new();
  private readonly Timer _playback = new();
  private readonly Timer _visibilityWatch = new() { Interval = _VISIBILITY_POLL_MS };
  private readonly Timer _memoryWatch = new() { Interval = _MEMORY_POLL_MS };

  /// <summary>How many thumbnails the list holds before the ones off screen are let go again.</summary>
  /// <remarks>
  /// A share of the machine's memory (<see cref="MemoryBudget.ThumbnailCount"/>): 3000 of 96 pixels
  /// is a little over 100 MiB of pixels, plus as much again in native images for the ones drawn. Past
  /// that the list is cleared down to what is on screen; the rest come back from the thumbnail cache
  /// when scrolled to, in a fraction of a millisecond each.
  /// </remarks>
  private readonly int _thumbnailCapacity = MemoryBudget.ThumbnailCount(_THUMBNAIL_EDGE);

  /// <summary>When the person last walked or scrolled, in <see cref="Environment.TickCount64"/> milliseconds.</summary>
  private long _lastActivity = Environment.TickCount64;

  /// <summary>Why memory was last trimmed and not yet needed since: 0 not trimmed, 1 idle, 2 minimised.</summary>
  private int _trimmedFor;

  /// <summary>Whether the machine was short of memory at the last look; nothing is then decoded ahead.</summary>
  private bool _memoryShort;

  /// <summary>The page a turn under way will show, or -1 when none is under way.</summary>
  private int _pageWanted = -1;

  /// <summary>Counts page turns and picture changes, so a page decoded for an earlier one is dropped.</summary>
  private int _pageTurn;

  /// <summary>The pages of the file on screen, once they have all been decoded.</summary>
  private readonly PageCache _pageCache = new();

  private readonly ToolStripStatusLabel _statusFormat = new("Ready");
  private readonly ToolStripStatusLabel _statusDimensions = new("");
  private readonly ToolStripStatusLabel _statusBytes = new("");
  private readonly ToolStripStatusLabel _statusPosition = new("") { Spring = true };
  private readonly ToolStripStatusLabel _statusZoom = new("100%");

  private readonly RibbonToggleButton _wrapToggle = new("Wrap around", RibbonItemSize.Small);
  private readonly RibbonToggleButton _slideshowToggle = new("Slideshow", RibbonItemSize.Large);
  private readonly RibbonToggleButton _showBrowser = new("Thumbnails", RibbonItemSize.Small) { Checked = true };
  private readonly RibbonToggleButton _showInformation = new("Information", RibbonItemSize.Small) { Checked = true };
  private readonly RibbonToggleButton _showRulers = new("Rulers", RibbonItemSize.Small);
  private readonly List<(RibbonToggleButton Button, DisplayFilter? Filter)> _filterButtons = [];
  private readonly RibbonButton _save = new("Save", RibbonItemSize.Large);
  private readonly RibbonButton _print = new("Print…", RibbonItemSize.Large);
  private readonly RibbonButton _previousPage = new("Previous page", RibbonItemSize.Small);
  private readonly RibbonButton _nextPage = new("Next page", RibbonItemSize.Small);
  private readonly RibbonButton _extractPages = new("Extract pages…", RibbonItemSize.Small);
  private readonly RibbonButton _redEye = new("Red-eye…", RibbonItemSize.Large);
  private readonly RibbonToggleButton _play = new("Play", RibbonItemSize.Large);
  private readonly RibbonButton _convertVideo = new("Convert video…", RibbonItemSize.Small);

  private IImage? _displayed;
  private bool _displayedOwned;
  private Picture? _shown;
  private int _walkDirection = 1;
  private (int First, int Count) _lastVisible = (-1, -1);
  private int _errorTile = -1;
  private RawImage? _raw;
  private FileInfo? _file;
  private FormatEntry? _entry;
  private VideoDocument? _video;
  private ImageFormat _format = ImageFormat.Unknown;
  private int _page;
  private int _pageCount = 1;
  private double _pixelAspect = 1;
  private bool _edited;
  private DisplayFilter _formatFilter = DisplayFilter.None;
  private DisplayFilter? _filterOverride;
  private string? _notice;
  private bool _suppressBrowserSelection;
  private bool _suppressFilterButtons;
  private ZoomMode _zoomMode = ZoomMode.Fit;
  private double _freeZoom = 1;
  private int _zoomGuard;
  private bool _fullScreen;
  private bool _busy;

  /// <summary>The listing being waited for, counted up per request; 0 when none is.</summary>
  private int _listing;
  private Form? _openDialog;
  private FormBorderStyle _framedBorderStyle;
  private FormWindowState _framedWindowState;

  /// <summary>Where the remembered settings are written back to on closing; null when nothing is kept.</summary>
  private readonly ViewerSettingsStore? _settingsStore;
  private readonly ViewerSettings _settings;

  /// <summary>Builds the window.</summary>
  /// <param name="backend">The toolkit backend that draws it.</param>
  /// <param name="settingsStore">
  /// Where the window's layout and browsing choices are remembered between runs; null for a window
  /// that starts from the defaults and remembers nothing, which is what a capture or a benchmark wants.
  /// </param>
  internal ViewerShell(IPlatformBackend backend, ViewerSettingsStore? settingsStore = null) {
    this._backend = backend;
    this._settingsStore = settingsStore;
    this._settings = settingsStore?.Load() ?? new ViewerSettings();
    this._slideshowSeconds = this._settings.SlideshowSeconds;
    this.Text = _TITLE;
    this.ClientSize = new(this._settings.WindowWidth, this._settings.WindowHeight);
    this.MinimumSize = new(ViewerSettings.MinimumWindowWidth, ViewerSettings.MinimumWindowHeight);
    this.StartPosition = FormStartPosition.CenterScreen;

    this._thumbnailCache = ThumbnailCache.ForCurrentUser();
    this._thumbnailLoader = new(
      _THUMBNAIL_EDGE,
      this._OnThumbnailsDecoded,
      action => this.BeginInvoke(action),
      this._thumbnailCache,
      backgroundAllowed: () => this._pictures?.IsIdle ?? true,
      foregroundBusy: () => this._pictures?.IsForegroundPending ?? false);
    this._pictures = new(raw => ImageBridge.ToImage(this._backend, raw), this._OnPictureLoaded, action => this.BeginInvoke(action));
    this._visibilityWatch.Tick += (_, _) => this._FollowThumbnailScroll();
    this._memoryWatch.Tick += (_, _) => this._WatchMemory();

    // The format registry builds its tables on first use, which takes a second or two. Starting that
    // now means the first folder or picture opened does not wait for it on the window's thread.
    Task.Run(() => FolderModel.ReadableExtensions.Count);
    this._browser.LargeImageList = this._thumbnails;
    this._browser.SelectedIndexChanged += this._OnBrowserSelectionChanged;
    this._viewport.WalkRequested += (_, delta) => this.Walk(delta);
    this._viewport.ZoomChanged += (_, _) => this._OnZoomChanged();
    this._viewport.AreaSelected += (_, area) => this._OnRedEyeArea(area);
    this._slideshow.Tick += (_, _) => this._OnSlideshowTick();
    this._playback.Tick += (_, _) => this._OnPlaybackTick();

    this._BuildRibbon();
    this._BuildBody();
    this._BuildStatusBar();
    this._BuildShortcuts();

    this.Controls.Add(this._ribbon);
    this.Controls.Add(this._statusBar);
    this.Controls.Add(this._outer);
    this.Controls.Add(this._shortcuts.Carrier);

    // The canvas rather than the ribbon, which is what a window otherwise gives its first tab stop
    // to. A focused ribbon claims Left and Right for walking its tabs — the one place the toolkit
    // takes a key before the form-wide table can see it — so the ribbon holds the focus only while
    // somebody is actually using it.
    this.ActiveControl = this._viewport;

    this.Load += (_, _) => {
      this._memoryWatch.Start();
      this._OnLoad();
    };
    this.FormClosing += (_, _) => {
      this._SaveSettings();
      this._listing = -1; // a listing still under way finds nobody to hand its result to
      this._visibilityWatch.Stop();
      this._memoryWatch.Stop();
      this._thumbnailLoader.Cancel();
    };
    this.FormClosed += (_, _) => this._ReleaseImages();
    this._ApplySettings();
    this._UpdateInformation();
    this._UpdateStatus();
  }

  // ============================================================================================
  // Settings
  // ============================================================================================

  /// <summary>Puts the remembered toggles back; the sizes follow once the window is laid out.</summary>
  private void _ApplySettings() {
    this._showBrowser.Checked = this._settings.ShowThumbnails;
    this._outer.Panel1Collapsed = !this._settings.ShowThumbnails;
    this._wrapToggle.Checked = this._settings.WrapAround;
    this._folder.WalkMode = this._settings.WrapAround ? WalkMode.Wrap : WalkMode.Stop;
    if (this._settings.Maximized)
      this.WindowState = FormWindowState.Maximized;
  }

  /// <summary>The folder the open and save dialogs start in.</summary>
  private string _StartFolder
    => this._folder.Folder?.FullName
      ?? (this._settings.LastFolder is { } last && Directory.Exists(last) ? last : "");

  /// <summary>Writes the window's state back, as it was before any full-screen excursion.</summary>
  /// <remarks>
  /// Full screen is not remembered: it is a way of looking at one picture, and a viewer that came up
  /// without its chrome would look broken. The size is taken only from a normal window, because the
  /// size of a maximised one is the screen's and would be the restored size on the next run.
  /// </remarks>
  private void _SaveSettings() {
    if (this._settingsStore == null)
      return;

    var state = this._fullScreen ? this._framedWindowState : this.WindowState;
    var normal = state == FormWindowState.Normal && !this._fullScreen;
    this._settingsStore.Save(this._settings with {
      WindowWidth = normal ? this.ClientSize.Width : this._settings.WindowWidth,
      WindowHeight = normal ? this.ClientSize.Height : this._settings.WindowHeight,
      Maximized = state == FormWindowState.Maximized,
      BrowserWidth = this._showBrowser.Checked && !this._fullScreen ? this._outer.SplitterDistance : this._settings.BrowserWidth,
      ShowThumbnails = this._showBrowser.Checked,
      WrapAround = this._wrapToggle.Checked,
      SlideshowSeconds = this._slideshowSeconds,
      LastFolder = this._folder.Folder?.FullName ?? this._settings.LastFolder,
    });
  }

  // ============================================================================================
  // Chrome
  // ============================================================================================

  /// <summary>Lays the commands out in six tabs, by what a command does to or with the picture.</summary>
  /// <remarks>
  /// <para>
  /// The split is the one an image application is expected to have: the file and the pictures around
  /// it, then how this one is being looked at and shaped, then colour, then size, then repairs, then
  /// effects. Walking the folder and paging through a document both live on File rather than on a tab
  /// of their own, because both are about which picture is on screen rather than about the picture —
  /// the same reason the thumbnail browser's toggle sits next to them instead of next to the other
  /// pane toggles on View.
  /// </para>
  /// <para>
  /// Geometry is on View with the zoom for the same reason the other way round: rotating, mirroring,
  /// cropping, adding a margin and letterboxing all change where the picture's own pixels sit in the
  /// frame, and somebody who has just turned a photograph upright reaches for the fit button next.
  /// Resizing is not there but on its own tab, because that one resamples and the resampler is a
  /// choice in its own right.
  /// </para>
  /// </remarks>
  private void _BuildRibbon() {
    this._ribbon.Tabs.Add(this._BuildFileTab());
    this._ribbon.Tabs.Add(this._BuildViewTab());
    this._ribbon.Tabs.Add(this._BuildColourTab());
    this._ribbon.Tabs.Add(this._BuildResizeTab());
    this._ribbon.Tabs.Add(this._BuildCorrectionsTab());
    this._ribbon.Tabs.Add(this._BuildEffectsTab());
    this._ribbon.SelectedIndex = 0;
    this._ribbon.PreferredHeightChanged += (_, _) => this._SizeRibbon();
    this._SizeRibbon();

    this._ribbon.QuickAccessItems.Add(this._Button("Open", () => this._OpenPicturePicker(), icon: "folder_image"));
    this._ribbon.QuickAccessItems.Add(this._Button("Previous", () => this.Walk(-1), icon: "resultset_previous"));
    this._ribbon.QuickAccessItems.Add(this._Button("Next", () => this.Walk(1), icon: "resultset_next"));
  }

  private RibbonTab _BuildFileTab() {
    var tab = new RibbonTab("File");

    var open = new RibbonGroup("Open");
    open.Items.Add(this._Button("Picture…", this._OpenPicturePicker, RibbonItemSize.Large, "document-open"));
    open.Items.Add(this._Button("Folder…", this._OpenFolderPicker, RibbonItemSize.Large, "document-open-folder"));
    tab.Groups.Add(open);

    var browse = new RibbonGroup("Browse");
    this._icons.Apply(this._slideshowToggle, "media-playback-start", RibbonItemSize.Large);
    this._slideshowToggle.ToolTipText = "Steps through the folder on a timer, at a rate it asks for.";
    this._slideshowToggle.CheckedChanged += (_, _) => this._ToggleSlideshow();
    browse.Items.Add(this._slideshowToggle);

    this._icons.Apply(this._showBrowser, "application_view_gallery");
    this._showBrowser.ToolTipText = "Shows or hides the thumbnails of the folder down the left-hand side.";
    this._showBrowser.CheckedChanged += (_, _) => this._outer.Panel1Collapsed = !this._showBrowser.Checked;
    browse.Items.Add(this._showBrowser);

    this._icons.Apply(this._wrapToggle, "media-playlist-repeat");
    this._wrapToggle.ToolTipText = "On: the last picture is followed by the first. Off: walking stops at the ends.";
    this._wrapToggle.CheckedChanged += (_, _) => {
      this._folder.WalkMode = this._wrapToggle.Checked ? WalkMode.Wrap : WalkMode.Stop;
      this._UpdateStatus();
    };
    browse.Items.Add(this._wrapToggle);

    browse.Items.Add(this._Button("First", () => this._OpenIndex(0), RibbonItemSize.Small, "resultset_first"));
    browse.Items.Add(this._Button("Previous", () => this.Walk(-1), RibbonItemSize.Small, "resultset_previous"));
    browse.Items.Add(this._Button("Next", () => this.Walk(1), RibbonItemSize.Small, "resultset_next"));
    browse.Items.Add(this._Button("Last", () => this._OpenIndex(this._folder.Files.Count - 1), RibbonItemSize.Small, "resultset_last"));
    tab.Groups.Add(browse);

    var pages = new RibbonGroup("Pages");
    this._icons.Apply(this._previousPage, "go-previous-view-page");
    this._icons.Apply(this._nextPage, "go-next-view-page");
    this._previousPage.Click += (_, _) => this._GoPage(-1);
    this._nextPage.Click += (_, _) => this._GoPage(1);
    pages.Items.Add(this._previousPage);
    pages.Items.Add(this._nextPage);

    this._icons.Apply(this._extractPages, "split");
    this._extractPages.ToolTipText = "Writes every page of this file into its own picture file.";
    this._extractPages.Click += (_, _) => this._ExtractPages();
    pages.Items.Add(this._extractPages);

    var assemble = new RibbonButton("Assemble pages…", RibbonItemSize.Small) {
      Enabled = false,
      ToolTipText = PageService.AssemblyUnavailable,
    };
    this._icons.Apply(assemble, "merge");
    pages.Items.Add(assemble);
    tab.Groups.Add(pages);

    var video = new RibbonGroup("Video");
    this._icons.Apply(this._play, "media-playback-start", RibbonItemSize.Large);
    this._play.ToolTipText = "Plays the video at its own frame rate; the page buttons step a frame at a time.";
    this._play.CheckedChanged += (_, _) => this._TogglePlayback();
    video.Items.Add(this._play);
    this._icons.Apply(this._convertVideo, "document-export");
    this._convertVideo.ToolTipText = "Writes the whole video into another container, keeping or re-encoding its codec.";
    this._convertVideo.Click += (_, _) => this._ConvertVideo();
    video.Items.Add(this._convertVideo);
    tab.Groups.Add(video);

    var save = new RibbonGroup("Save");
    this._save.ToolTipText = "Writes the edited picture back over the file it came from.";
    this._save.Click += (_, _) => this._Save();
    this._icons.Apply(this._save, "document-save", RibbonItemSize.Large);
    save.Items.Add(this._save);
    save.Items.Add(this._Button("Save as…", this._SaveAs, RibbonItemSize.Small, "document-save-as"));
    tab.Groups.Add(save);

    var convert = new RibbonGroup("Convert");
    convert.Items.Add(this._Button("One file…", this._ConvertCurrent, RibbonItemSize.Small, "document-export"));
    convert.Items.Add(this._Button("Whole folder…", this._ConvertFolder, RibbonItemSize.Small, "folder-sync"));
    tab.Groups.Add(convert);

    var devices = new RibbonGroup("Print and scan");
    this._icons.Apply(this._print, "document-print", RibbonItemSize.Large);
    this._print.ToolTipText = PrintService.Unavailable
      ?? "Writes the picture as a PDF with this suite's own writer and hands it to the platform to print.";
    this._print.Click += (_, _) => this._Print();
    devices.Items.Add(this._print);

    var acquire = new RibbonButton("Scan…", RibbonItemSize.Large) {
      Enabled = false,
      ToolTipText = PlannedCommands.AcquireUnavailable,
    };
    this._icons.Apply(acquire, "scanner", RibbonItemSize.Large);
    devices.Items.Add(acquire);
    tab.Groups.Add(devices);

    var about = new RibbonGroup("Help");
    about.Items.Add(this._Button("About", this._About, RibbonItemSize.Small, "help"));
    tab.Groups.Add(about);

    this._UpdatePageButtons();
    return tab;
  }

  /// <remarks>
  /// The three signal standards among the display filters go without artwork on purpose: no icon set
  /// draws NTSC, S-Video and PAL as three different things, and one television on all three would be
  /// a picture of the group rather than of the choice.
  /// </remarks>
  private RibbonTab _BuildViewTab() {
    var tab = new RibbonTab("View");

    var zoom = new RibbonGroup("Zoom");
    zoom.Items.Add(this._Button("Fit", this._FitToWindow, RibbonItemSize.Large, "zoom-fit-best"));
    zoom.Items.Add(this._Button("Actual size", this._ActualSize, RibbonItemSize.Small, "zoom-original"));
    zoom.Items.Add(this._Button("Zoom out", () => this._ZoomBy(1 / Math.Sqrt(2)), RibbonItemSize.Small, "zoom_out"));
    zoom.Items.Add(this._Button("Zoom in", () => this._ZoomBy(Math.Sqrt(2)), RibbonItemSize.Small, "zoom_in"));
    tab.Groups.Add(zoom);

    var panes = new RibbonGroup("Panes");
    this._icons.Apply(this._showInformation, "information");
    this._icons.Apply(this._showRulers, "measure");
    this._showInformation.CheckedChanged += (_, _) => this._inner.Panel2Collapsed = !this._showInformation.Checked;
    this._showRulers.CheckedChanged += (_, _) => this._viewport.ShowRulers = this._showRulers.Checked;
    panes.Items.Add(this._showInformation);
    panes.Items.Add(this._showRulers);

    // A plain button rather than a toggle: full screen hides the ribbon, so a checked state nobody
    // can see is state to keep in step for nothing. Escape and F11 both come back out.
    panes.Items.Add(this._Button("Full screen", this._ToggleFullScreen, RibbonItemSize.Small, "view-fullscreen"));
    panes.Items.Add(this._Button("Clear thumbnail cache", this._ClearThumbnailCache));
    tab.Groups.Add(panes);

    var rotate = new RibbonGroup("Rotate");
    rotate.Items.Add(this._Button("Right", () => this._Apply(i => ImageTransformer.Rotate(i, RotateAngle.CW90)), RibbonItemSize.Small, "arrow_rotate_clockwise"));
    rotate.Items.Add(this._Button("Left", () => this._Apply(i => ImageTransformer.Rotate(i, RotateAngle.CW270)), RibbonItemSize.Small, "arrow_rotate_anticlockwise"));
    rotate.Items.Add(this._Button("Half turn", () => this._Apply(i => ImageTransformer.Rotate(i, RotateAngle.CW180)), RibbonItemSize.Small, "transform_rotate_180"));
    tab.Groups.Add(rotate);

    var mirror = new RibbonGroup("Mirror");
    mirror.Items.Add(this._Button("Horizontally", () => this._Apply(i => ImageTransformer.Flip(i, FlipDirection.Horizontal)), RibbonItemSize.Small, "shape_flip_horizontal"));
    mirror.Items.Add(this._Button("Vertically", () => this._Apply(i => ImageTransformer.Flip(i, FlipDirection.Vertical)), RibbonItemSize.Small, "shape_flip_vertical"));
    tab.Groups.Add(mirror);

    var frame = new RibbonGroup("Frame");
    frame.Items.Add(this._Button("Crop…", this._Crop, RibbonItemSize.Large, "transform-crop"));
    frame.Items.Add(this._Button("Margin…", this._Margin, RibbonItemSize.Large, "page-4sides"));
    frame.Items.Add(this._Button("Letterbox…", this._Letterbox, RibbonItemSize.Large, "picture_position"));
    tab.Groups.Add(frame);

    var filters = new RibbonGroup("Display filter");
    this._AddFilterButton(filters, "As the format says", null, "video_mode");
    this._AddFilterButton(filters, "Off", DisplayFilter.None, "television_off");
    this._AddFilterButton(filters, "NTSC composite", DisplayFilter.NtscComposite);
    this._AddFilterButton(filters, "NTSC S-Video", DisplayFilter.NtscSvideo);
    this._AddFilterButton(filters, "PAL", DisplayFilter.Pal);
    this._filterButtons[0].Button.Checked = true;
    tab.Groups.Add(filters);

    return tab;
  }

  /// <remarks>
  /// Reducing colours sits with Greyscale and Invert as three small buttons rather than on a large
  /// one of its own: a large button's label is one line under its icon, and "Reduce colours…" broke
  /// over two. White balance is the one command here neither library can serve, and says so.
  /// </remarks>
  private RibbonTab _BuildColourTab() {
    var tab = new RibbonTab("Colour");

    var palette = new RibbonGroup("Palette and channels");
    palette.Items.Add(this._Button("Reduce colours…", this._ReduceColours, RibbonItemSize.Small, "color-management"));
    palette.Items.Add(this._Button("Greyscale", () => this._Apply(ImageTransforms.Grayscale), RibbonItemSize.Small, "convert_color_to_gray"));
    palette.Items.Add(this._Button("Invert", () => this._Apply(ImageTransforms.Invert), RibbonItemSize.Small, "film_photo"));
    tab.Groups.Add(palette);

    tab.Groups.Add(this._CommandGroup("Tone", PixelCommands.Tone));
    var colour = this._CommandGroup("Colour", PixelCommands.Colour);
    foreach (var planned in PlannedCommands.Colour)
      colour.Items.Add(this._Planned(planned));
    tab.Groups.Add(colour);

    return tab;
  }

  private RibbonTab _BuildResizeTab() {
    var tab = new RibbonTab("Resize");

    var scale = new RibbonGroup("Scale");
    scale.Items.Add(this._Button("Resize…", this._Resize, RibbonItemSize.Large, "transform-scale"));
    scale.Items.Add(this._Button("Half", () => this._ScaleBy(0.5), RibbonItemSize.Small, "arrow_in"));
    scale.Items.Add(this._Button("Double", () => this._ScaleBy(2), RibbonItemSize.Small, "arrow_out"));
    tab.Groups.Add(scale);

    var resample = new RibbonGroup("Resample");
    var resampleButton = this._Button("Resample…", this._Resample, RibbonItemSize.Small);
    resampleButton.ToolTipText = "Resamples the picture through one of six kernels, to a pixel size, into a box, or to a new density at the same print size.";
    resample.Items.Add(resampleButton);
    resample.Items.Add(this._CommandButton(PixelCommands.Regenerate));
    tab.Groups.Add(resample);

    tab.Groups.Add(this._CommandGroup("Pixel art", PixelCommands.PixelArt));

    return tab;
  }

  private RibbonTab _BuildCorrectionsTab() {
    var tab = new RibbonTab("Corrections");

    var repair = new RibbonGroup("Repair");
    this._redEye.ToolTipText = "Drains the red out of a flash reflection inside an area you drag over the picture, "
      + "leaving the pupil dark. Nothing outside the ellipse that area bounds is touched.";
    this._redEye.Click += (_, _) => this._StartRedEye();
    this._icons.Apply(this._redEye, "eye_red", RibbonItemSize.Large);
    repair.Items.Add(this._redEye);
    foreach (var planned in PlannedCommands.Repair)
      repair.Items.Add(this._Planned(planned));
    tab.Groups.Add(repair);

    tab.Groups.Add(this._CommandGroup("Sharpness", PixelCommands.Sharpness));
    var automatic = this._CommandGroup("Automatic", PixelCommands.Automatic);
    foreach (var planned in PlannedCommands.Automatic)
      automatic.Items.Add(this._Planned(planned));
    tab.Groups.Add(automatic);

    return tab;
  }

  private RibbonTab _BuildEffectsTab() {
    var tab = new RibbonTab("Effects");

    tab.Groups.Add(this._CommandGroup("Blur", PixelCommands.Blur));
    tab.Groups.Add(this._CommandGroup("Stylise", PixelCommands.Stylise));
    tab.Groups.Add(this._CommandGroup("Tint", PixelCommands.Tint));

    return tab;
  }

  private RibbonGroup _CommandGroup(string text, PixelCommand[] commands) {
    var group = new RibbonGroup(text);
    foreach (var command in commands)
      group.Items.Add(this._CommandButton(command));

    return group;
  }

  /// <summary>Builds a pixel command's button: its dialog when it asks for anything, the operation when not.</summary>
  private RibbonButton _CommandButton(PixelCommand command) {
    var button = this._Button(command.Text, () => this.RunCommand(command), RibbonItemSize.Small, command.Icon);
    button.ToolTipText = command.Does;
    return button;
  }

  /// <summary>Builds the button a command no library can serve gets: off, iconed, and explained.</summary>
  private RibbonButton _Planned(PlannedCommand command, RibbonItemSize size = RibbonItemSize.Small) {
    var button = new RibbonButton(command.Text, size) {
      Enabled = false,
      ToolTipText = command.ToolTipText,
    };

    if (command.Icon != null)
      this._icons.Apply(button, command.Icon, size);

    return button;
  }

  private void _AddFilterButton(RibbonGroup group, string text, DisplayFilter? filter, string? icon = null) {
    var button = new RibbonToggleButton(text, RibbonItemSize.Small);
    if (icon != null)
      this._icons.Apply(button, icon);

    button.CheckedChanged += (_, _) => {
      if (this._suppressFilterButtons)
        return;

      // The toolkit's toggle flips on every click, so clicking the filter that is already on would
      // turn it off and leave the whole group unchecked while that filter was still being applied.
      // Exactly one of them is on at all times, which is what makes the group mean anything.
      if (!button.Checked) {
        this._suppressFilterButtons = true;
        button.Checked = true;
        this._suppressFilterButtons = false;
        return;
      }

      this._suppressFilterButtons = true;
      foreach (var (other, _) in this._filterButtons)
        if (!ReferenceEquals(other, button))
          other.Checked = false;
      this._suppressFilterButtons = false;

      this._filterOverride = filter;
      this._Render();
      this._UpdateInformation();
    };

    this._filterButtons.Add((button, filter));
    group.Items.Add(button);
  }

  private void _BuildBody() {
    this._inner.Panel1.Controls.Add(this._viewport);
    this._inner.Panel2.Controls.Add(this._information);
    this._outer.Panel1.Controls.Add(this._browser);
    this._outer.Panel2.Controls.Add(this._inner);
    this._outer.Panel1MinSize = ViewerSettings.MinimumBrowserWidth;
    this._outer.Panel2MinSize = 320;
    this._inner.Panel1MinSize = 240;
    this._inner.Panel2MinSize = 180;
  }

  private void _BuildStatusBar() {
    this._icons.Apply(this._statusFormat, "image");
    this._icons.Apply(this._statusDimensions, "shape_handles");
    this._icons.Apply(this._statusBytes, "disk");
    this._icons.Apply(this._statusPosition, "images");
    this._icons.Apply(this._statusZoom, "magnifier");
    this._statusBar.Items.Add(this._statusFormat);
    this._statusBar.Items.Add(this._statusDimensions);
    this._statusBar.Items.Add(this._statusBytes);
    this._statusBar.Items.Add(this._statusPosition);
    this._statusBar.Items.Add(this._statusZoom);
  }

  /// <summary>The keys a picture viewer is expected to answer to, wherever the focus sits.</summary>
  /// <remarks>
  /// <para>
  /// The bindings are the ones a user of the viewer this replaces reaches for, with two departures
  /// worth naming. PageUp and PageDown walk the folder rather than the pages of a document, because
  /// that is what they do in every picture viewer and almost no picture has a second page; paging
  /// within a file moved onto Control with them. And the toolkit's canvas already answers Control+0
  /// and Control+9 for actual size and fit, so both are bound here too — not for the sake of a
  /// second way to do it, but so that every route to a zoom goes through the one place that records
  /// what kind of zoom it was.
  /// </para>
  /// <para>
  /// Nothing is bound to a bare letter. A viewer that will grow a "go to file" box wants the letters
  /// left alone, and a bare letter swallowed window-wide is the kind of binding that later turns out
  /// to have been eating somebody's typing.
  /// </para>
  /// </remarks>
  private void _BuildShortcuts() {
    this._shortcuts.Bind("Next picture", () => this.Walk(1), Keys.Right, Keys.Space, Keys.PageDown);
    this._shortcuts.Bind("Previous picture", () => this.Walk(-1), Keys.Left, Keys.Back, Keys.PageUp);
    this._shortcuts.Bind("First picture", () => this._OpenIndex(0), Keys.Home);
    this._shortcuts.Bind("Last picture", () => this._OpenIndex(this._folder.Files.Count - 1), Keys.End);

    this._shortcuts.Bind("Next page", () => this._GoPage(1), Keys.Control | Keys.PageDown);
    this._shortcuts.Bind("Previous page", () => this._GoPage(-1), Keys.Control | Keys.PageUp);

    // Every shape a plus and a minus arrive in. The keypad has codes of its own; the number row's
    // plus needs Shift on most layouts, and which key code that leaves behind depends on the
    // platform — Windows reports the physical key and X11 reports the character it produced — so
    // both, with and without Shift, are bound rather than guessed at.
    this._shortcuts.Bind(
      "Zoom in",
      () => this._ZoomBy(Math.Sqrt(2)),
      Keys.Oemplus, Keys.Shift | Keys.Oemplus, Keys.Add, Keys.Shift | Keys.Add);
    this._shortcuts.Bind(
      "Zoom out",
      () => this._ZoomBy(1 / Math.Sqrt(2)),
      Keys.OemMinus, Keys.Shift | Keys.OemMinus, Keys.Subtract, Keys.Shift | Keys.Subtract);
    this._shortcuts.Bind("Fit to window", this._FitToWindow, Keys.Control | Keys.F, Keys.Control | Keys.D9);
    this._shortcuts.Bind("Actual size", this._ActualSize, Keys.Control | Keys.D1, Keys.Control | Keys.D0);

    this._shortcuts.Bind("Thumbnails", () => this._showBrowser.Checked = !this._showBrowser.Checked, Keys.Control | Keys.T);
    this._shortcuts.Bind("Information", () => this._showInformation.Checked = !this._showInformation.Checked, Keys.Control | Keys.I);
    this._shortcuts.Bind("Wrap around", () => this._wrapToggle.Checked = !this._wrapToggle.Checked, Keys.Control | Keys.W);

    this._shortcuts.Bind("Re-read the folder", this._RefreshFolder, Keys.F5);
    this._shortcuts.Bind("Full screen", this._ToggleFullScreen, Keys.F11);
    this._shortcuts.Bind("Leave full screen or stop marking an area", this._Escape, Keys.Escape);

    this._shortcuts.Bind("Open picture", this._OpenPicturePicker, Keys.Control | Keys.O);
    this._shortcuts.Bind("Open folder", this._OpenFolderPicker, Keys.Control | Keys.Shift | Keys.O);
    this._shortcuts.Bind("Save", this._Save, Keys.Control | Keys.S);
    this._shortcuts.Bind("Save as", this._SaveAs, Keys.Control | Keys.Shift | Keys.S);
    this._shortcuts.Bind("Print", this._Print, Keys.Control | Keys.P);
  }

  /// <summary>A ribbon command that hands the keyboard back to the picture when it is done.</summary>
  /// <remarks>
  /// A toolbar that keeps the focus after a click is a toolbar that has quietly taken the arrow keys
  /// away — the ribbon walks its own tabs with them — so every command returns the focus to the
  /// canvas, the same way pressing a button on a toolbar does everywhere else.
  /// </remarks>
  private RibbonButton _Button(string text, Action action, RibbonItemSize size = RibbonItemSize.Small, string? icon = null) {
    var button = new RibbonButton(text, size);
    button.Click += (_, _) => {
      action();
      this._viewport.Focus();
    };

    if (icon != null)
      this._icons.Apply(button, icon, size);

    return button;
  }

  private void _OnLoad() {
    this._outer.SplitterDistance = this._settings.BrowserWidth;
    this._inner.SplitterDistance = Math.Max(320, this._inner.Width - 330);
    this._SizeRibbon();
  }

  /// <summary>
  /// Gives the ribbon a height its groups fit into.
  /// </summary>
  /// <remarks>
  /// The control reports a preferred height of the tab strip alone until it has been given room to
  /// lay its groups out, so asking it first and believing the answer collapses the ribbon to its
  /// tabs. Starting from a height a group row fits into and only growing to what it then asks for
  /// breaks that circle.
  /// </remarks>
  private void _SizeRibbon()
    => this._ribbon.Height = Math.Max(_RIBBON_HEIGHT, this._ribbon.PreferredHeight);

  // ============================================================================================
  // Opening
  // ============================================================================================

  /// <summary>The ribbon's tabs, by the name each shows.</summary>
  internal IEnumerable<string> TabNames => this._ribbon.Tabs.Select(t => t.Text);

  /// <summary>Brings the named ribbon tab to the front; false when no tab has that name.</summary>
  internal bool SelectTab(string name) {
    for (var i = 0; i < this._ribbon.Tabs.Count; ++i)
      if (string.Equals(this._ribbon.Tabs[i].Text, name, StringComparison.OrdinalIgnoreCase)) {
        this._ribbon.SelectedIndex = i;
        return true;
      }

    return false;
  }

  /// <summary>Opens a file or a folder, whichever the path names.</summary>
  internal void OpenPath(string path) {
    if (Directory.Exists(path))
      this.OpenFolder(new(path), null);
    else if (File.Exists(path))
      this.OpenFile(new(path));
  }

  /// <summary>Lists a folder and shows the given picture, or the first one.</summary>
  internal void OpenFolder(DirectoryInfo folder, FileInfo? select) {
    this._notice = $"Listing {folder.Name}…";
    this._UpdateStatus();
    this._ListFolder(folder, select, () => {
      if (this._folder.Index >= 0)
        this._Load(this._folder.Files[this._folder.Index]);
      else if (this._folder.Files.Count > 0)
        this._OpenIndex(0);
    });
  }

  /// <summary>Shows one picture and lists the folder it sits in.</summary>
  internal void OpenFile(FileInfo file) {
    var folder = file.Directory;
    if (folder != null && (this._folder.Folder == null
        || !string.Equals(this._folder.Folder.FullName, folder.FullName, StringComparison.OrdinalIgnoreCase))) {
      // The picture does not wait for its folder: it is shown at once, and the browser fills in
      // around it once the listing is done.
      this._folder.Clear();
      this._RefreshBrowser();
      this._ListFolder(folder, file, null);
    } else {
      this._folder.Select(file);
      this._SyncBrowserSelection();
    }

    this._Load(file);
  }

  /// <summary>
  /// Lists a folder off the window's thread, then takes the listing in, selects
  /// <paramref name="select"/> and runs <paramref name="then"/>.
  /// </summary>
  /// <remarks>
  /// Listing reads every name in the folder and the first kilobyte of every file whose extension
  /// says nothing, to see whether a reader knows it. On a folder of ten thousand files, or one on a
  /// network share, that is long enough to freeze the window, so it runs on the thread pool. Only
  /// the newest request is taken in: a folder opened while another was still being listed wins.
  /// </remarks>
  private void _ListFolder(DirectoryInfo folder, FileInfo? select, Action? then) {
    var generation = ++this._listing;
    Task.Run(() => FolderModel.List(folder)).ContinueWith(listed => {
      var files = listed.IsCompletedSuccessfully ? listed.Result : [];
      try {
        this.BeginInvoke(() => {
          if (generation != this._listing)
            return;

          this._listing = 0;
          if (this._notice != null && this._notice.StartsWith("Listing ", StringComparison.Ordinal))
            this._notice = null;

          this._folder.Assign(folder, files, select);
          this._RefreshBrowser();
          then?.Invoke();
          this._UpdateStatus();
          this.FolderListed?.Invoke();
        });
      } catch (Exception) {
        // The window closed while the folder was being listed.
      }
    }, TaskScheduler.Default);
  }

  private void _OpenPicturePicker() {
    var dialog = new OpenFileDialog {
      Title = "Open picture",
      Filter = _ReadableFilter(),
      InitialDirectory = this._StartFolder,
    };

    if (dialog.ShowDialog() == DialogResult.OK && File.Exists(dialog.FileName))
      this.OpenFile(new(dialog.FileName));
  }

  private void _OpenFolderPicker() {
    var dialog = new FolderBrowserDialog {
      Title = "Open a folder of pictures",
      SelectedPath = this._StartFolder,
    };

    if (dialog.ShowDialog() == DialogResult.OK && Directory.Exists(dialog.SelectedPath))
      this.OpenFolder(new(dialog.SelectedPath), null);
  }

  private void _OpenIndex(int index) {
    if ((uint)index >= (uint)this._folder.Files.Count)
      return;

    this._folder.SelectIndex(index);
    this._SyncBrowserSelection();
    this._thumbnailLoader.Prioritise(index, _THUMBNAIL_LOOKAHEAD);
    this._Load(this._folder.Files[index]);
  }

  /// <summary>Lists the folder again, in case it changed under the window.</summary>
  private void _RefreshFolder() {
    if (this._folder.Folder == null)
      return;

    this._ListFolder(this._folder.Folder, this._folder.Current, () => {
      if (this._folder.Index < 0 && this._folder.Files.Count > 0)
        this._OpenIndex(0);
    });
  }

  private void _ToggleFullScreen() => this._SetFullScreen(!this._fullScreen);

  /// <summary>Backs out of whatever mode the window is in: marking an area first, then full screen.</summary>
  private void _Escape() {
    if (this._viewport.SelectingArea) {
      this._StopRedEye();
      return;
    }

    this._SetFullScreen(false);
  }

  /// <summary>Gives the picture the whole screen, or gives the window its chrome back.</summary>
  /// <remarks>
  /// The chrome is hidden rather than the window merely maximised: a full screen that still shows a
  /// ribbon and a thumbnail strip is not one. The pane toggles are restored from the buttons that own
  /// them rather than from what the panes happened to be doing, so leaving full screen cannot turn a
  /// pane back on that the user had switched off.
  /// </remarks>
  private void _SetFullScreen(bool on) {
    if (on == this._fullScreen)
      return;

    if (on) {
      this._framedBorderStyle = this.FormBorderStyle;
      this._framedWindowState = this.WindowState;
      this._ribbon.Visible = false;
      this._statusBar.Visible = false;
      this._outer.Panel1Collapsed = true;
      this._inner.Panel2Collapsed = true;
      this.FormBorderStyle = FormBorderStyle.None;
      this.WindowState = FormWindowState.Maximized;
    } else {
      this.FormBorderStyle = this._framedBorderStyle;
      this.WindowState = this._framedWindowState;
      this._ribbon.Visible = true;
      this._statusBar.Visible = true;
      this._outer.Panel1Collapsed = !this._showBrowser.Checked;
      this._inner.Panel2Collapsed = !this._showInformation.Checked;
    }

    this._fullScreen = on;
    this._viewport.Focus();
    this._ApplyZoomMode();
  }

  /// <summary>Moves to the neighbouring picture, honouring the wrap setting.</summary>
  internal void Walk(int delta) {
    var next = this._folder.Step(delta);
    if (next < 0 || next == this._folder.Index)
      return;

    this._walkDirection = Math.Sign(delta);

    this._OpenIndex(next);
  }

  /// <summary>Shows a picture: at once when it is ready, otherwise as soon as it is.</summary>
  /// <remarks>
  /// <para>
  /// Decoding happens on the <see cref="PictureLoader"/>'s threads, never on this one. A picture
  /// prefetched while the previous one was being looked at is on screen before this returns; one
  /// that is not is shown by its embedded preview when it has one, and replaced by the full decode
  /// when that lands. In between, the window has no picture to edit or save — the previous one stays
  /// on the canvas so the screen does not flash, but the commands that act on a picture are off —
  /// and the keys keep working, so holding one down walks on instead of queueing behind decodes.
  /// </para>
  /// <para>
  /// Each call also says what to prepare next: the two pictures further along in the direction of
  /// travel and the one behind. A change of direction drops what was queued for the old one.
  /// </para>
  /// </remarks>
  private void _Load(FileInfo file) {
    this._lastActivity = Environment.TickCount64;
    this._pictures.Want(file, this._Neighbours());
    if (this._pictures.TryGet(file) is { } ready) {
      this._Display(ready);
      return;
    }

    this._StopPlayback();
    this._video = null;
    this._file = file;
    this._format = ImageFormat.Unknown;
    this._entry = null;
    this._raw = null;
    this._shown = null;
    this._page = 0;
    this._pageWanted = -1;
    ++this._pageTurn;
    this._pageCache.Clear();
    this._pageCount = 1;
    this._edited = false;
    this._notice = $"Loading {file.Name}…";
    if (this._pictures.TryGetPreview(file) is { } preview)
      this._ShowPreview(preview);

    this._UpdatePageButtons();
    this._UpdateInformation();
    this._UpdateStatus();
  }

  /// <summary>The pictures worth decoding before they are asked for, most likely first.</summary>
  private List<FileInfo> _Neighbours() {
    var result = new List<FileInfo>(3);
    var index = this._folder.Index;
    if (index < 0 || this._memoryShort)
      return result;

    // As many as the pictures' budget holds beside the one on screen, judged by the largest seen.
    var most = MemoryBudget.Neighbours(this._pictures.Capacity, this._pictures.LargestPicture, 3);
    ReadOnlySpan<int> deltas = [this._walkDirection, 2 * this._walkDirection, -this._walkDirection];
    foreach (var delta in deltas[..most]) {
      var next = this._folder.StepFrom(index, delta);
      if (next >= 0 && next != index && !result.Contains(this._folder.Files[next]))
        result.Add(this._folder.Files[next]);
    }

    return result;
  }

  /// <summary>Takes a finished decode, if it is for the picture that is wanted on screen.</summary>
  private void _OnPictureLoaded(Picture picture) {
    if (this._file == null || !string.Equals(picture.File.FullName, this._file.FullName, StringComparison.Ordinal))
      return;

    if (picture.IsPreview) {
      if (this._raw == null)
        this._ShowPreview(picture);
      return;
    }

    if (this._shown == null)
      this._Display(picture);
  }

  /// <summary>Puts a stand-in on the canvas while the picture itself is still being decoded.</summary>
  private void _ShowPreview(Picture preview) {
    if (preview.Prepared is not IImage image)
      return;

    this._SetCanvas(image, owned: false);
    this.PreviewOnScreen = preview;
    this.PreviewShown?.Invoke(this._folder.Index);
  }

  /// <summary>Makes a decoded picture the one the window shows and works on.</summary>
  private void _Display(Picture picture) {
    var file = picture.File;
    if (picture.Raw == null) {
      this._shown = picture;
      this._raw = null;
      this._file = file;
      this._Note($"{file.Name}: {picture.Error}.");
      this.PictureShown?.Invoke(this._folder.Index);
      return;
    }

    try {
      this._StopPlayback();
      this._video = picture.Video;
      this._shown = picture;

      this._file = file;
      this._format = picture.Format;
      this._entry = picture.Entry;
      this._raw = picture.Raw;
      this._page = 0;
      this._pageWanted = -1;
      ++this._pageTurn;
      this._pageCache.Clear();
      this._edited = false;
      this._pageCount = picture.PageCount;
      this._PickVideoMode();
      this._Render();
      this._ApplyZoomMode();
      this._UpdatePageButtons();
      this._UpdateInformation();
      this._notice = null;
      this._UpdateStatus();
    } catch (Exception ex) {
      this._Note($"{file.Name}: {ex.Message}");
    }

    this.PictureShown?.Invoke(this._folder.Index);
  }

  /// <summary>Turns to another page or frame; the page is decoded off the window's thread.</summary>
  /// <remarks>
  /// A page of a scanned document or a frame of a long animation can take a hundred milliseconds or
  /// more to decode, and the window used to wait for it. Now it keeps answering: the decode and the
  /// native image are made on a worker, and presses that arrive meanwhile count on from the page
  /// asked for last, so holding the key turns as many pages as were pressed and shows the last one.
  /// A page that arrives after the picture changed, or after a later turn, is dropped.
  /// </remarks>
  private void _GoPage(int delta) {
    if (this._file == null || this._pageCount < 2)
      return;

    var from = this._pageWanted >= 0 ? this._pageWanted : this._page;
    var page = Math.Clamp(from + delta, 0, this._pageCount - 1);
    if (page == from)
      return;

    this._pageWanted = page;
    var turn = ++this._pageTurn;
    var file = this._file;
    var entry = this._entry;
    var backend = this._backend;
    // The native image can be made on the worker only when nothing changes the pixels on the way to
    // the screen; otherwise the window filters them as it does for any picture.
    var prepare = this._filterOverride == null && entry?.VideoModes is not { Length: > 0 };
    // Short of memory, the pages are read one at a time rather than all kept.
    var pageBudget = this._memoryShort ? 0 : this._pictures.Capacity / 2;
    this._notice = $"Page {page + 1} of {this._pageCount}…";
    this._UpdateStatus();
    Task.Run(() => {
      RawImage? raw = null;
      IImage? image = null;
      string? error = null;
      try {
        raw = this._pageCache.Load(file, entry, page, pageBudget);
        if (raw != null && prepare && turn == System.Threading.Volatile.Read(ref this._pageTurn))
          image = ImageBridge.ToImage(backend, raw);
      } catch (Exception ex) {
        error = ex.Message;
      }

      try {
        this.BeginInvoke(() => this._OnPageLoaded(turn, file, page, raw, image, error));
      } catch (Exception) {
        // The window has gone.
        image?.Dispose();
      }
    });
  }

  /// <summary>Shows a page decoded by <see cref="_GoPage"/>, unless something later made it stale.</summary>
  private void _OnPageLoaded(int turn, FileInfo file, int page, RawImage? raw, IImage? image, string? error) {
    if (turn != this._pageTurn || !ReferenceEquals(file, this._file)) {
      image?.Dispose();
      return;
    }

    this._pageWanted = -1;
    if (raw == null) {
      image?.Dispose();
      this._Note(error != null ? $"Page {page + 1}: {error}" : $"Page {page + 1} could not be decoded.");
      return;
    }

    try {
      this._raw = raw;
      this._page = page;
      this._edited = false;
      this._PickVideoMode();
      if (image != null && this._filterOverride == null && this._formatFilter == DisplayFilter.None && Math.Abs(this._pixelAspect - 1) < 0.001) {
        this._SetCanvas(image, owned: true);
      } else {
        image?.Dispose();
        this._Render();
      }

      this._UpdatePageButtons();
      this._UpdateInformation();
      this._notice = null;
      this._UpdateStatus();
      if (this._video is { UsesVariableFrameDelays: true } video && this._playback.Enabled) {
        this._playback.Stop();
        this._playback.Interval = video.FrameDelayMilliseconds(page);
        this._playback.Start();
      }
    } catch (Exception ex) {
      this._Note($"Page {page + 1}: {ex.Message}");
    }
  }

  // ============================================================================================
  // Browser
  // ============================================================================================

  private void _RefreshBrowser() {
    this._thumbnailLoader.Cancel();
    this._suppressBrowserSelection = true;
    this._browser.Items.Clear();
    this._thumbnails.Clear();
    this._errorTile = -1;

    var items = new ListViewItem[this._folder.Files.Count];
    for (var i = 0; i < items.Length; ++i)
      items[i] = new ListViewItem(this._folder.Files[i].Name) { ImageIndex = -1, Tag = this._folder.Files[i] };
    this._browser.Items.AddRange(items);

    this._browser.SelectedIndex = this._folder.Index;
    this._suppressBrowserSelection = false;

    // What is on screen is said before the decoders start, so the first thing they pick up is a
    // cell somebody is looking at.
    this._lastVisible = (-1, -1);
    this._FollowThumbnailScroll();
    this._thumbnailLoader.Start(this._folder.Files);
    if (this._folder.Index > 0)
      this._thumbnailLoader.Prioritise(this._folder.Index, _THUMBNAIL_LOOKAHEAD);

    this._visibilityWatch.Start();
  }

  /// <summary>Deletes every cached thumbnail and forgets the cache's key, so none of them can be read again.</summary>
  private void _ClearThumbnailCache() {
    if (this._thumbnailCache is not { } cache) {
      this._Note("There is no thumbnail cache to clear.");
      return;
    }

    Task.Run(cache.Clear).ContinueWith(_ => this.BeginInvoke(() => this._Note("Thumbnail cache cleared; its key is forgotten.")));
  }

  private void _SyncBrowserSelection() {
    this._suppressBrowserSelection = true;
    this._browser.SelectedIndex = this._folder.Index;
    this._suppressBrowserSelection = false;
  }

  /// <summary>Tells the decoders which cells are on screen, when that changed since the last look.</summary>
  /// <remarks>
  /// The list raises no event when it scrolls, so it is asked on a short timer; asking costs a few
  /// rectangle calculations. A hidden list shows nothing, and the decoders then work through the
  /// folder in order.
  /// </remarks>
  private void _FollowThumbnailScroll() {
    var visible = this._outer.Panel1Collapsed || !this._browser.Visible ? (0, 0) : this.VisibleThumbnails;
    if (visible == this._lastVisible)
      return;

    this._lastVisible = visible;
    this._lastActivity = Environment.TickCount64;
    this._thumbnailLoader.SetVisible(visible.Item1, visible.Item2);
  }

  /// <summary>Lets go of what is not on screen when the machine runs short, the window is minimised, or nobody has used it for a while.</summary>
  /// <remarks>
  /// Under pressure this happens on every look, and the pictures next to the one on screen are no
  /// longer decoded ahead; minimised or idle it happens once, until the window is used again. What
  /// was let go is decoded again, or read from the thumbnail cache, when it is asked for. The
  /// large-object heap is compacted only when a lot was freed at once: compacting costs a pause, and
  /// pays only when there are big holes to close.
  /// </remarks>
  private void _WatchMemory() {
    var wasShort = this._memoryShort;
    this._memoryShort = MemoryBudget.IsUnderPressure();
    if (this._memoryShort != wasShort && this._file != null)
      // Into a shortage the neighbours stop being wanted, so the trim below can let them go; out
      // of it they are worth decoding again.
      this._pictures.Want(this._file, this._Neighbours());

    if (!this._memoryShort) {
      var reason = this.WindowState == FormWindowState.Minimized ? 2 : Environment.TickCount64 - this._lastActivity > _IDLE_TRIM_MS ? 1 : 0;
      if (reason == 0)
        this._trimmedFor = 0;

      if (reason <= this._trimmedFor)
        return;

      this._trimmedFor = reason;
    }

    var freed = this._pictures.Trim();
    this._pageCache.Clear();
    if (this._memoryShort || this._trimmedFor == 2) {
      var (_, visibleCount) = this.VisibleThumbnails;
      if (this._thumbnails.Count > 2 * visibleCount + 1) {
        freed += 8L * _THUMBNAIL_EDGE * _THUMBNAIL_EDGE * this._thumbnails.Count;
        this._LetGoOfThumbnails();
      }
    }

    if (freed < _COMPACT_AFTER_BYTES)
      return;

    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
  }

  /// <summary>Puts a batch of arrived thumbnails into the list and redraws it once.</summary>
  private void _OnThumbnailsDecoded(IReadOnlyList<ThumbnailResult> arrived) {
    if (this._thumbnails.Count + arrived.Count > this._thumbnailCapacity)
      this._LetGoOfThumbnails();

    // Only the cells that changed and are on screen are redrawn. A batch arriving while the list
    // scrolls used to repaint every cell on screen, each with its picture and its trimmed name, for
    // the sake of a few that had changed — and the off-screen ones need no paint at all. The
    // toolkit gathers the invalidated cells into one region and paints that once.
    var items = this._browser.Items;
    var (first, count) = this.VisibleThumbnails;
    foreach (var (index, pixels) in arrived) {
      if (index >= items.Count)
        continue;

      items[index].ImageIndex = pixels == null ? this._ErrorTile() : this._thumbnails.Add(pixels);
      if (index >= first && index < first + count)
        this._browser.Invalidate(this._browser.GetItemBounds(index));
    }
  }

  /// <summary>Empties the image list and has the decoders deliver what is on screen again.</summary>
  /// <remarks>
  /// The image list can only grow, so a long scroll through a huge folder would otherwise keep every
  /// thumbnail passed in memory twice over. Clearing it and asking again is cheap because the
  /// thumbnails come back from the disk cache, and it happens once every few thousand thumbnails.
  /// </remarks>
  private void _LetGoOfThumbnails() {
    this._thumbnails.Clear();
    this._errorTile = -1;
    foreach (var item in this._browser.Items)
      item.ImageIndex = -1;

    this._thumbnailLoader.ForgetDelivered();
  }

  /// <summary>The cell a file nothing could read gets: a grey tile with a red cross.</summary>
  private int _ErrorTile() {
    if (this._errorTile >= 0)
      return this._errorTile;

    const int edge = _THUMBNAIL_EDGE;
    var pixels = new int[edge * edge];
    var margin = edge / 6;
    for (var y = margin; y < edge - margin; ++y)
      for (var x = margin; x < edge - margin; ++x) {
        var onCross = Math.Abs(x - y) <= 2 || Math.Abs(x + y - (edge - 1)) <= 2;
        var onFrame = x < margin + 2 || y < margin + 2 || x >= edge - margin - 2 || y >= edge - margin - 2;
        pixels[y * edge + x] = onCross ? unchecked((int)0xFFD03030) : onFrame ? unchecked((int)0xFF808080) : unchecked((int)0xFFE8E8E8);
      }

    return this._errorTile = this._thumbnails.Add(pixels);
  }

  private void _OnBrowserSelectionChanged(object? sender, EventArgs e) {
    if (this._suppressBrowserSelection)
      return;

    var index = this._browser.SelectedIndex;
    if (index < 0 || index == this._folder.Index)
      return;

    this._folder.SelectIndex(index);
    this._thumbnailLoader.Prioritise(index, _THUMBNAIL_LOOKAHEAD);
    this._Load(this._folder.Files[index]);
  }

  // ============================================================================================
  // What the benchmark drives and watches
  // ============================================================================================

  /// <summary>Raised with the folder position once the window has answered a request for a picture.</summary>
  /// <remarks>Raised for a picture that failed to decode too: the answer then is the message saying so.</remarks>
  internal event Action<int>? PictureShown;

  /// <summary>Raised with the folder position when a stand-in went on the canvas ahead of the picture itself.</summary>
  internal event Action<int>? PreviewShown;

  /// <summary>The picture on screen, decoded in full, for the benchmark.</summary>
  internal Picture? PictureOnScreen => this._shown;

  /// <summary>The stand-in shown last, for the benchmark.</summary>
  internal Picture? PreviewOnScreen { get; private set; }

  /// <summary>Raised once a folder listing has been taken in and the browser holds it.</summary>
  internal event Action? FolderListed;

  /// <summary>How many pictures the open folder lists.</summary>
  internal int FolderCount => this._folder.Files.Count;

  /// <summary>The folder position of the picture being shown, or -1.</summary>
  internal int CurrentIndex => this._folder.Index;

  /// <summary>The listed file at a folder position.</summary>
  internal FileInfo FileAt(int index) => this._folder.Files[index];

  /// <summary>The size of the picture on the canvas, for a report.</summary>
  internal string ShownDimensions => this._raw == null ? "nothing shown" : $"{this._raw.Width} x {this._raw.Height}";

  /// <summary>Shows the picture at a folder position, the way clicking its thumbnail does.</summary>
  internal void ShowIndex(int index) => this._OpenIndex(index);

  /// <summary>How many pages or frames the picture on screen has, and which one is shown.</summary>
  internal (int Page, int Count) PageShown => (this._page, this._pageCount);

  /// <summary>Turns the page, as the page buttons do.</summary>
  internal void GoPage(int delta) => this._GoPage(delta);

  /// <summary>Zooms about the middle of the canvas, as the zoom buttons do.</summary>
  internal void ZoomBy(double factor) => this._ZoomBy(factor);

  /// <summary>Whether the thumbnail at a folder position has arrived in the list.</summary>
  internal bool HasThumbnail(int index)
    => (uint)index < (uint)this._browser.Items.Count && this._browser.Items[index].ImageIndex >= 0;

  /// <summary>The run of folder positions whose cells are on screen in the thumbnail list.</summary>
  internal (int First, int Count) VisibleThumbnails {
    get {
      var total = this._browser.Items.Count;
      if (total == 0 || this._browser.Height < 1)
        return (0, 0);

      var origin = this._browser.GetItemBounds(0);
      var columns = 1;
      while (columns < total && this._browser.GetItemBounds(columns).Y == origin.Y)
        ++columns;

      var first = Math.Min(total - 1, this._browser.TopIndex * columns);
      var top = this._browser.GetItemBounds(first).Y;
      var rows = Math.Max(1, (this._browser.Height - top + origin.Height - 1) / origin.Height);
      return (first, Math.Min(total - first, rows * columns));
    }
  }

  /// <summary>Scrolls the thumbnail list until a folder position is on screen.</summary>
  internal void ScrollThumbnailsTo(int index) {
    this._browser.EnsureVisible(index);
    this._browser.Invalidate();
    this._FollowThumbnailScroll();
  }

  /// <summary>Gives the thumbnail list the whole window, or the canvas its share back.</summary>
  internal void ShowThumbnailsOnly(bool on) {
    this._outer.Panel1Collapsed = false;
    this._outer.Panel2Collapsed = on;
  }

  // ============================================================================================
  // Rendering
  // ============================================================================================

  private void _PickVideoMode() {
    this._pixelAspect = 1;
    this._formatFilter = DisplayFilter.None;
    if (this._raw == null || this._entry?.VideoModes is not { Length: > 0 } modes)
      return;

    var mode = modes.FirstOrDefault(m => m.MatchesDimensions(this._raw.Width, this._raw.Height)) ?? modes[0];
    this._pixelAspect = mode.PixelAspectRatio?.Ratio ?? 1;
    this._formatFilter = mode.DisplayFilter;
  }

  /// <remarks>
  /// Guarded, because handing the canvas an image makes it fit that image to the window, and a fit
  /// this window asked for is not the user choosing a scale — which is what an unguarded
  /// <see cref="ZoomPanel.ZoomChanged"/> is taken to mean.
  /// </remarks>
  private void _Render() {
    ++this._zoomGuard;
    try {
      if (this._raw == null) {
        this._ReleaseDisplayed();
        return;
      }

      // A picture shown as decoded — no display filter, square pixels, not edited — was already made
      // into a native image on the decoder's thread; using it is what makes a prefetched picture
      // appear at once.
      var filter = this._filterOverride ?? this._formatFilter;
      if (!this._edited && filter == DisplayFilter.None && Math.Abs(this._pixelAspect - 1) < 0.001
          && this._shown is { Prepared: IImage prepared } shown && ReferenceEquals(shown.Raw, this._raw)) {
        this._SetCanvas(prepared, owned: false);
      } else {
        var picture = DisplayFilterPipeline.Apply(ImageBridge.DevelopForDisplay(this._raw), filter);
        picture = _ApplyPixelAspect(picture, this._pixelAspect);
        this._SetCanvas(ImageBridge.ToImage(this._backend, picture), owned: true);
      }
    } finally {
      --this._zoomGuard;
    }

    this._UpdateStatus();
  }

  /// <summary>Hands the canvas an image, disposing the previous one if this window made it.</summary>
  /// <remarks>Images prepared by the picture loader belong to its cache, which disposes them when it lets them go.</remarks>
  private void _SetCanvas(IImage? image, bool owned) {
    ++this._zoomGuard;
    try {
      var previous = this._displayed;
      var previousOwned = this._displayedOwned;
      this._displayed = image;
      this._displayedOwned = owned;
      this._viewport.Image = image;
      if (previousOwned && !ReferenceEquals(previous, image))
        previous?.Dispose();
    } finally {
      --this._zoomGuard;
    }
  }

  /// <summary>Widens a picture whose pixels are not square, so it is shown at its real shape.</summary>
  private static RawImage _ApplyPixelAspect(RawImage source, double aspect) {
    if (Math.Abs(aspect - 1) < 0.001)
      return source;

    var width = Math.Max(1, (int)Math.Round(source.Width * aspect));
    return width == source.Width
      ? source
      : ImageTransformer.Resize(source, width, source.Height, ResizeMode.Stretch, InterpolationHint.Bilinear);
  }

  private void _ZoomBy(double factor) {
    var zoom = Math.Clamp(this._viewport.Zoom * factor, this._viewport.MinZoom, this._viewport.MaxZoom);
    this._viewport.ZoomTo(zoom, this._viewport.Width / 2, this._viewport.Height / 2);
  }

  private void _FitToWindow() => this._SetZoomMode(ZoomMode.Fit);

  private void _ActualSize() => this._SetZoomMode(ZoomMode.Actual);

  /// <summary>Scales the picture the way the mode says, and remembers that this is how it was asked for.</summary>
  private void _SetZoomMode(ZoomMode mode) {
    this._zoomMode = mode;
    this._ApplyZoomMode();
    this._UpdateStatus();
  }

  /// <summary>Scales the picture that has just arrived the way the last one was being looked at.</summary>
  /// <remarks>
  /// Assigning the canvas an image fits it to the window, which is the right answer for the fit mode
  /// and wrong for the other two: somebody comparing a detail across a folder at 400% wants the next
  /// picture at 400%, and somebody at actual size wants actual size. So the mode is re-applied after
  /// every load, and the free scale is remembered rather than read back off the canvas, which by then
  /// holds the fit it computed for itself.
  /// </remarks>
  private void _ApplyZoomMode() {
    ++this._zoomGuard;
    try {
      switch (this._zoomMode) {
        case ZoomMode.Actual:
          this._viewport.ActualSize();
          break;
        case ZoomMode.Free:
          this._viewport.Zoom = this._freeZoom;
          break;
        default:
          this._viewport.FitToWindow();
          break;
      }
    } finally {
      --this._zoomGuard;
    }
  }

  /// <summary>Notes a zoom nobody here asked for as the scale the user wants to keep.</summary>
  /// <remarks>
  /// There are four ways to change the scale that do not go through this class — Control with the
  /// wheel, the slider the canvas draws in its corner, dragging that slider's ends, and the canvas's
  /// own keys — and every one of them means the same thing: the user has chosen a scale, and it is to
  /// survive the next picture. Rather than intercept each, anything that is not this window loading a
  /// picture or applying a mode is taken as that choice. The guard is what tells the two apart.
  /// </remarks>
  private void _OnZoomChanged() {
    if (this._zoomGuard == 0) {
      this._zoomMode = ZoomMode.Free;
      this._freeZoom = this._viewport.Zoom;
    }

    this._UpdateStatus();
  }

  // ============================================================================================
  // Editing
  // ============================================================================================

  private void _Apply(Func<RawImage, RawImage> transform) {
    if (this._raw == null)
      return;

    try {
      this._raw = transform(this._raw);
      this._edited = true;
      this._Render();
      this._UpdateInformation();
      this._UpdateStatus();
    } catch (Exception ex) {
      this._Complain("Picture", ex.Message);
    }
  }

  /// <summary>
  /// Whether something is still on its way to the canvas: a pixel operation running on the picture,
  /// the folder being listed, or the picture asked for being decoded.
  /// </summary>
  internal bool IsBusy => this._busy || this._listing != 0 || (this._file != null && this._shown == null);

  /// <summary>The dialog a command has open over the window, if any.</summary>
  internal Form? OpenDialog => this._openDialog;

  /// <summary>Runs the pixel command with this button text; false when there is no such command.</summary>
  /// <param name="text">The button's text, with or without its ellipsis.</param>
  /// <param name="withoutAsking">
  /// Run straight away on the values the dialog would open on, instead of opening the dialog.
  /// </param>
  internal bool RunCommand(string text, bool withoutAsking) {
    if (_IsResample(text)) {
      this._Resample();
      return true;
    }

    if (PixelCommands.Find(text) is not { } command)
      return false;

    if (withoutAsking)
      this._ApplyInBackground(command.Text.TrimEnd('…'), command.RunWithInitialValues);
    else
      this.RunCommand(command);

    return true;
  }

  /// <summary>Whether <see cref="RunCommand(string,bool)"/> knows a command by this text.</summary>
  internal static bool KnowsCommand(string text) => _IsResample(text) || PixelCommands.Find(text) != null;

  private static bool _IsResample(string text)
    => string.Equals(text.TrimEnd('…', '.').Trim(), "Resample", StringComparison.OrdinalIgnoreCase);

  /// <summary>Opens a command's dialog, or runs it at once when it has nothing to ask.</summary>
  private void RunCommand(PixelCommand command) {
    if (this._raw == null || this._busy)
      return;

    var name = command.Text.TrimEnd('…');
    if (!command.AsksFirst) {
      this._ApplyInBackground(name, command.RunWithInitialValues);
      return;
    }

    var (stand, description) = this._StandIn(command.Preview);
    var dialog = new PixelCommandDialog(this._backend, name, command.Does, command.Settings, stand, description, command.Run);
    if (this._ShowDialog(dialog) != DialogResult.OK)
      return;

    var values = dialog.Values;
    this._ApplyInBackground(name, image => command.Run(image, values));
  }

  private DialogResult _ShowDialog(Form dialog) {
    this._openDialog = dialog;
    try {
      return dialog.ShowDialog(this);
    } finally {
      this._openDialog = null;
    }
  }

  /// <summary>
  /// What a preview runs on instead of the picture: small enough that any effect answers at once.
  /// </summary>
  /// <remarks>
  /// Both come from library calls — the shrink is the engine's box filter, which averages every
  /// source pixel a preview pixel covers, and the crop is the transform library's — so nothing here
  /// reads a pixel. A picture already smaller than the preview is used as it is.
  /// </remarks>
  private (RawImage Stand, string Description) _StandIn(PreviewExtent extent) {
    var raw = this._raw!;
    const int width = PixelCommandDialog.PREVIEW_WIDTH;
    const int height = PixelCommandDialog.PREVIEW_HEIGHT;
    if (raw.Width <= width && raw.Height <= height)
      return (raw, "The whole picture.");

    if (extent == PreviewExtent.Whole)
      return (ImageScaler.Fit(raw, width, height, ResampleKernel.Box), "The whole picture, shrunk to fit.");

    var cropWidth = Math.Min(width, raw.Width);
    var cropHeight = Math.Min(height, raw.Height);
    var crop = ImageTransformer.Crop(raw, new PixelRect((raw.Width - cropWidth) / 2, (raw.Height - cropHeight) / 2, cropWidth, cropHeight));
    return (crop, "The middle of the picture at actual size.");
  }

  /// <summary>Runs a pixel operation on the picture off the interface thread and shows the result.</summary>
  /// <remarks>
  /// <para>
  /// A Gaussian blur on a twelve-megapixel photograph takes long enough that doing it on the thread
  /// that paints the window would freeze the window for all of it, so every pixel command runs on the
  /// thread pool and the window stays responsive. One runs at a time; a second command while one is
  /// running is ignored rather than queued, because the second was chosen looking at a picture that
  /// is about to change under it.
  /// </para>
  /// <para>
  /// The result is kept only if the picture it was computed from is still the one on screen. Walking
  /// to the next picture while a blur runs must not end with the blurred previous picture shown under
  /// the next one's name.
  /// </para>
  /// <para>
  /// The operation hands back a new picture and leaves the one it was given alone — every library
  /// call behind these commands is written that way — which is the same contract Rotate and Resize
  /// keep. The viewer has no undo; the file on disk is untouched until Save.
  /// </para>
  /// </remarks>
  private void _ApplyInBackground(string name, Func<RawImage, RawImage> transform) {
    if (this._raw == null || this._busy)
      return;

    var source = this._raw;
    this._busy = true;
    this._Note($"{name}: working…");
    this.Cursor = Cursors.Wait;

    Task.Run(() => {
      var clock = Stopwatch.StartNew();
      try {
        var result = transform(source);
        var elapsed = clock.Elapsed;
        this.BeginInvoke(() => this._FinishBackground(name, source, result, elapsed, null));
      } catch (Exception ex) {
        this.BeginInvoke(() => this._FinishBackground(name, source, null, clock.Elapsed, ex.Message));
      }
    });
  }

  private void _FinishBackground(string name, RawImage source, RawImage? result, TimeSpan elapsed, string? failure) {
    this._busy = false;
    this.ResetCursor();
    if (failure != null || result == null) {
      this._Note($"{name} failed.");
      this._Complain(name, failure ?? "The operation returned no picture.");
      return;
    }

    if (!ReferenceEquals(source, this._raw)) {
      this._Note($"{name} finished after the picture changed, so its result was dropped.");
      return;
    }

    this._raw = result;
    this._edited = true;
    this._Render();
    this._UpdateInformation();
    this._Note($"{name} took {elapsed.TotalSeconds:0.00} s.");
  }

  // ============================================================================================
  // Red-eye
  // ============================================================================================

  /// <summary>Puts the canvas into marking an area, for the red-eye retouch.</summary>
  private void _StartRedEye() {
    if (this._raw == null)
      return;

    this._viewport.SelectingArea = true;
    this._viewport.Focus();
    this._Note("Red-eye: drag a box around an eye. Escape stops marking.");
  }

  private void _StopRedEye() {
    this._viewport.SelectingArea = false;
    this._Note("Red-eye: done.");
  }

  /// <summary>Asks how hard to apply the red-eye rule inside a dragged area, previewing that area.</summary>
  /// <remarks>
  /// <para>
  /// The area comes in the canvas's coordinates, which are the shown picture's; a picture with
  /// non-square pixels is shown widened, so the area is mapped back onto the stored picture's pixels
  /// first. The preview is the area with a margin around it, cut out at full size and enlarged by the
  /// preview box — an eye is a few dozen pixels, and it is exactly the pixels that have to be seen.
  /// </para>
  /// <para>
  /// Marking stays on afterwards, because a face has two eyes. Escape, or any command, ends it.
  /// </para>
  /// </remarks>
  private void _OnRedEyeArea(System.Drawing.RectangleF area) {
    if (this._raw == null || this._displayed == null || this._busy)
      return;

    var region = MarkedArea.ToPicture(
      area.X, area.Y, area.Width, area.Height,
      this._displayed.Width, this._displayed.Height, this._raw.Width, this._raw.Height);
    this.ReduceRedEye(region);
  }

  /// <summary>Asks for the red-eye threshold inside an area of the picture, and applies it.</summary>
  /// <param name="region">The area, in the picture's own pixels; clipped to the picture.</param>
  /// <remarks>Also what the capture run marks an eye through, since a capture cannot drag.</remarks>
  internal void ReduceRedEye(PixelRect region) {
    if (this._raw == null || this._busy)
      return;

    var raw = this._raw;
    region = region.ClampTo(raw.Width, raw.Height);
    if (region.IsEmpty)
      return;

    var around = MarkedArea.WithSurroundings(region, raw.Width, raw.Height);
    var stand = ImageTransformer.Crop(raw, around);

    PixelSetting[] settings = [new("Threshold (%)", 0, 80, 40)];
    var dialog = new PixelCommandDialog(
      this._backend,
      "Red-eye",
      $"Drains the red out of the ellipse inside the {region.Width} x {region.Height} area marked at {region.X}, {region.Y}. "
        + "A higher threshold catches pixels that are less clearly red.",
      settings,
      stand,
      "The marked area and its surroundings, enlarged.",
      (image, values) => MarkedArea.ReduceRedEye(image, region, (around.X, around.Y), values[0] / 100));
    if (this._ShowDialog(dialog) != DialogResult.OK)
      return;

    var threshold = dialog.Values[0] / 100;
    this._ApplyInBackground("Red-eye", image => MarkedArea.ReduceRedEye(image, region, (0, 0), threshold));
  }

  private void _Resample() {
    if (this._raw == null || this._busy)
      return;

    var dialog = new ResampleDialog(this._backend, this._raw);
    if (this._ShowDialog(dialog) != DialogResult.OK)
      return;

    this._ApplyInBackground("Resample", dialog.Operation);
  }

  private void _Crop() {
    if (this._raw == null)
      return;

    var dialog = new CropOptionsDialog(this._raw.Width, this._raw.Height);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var region = dialog.Region;
    this._Apply(i => ImageTransformer.Crop(i, region));
  }

  private void _Resize() {
    if (this._raw == null)
      return;

    var dialog = new ResizeOptionsDialog(this._raw.Width, this._raw.Height, ImageTransformer.GuessInterpolation(this._raw));
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    this._Apply(i => ImageTransformer.Resize(i, dialog.TargetWidth, dialog.TargetHeight, dialog.Mode, dialog.Interpolation));
  }

  private void _Margin() {
    if (this._raw == null)
      return;

    var dialog = new MarginOptionsDialog(this._raw.Width, this._raw.Height);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var margin = dialog.MarginWidth;
    var fill = dialog.Fill;
    this._Apply(i => ImageTransformer.ExtendCanvas(
      i, i.Width + margin * 2, i.Height + margin * 2, AnchorPosition.Center, fill));
  }

  private void _Letterbox() {
    if (this._raw == null)
      return;

    var dialog = new LetterboxOptionsDialog(
      this._raw.Width, this._raw.Height, ImageTransformer.GuessInterpolation(this._raw));
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    this._Apply(i => ImageTransformer.Resize(
      i, dialog.FrameWidth, dialog.FrameHeight, ResizeMode.Fit, dialog.Interpolation, dialog.Bars));
  }

  /// <summary>Scales the picture by a fixed factor, with the filter the picture itself suggests.</summary>
  /// <remarks>
  /// Halving and doubling are the two scales that need no dialog, and both are clamped to the range
  /// the resize dialog offers: a picture already at one pixel cannot be halved, and one at the far end
  /// cannot be doubled, so the factor is applied to whatever room is left rather than refused.
  /// </remarks>
  private void _ScaleBy(double factor) {
    if (this._raw == null)
      return;

    const int largest = 16384;
    var width = Math.Clamp((int)Math.Round(this._raw.Width * factor), 1, largest);
    var height = Math.Clamp((int)Math.Round(this._raw.Height * factor), 1, largest);
    if (width == this._raw.Width && height == this._raw.Height)
      return;

    var hint = ImageTransformer.GuessInterpolation(this._raw);
    this._Apply(i => ImageTransformer.Resize(i, width, height, ResizeMode.Stretch, hint));
  }

  private void _ReduceColours() {
    if (this._raw == null)
      return;

    var current = this._raw.IsIndexed ? Math.Clamp(this._raw.PaletteCount, 2, 256) : 256;
    var describe = this._raw.IsIndexed
      ? $"The picture holds {this._raw.PaletteCount} colour(s) in a palette."
      : "The picture is not palettised; reducing it builds a palette and maps every pixel onto it.";
    var dialog = new ReduceColoursDialog(describe, current);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var quantizer = dialog.Quantizer;
    var ditherer = dialog.Ditherer;
    var colours = dialog.Colours;
    this._Apply(i => ColorReductionDispatch.Reduce(i, quantizer, ditherer, colours));
  }

  // ============================================================================================
  // Writing
  // ============================================================================================

  /// <summary>Writes the edited picture back over the file it came from.</summary>
  /// <remarks>
  /// <para>
  /// Falls through to Save as whenever writing in place would not be writing the same picture back:
  /// nothing has been edited, the picture did not come from a file, or no registered writer can
  /// produce the format it was read from. That is the rule the viewer this replaces used, and it is
  /// what keeps Save from quietly being the only way to lose a read-only format's file.
  /// </para>
  /// <para>
  /// A file holding several pages falls through too, and that part is new. Every writer encodes one
  /// picture, so writing back what is on screen would replace a twelve-page document with its
  /// seventh page and report it as saved — a one-keystroke way to destroy eleven pages that no
  /// dialog warned about.
  /// </para>
  /// </remarks>
  private void _Save() {
    if (this._raw == null)
      return;

    if (!this._edited || this._file == null || this._pageCount > 1 || this._entry?.SupportsWrite != true) {
      this._SaveAs();
      return;
    }

    var result = ConversionService.Write(this._raw, this._entry, this._file, this._file);
    if (!result.Succeeded) {
      this._Complain("Save picture", result.Message);
      return;
    }

    this._edited = false;
    this._file.Refresh();
    this._UpdateInformation();
    this._UpdateStatus();
  }

  private void _SaveAs() {
    if (this._raw == null)
      return;

    // One filter listing every writable extension rather than one filter per writer: there are
    // hundreds of writers, and a file chooser with a drop-down that long is not a picker any more.
    // The extension that gets typed chooses the writer, and the Convert tab has the proper list.
    var writable = ImageRegistry.SupportedWriteFormats.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    var patterns = writable.SelectMany(e => e.AllExtensions).Distinct(StringComparer.OrdinalIgnoreCase)
      .OrderBy(e => e, StringComparer.OrdinalIgnoreCase).Select(e => $"*{e}");
    var dialog = new SaveFileDialog {
      Title = "Save picture as",
      Filter = $"Writable formats|{string.Join(";", patterns)}|All files|*.*",
      InitialDirectory = this._StartFolder,
      FileName = Path.GetFileNameWithoutExtension(this._file?.Name ?? "picture") + (this._entry?.PrimaryExtension ?? ".png"),
    };

    if (dialog.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
      return;

    var target = new FileInfo(dialog.FileName);
    var extension = target.Extension;
    var entry = writable.FirstOrDefault(e => e.AllExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    if (entry == null) {
      this._Complain("Save picture", $"No registered writer claims '{extension}'. Use Convert for a full list of formats.");
      return;
    }

    var result = ConversionService.Write(this._raw, entry, target, this._file);
    if (!result.Succeeded) {
      this._Complain("Save picture", result.Message);
      return;
    }

    // What was just written is now the picture on screen, so Save from here on writes back to it
    // rather than to the file it was read from. Leaving the old file as the target would make a
    // converted picture's next Save overwrite the original in its original format.
    target.Refresh();
    this._file = target;
    this._entry = entry;
    this._format = entry.Format;
    this._edited = false;

    if (this._folder.Folder != null && target.Directory != null
        && string.Equals(this._folder.Folder.FullName, target.Directory.FullName, StringComparison.OrdinalIgnoreCase)) {
      this._ListFolder(this._folder.Folder, target, null);
    }

    this._UpdateInformation();
    this._UpdateStatus();
  }

  private void _About()
    => MessageBox.Show(
      this,
      "Crush Viewer\n\nBrowser, viewer, converter and page extractor for the PNGCrushCS format suite, "
      + "built on NativeForms over the platform's own widgets.\n\n"
      + "Icons: Silk icon set 1.3 by Mark James, http://www.famfamfam.com/lab/icons/silk/, "
      + "licensed under Creative Commons Attribution 2.5.\n"
      + "Silk Companion #1 by Damien Guard, http://damieng.com/creative/icons/silk-companion-1-icons, "
      + "licensed under Creative Commons Attribution 2.5.\n"
      + "Fugue Icons (C) 2013 Yusuke Kamiyamane, http://p.yusukekamiyamane.com/, "
      + "licensed under Creative Commons Attribution 3.0.\n"
      + "FatCow Farm-Fresh Web Icons, http://www.fatcow.com/free-icons, "
      + "licensed under Creative Commons Attribution 3.0.\n"
      + "Oxygen Icon Theme, (C) 2007 The Oxygen Team, https://github.com/KDE/oxygen-icons5, "
      + "under the GNU Lesser General Public License, version 3 or later.",
      "About Crush Viewer",
      MessageBoxButtons.OK,
      MessageBoxIcon.Information);

  private void _ConvertCurrent() {
    if (this._file == null || this._raw == null) {
      this._Complain("Convert", "Open a picture first.");
      return;
    }

    var dialog = new ConvertOptionsDialog(
      "Convert this picture",
      $"Re-encodes {this._file.Name} through the registry's writers.",
      "Convert",
      this._folder.Folder?.FullName ?? this._file.DirectoryName ?? "",
      this._format);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var target = new FileInfo(Path.Combine(
      dialog.Destination.FullName,
      Path.GetFileNameWithoutExtension(this._file.Name) + dialog.Target.PrimaryExtension));
    var result = ConversionService.Convert(this._file, dialog.Target, target, dialog.Overwrite);
    ConvertOptionsDialog.ShowReport(this, "Convert this picture", [result]);
    if (this._folder.Folder != null)
      this._ListFolder(this._folder.Folder, this._folder.Current, null);
  }

  private void _ConvertFolder() {
    if (this._folder.Files.Count == 0) {
      this._Complain("Convert", "Open a folder of pictures first.");
      return;
    }

    var dialog = new ConvertOptionsDialog(
      "Convert the whole folder",
      $"Converts all {this._folder.Files.Count} readable picture(s) in {this._folder.Folder?.Name}.",
      "Convert all",
      Path.Combine(this._folder.Folder!.FullName, "converted"),
      this._format);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var results = ConversionService.ConvertBatch(this._folder.Files, dialog.Target, dialog.Destination, dialog.Overwrite);
    ConvertOptionsDialog.ShowReport(this, "Convert the whole folder", results);
  }

  private void _ExtractPages() {
    if (this._file == null) {
      this._Complain("Pages", "Open a picture first.");
      return;
    }

    var dialog = new ConvertOptionsDialog(
      "Extract pages",
      $"{this._file.Name} holds {this._pageCount} page(s); each becomes its own file.",
      "Extract",
      Path.Combine(this._folder.Folder?.FullName ?? this._file.DirectoryName ?? ".", "pages"),
      this._format);
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var results = PageService.ExtractPages(this._file, this._entry, dialog.Target, dialog.Destination, dialog.Overwrite);
    ConvertOptionsDialog.ShowReport(this, "Extract pages", results);
  }

  /// <summary>Puts the picture on paper, by way of a PDF and the platform's own print path.</summary>
  /// <remarks>
  /// What is printed is what is on screen, edits and all, and not the file on disk — which is the
  /// answer somebody who has just straightened a scan expects. The picture is handed over as it
  /// stands rather than re-read.
  /// </remarks>
  private void _Print() {
    if (this._raw == null)
      return;

    if (PrintService.Unavailable is { } why) {
      this._Complain("Print picture", why);
      return;
    }

    var dialog = new PrintOptionsDialog(this._file?.Name ?? "The picture");
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var destination = dialog.Destination;
    var failure = PrintService.Send(this._raw, this._file?.Name ?? "picture", destination);
    if (failure != null) {
      this._Complain("Print picture", failure);
      return;
    }

    this._Note(destination.Route == PrintRoute.Printer
      ? "Sent to the printer."
      : "Handed to the application that opens a PDF here.");
  }

  // ============================================================================================
  // Slideshow
  // ============================================================================================

  /// <summary>The slideshow's rate last asked for, offered again the next time.</summary>
  private int _slideshowSeconds;

  private void _ToggleSlideshow() {
    if (!this._slideshowToggle.Checked) {
      this._slideshow.Stop();
      return;
    }

    if (this._folder.Files.Count < 2) {
      this._slideshowToggle.Checked = false;
      return;
    }

    var dialog = new NumberDialog("Slideshow", "Steps through the folder on a timer.", "Seconds per picture", 1, 600, this._slideshowSeconds, "Start");
    if (dialog.ShowDialog(this) != DialogResult.OK) {
      this._slideshowToggle.Checked = false;
      return;
    }

    this._slideshowSeconds = dialog.Value;
    this._slideshow.Interval = dialog.Value * 1000;
    this._slideshow.Start();
  }

  // ============================================================================================
  // Video
  // ============================================================================================

  private void _TogglePlayback() {
    if (!this._play.Checked) {
      this._playback.Stop();
      return;
    }

    if (this._video == null || this._pageCount < 2) {
      this._play.Checked = false;
      return;
    }

    if (this._page >= this._pageCount - 1)
      this._GoPage(-this._page);

    this._playback.Interval = this._video.FrameDelayMilliseconds(this._page);
    this._playback.Start();
  }

  private void _StopPlayback() {
    this._playback.Stop();
    if (this._play.Checked)
      this._play.Checked = false;
  }

  private void _OnPlaybackTick() {
    if (this._video == null || this._page >= this._pageCount - 1) {
      this._StopPlayback();
      return;
    }

    // A frame still being decoded: this tick is dropped rather than queued behind it.
    if (this._pageWanted >= 0)
      return;

    this._GoPage(1);
  }

  private void _ConvertVideo() {
    if (this._video == null || this._file == null) {
      this._Complain("Convert video", "Open a video first.");
      return;
    }

    this._StopPlayback();
    var dialog = new VideoConvertDialog(this._video, this._folder.Folder?.FullName ?? this._file.DirectoryName ?? "");
    if (dialog.ShowDialog(this) != DialogResult.OK)
      return;

    var target = new FileInfo(Path.Combine(
      dialog.Destination.FullName,
      Path.GetFileNameWithoutExtension(this._file.Name) + dialog.Container.PrimaryExtension));
    var result = VideoService.Convert(this._file, dialog.Container.Format, dialog.Codec, target, dialog.Overwrite,
      reencodeCaimans22: dialog.ReencodeCaimans22, codecId: dialog.CodecId);
    ConvertOptionsDialog.ShowReport(this, "Convert this video", [result]);
    if (this._folder.Folder != null)
      this._ListFolder(this._folder.Folder, this._folder.Current, null);
  }

  private void _OnSlideshowTick() {
    var next = this._folder.Step(1);
    if (next < 0) {
      this._slideshow.Stop();
      this._slideshowToggle.Checked = false;
      return;
    }

    this._OpenIndex(next);
  }

  // ============================================================================================
  // Readouts
  // ============================================================================================

  private void _UpdatePageButtons() {
    var multi = this._pageCount > 1;
    this._previousPage.Enabled = multi && this._page > 0;
    this._nextPage.Enabled = multi && this._page < this._pageCount - 1;
    this._extractPages.Enabled = this._file != null;
    this._play.Enabled = this._video != null && this._pageCount > 1;
    this._convertVideo.Enabled = this._video != null;
  }

  private void _UpdateStatus() {
    this._statusFormat.Text = this._notice ?? this._entry?.Name
      ?? (this._video != null ? $"{this._video.Container.Name}, {this._video.CodecName}" : "Ready");
    this._statusDimensions.Text = this._raw == null ? "" : $"{this._raw.Width} x {this._raw.Height}";
    this._statusBytes.Text = this._file is { Exists: true } file ? _FormatSize(file.Length) : "";
    this._statusZoom.Text = $"{this._viewport.Zoom * 100:0.#}%";

    var walk = this._folder.WalkMode == WalkMode.Wrap ? "wrapping" : "stopping at the ends";
    var position = this._folder.Files.Count == 0
      ? walk
      : $"picture {this._folder.Index + 1}/{this._folder.Files.Count}, {walk}";
    var unit = this._video != null ? "frame" : "page";
    this._statusPosition.Text = this._pageCount > 1 ? $"{position} — {unit} {this._page + 1}/{this._pageCount}" : position;

    this._save.Enabled = this._raw != null;
    this._print.Enabled = this._raw != null && PrintService.Unavailable == null;
    this.Text = this._file == null ? _TITLE : $"{(this._edited ? "* " : "")}{this._file.Name} — {_TITLE}";
  }

  private void _UpdateInformation() {
    if (this._raw == null || this._file == null) {
      this._information.Text = "Open a picture or a folder from the File tab.";
      return;
    }

    var image = this._raw;
    var text = new StringBuilder();
    text.AppendLine($"File: {this._file.Name}");
    text.AppendLine($"Path: {this._file.FullName}");
    text.AppendLine(this._video is { } shown
      ? $"Format: {shown.Container.Name} video"
      : $"Format: {this._entry?.Name ?? this._format.ToString()} ({this._format})");
    text.AppendLine($"Size on disk: {(this._file.Exists ? _FormatSize(this._file.Length) : "unknown")}");
    text.AppendLine($"Dimensions: {image.Width} x {image.Height}");
    text.AppendLine($"Pixel format: {image.Format}");
    text.AppendLine($"Alpha: {(image.HasAlpha ? "yes" : "no")}");
    text.AppendLine($"Indexed: {(image.IsIndexed ? $"yes, {image.PaletteCount} colours" : "no")}");
    if (this._video is { } video) {
      text.AppendLine($"Container: {video.Container.Name}");
      text.AppendLine($"Video codec: {video.CodecName} ({video.Video.Codec})");
      text.AppendLine($"Frame rate: {video.FramesPerSecond:0.###} fps");
      text.AppendLine($"Streams: {video.Streams.Count}");
      text.AppendLine($"Frames: {this._pageCount}");
    } else {
      text.AppendLine($"Pages: {this._pageCount}");
    }
    text.AppendLine($"Writable: {(this._entry?.SupportsWrite == true ? "yes" : "no")}");
    text.AppendLine($"Pixel aspect: {this._pixelAspect:0.###}:1");
    text.AppendLine($"Display filter: {this._filterOverride?.ToString() ?? $"as the format says ({this._formatFilter})"}");

    if (image.Metadata is { IsEmpty: false } metadata) {
      text.AppendLine();
      text.AppendLine("Metadata");
      if (metadata.DpiX != null || metadata.DpiY != null)
        text.AppendLine($"DPI: {metadata.DpiX?.ToString("0.##", CultureInfo.InvariantCulture) ?? "?"} x {metadata.DpiY?.ToString("0.##", CultureInfo.InvariantCulture) ?? "?"}");
      if (metadata.IccProfile != null)
        text.AppendLine($"ICC: {metadata.IccProfileName ?? "embedded profile"} ({_FormatSize(metadata.IccProfile.LongLength)})");
      if (metadata.Exif != null)
        text.AppendLine("EXIF: present");
      if (metadata.Iptc != null)
        text.AppendLine("IPTC: present");
      if (metadata.XmpPacket != null)
        text.AppendLine($"XMP: {_FormatSize(metadata.XmpPacket.LongLength)}");
      foreach (var entry in metadata.TextEntries.Take(24))
        text.AppendLine($"{(string.IsNullOrEmpty(entry.Keyword) ? "Comment" : entry.Keyword)}: {entry.Text}");
      if (metadata.TextEntries.Count > 24)
        text.AppendLine($"… and {metadata.TextEntries.Count - 24} more text entries");
    }

    this._information.Text = text.ToString();
  }

  /// <summary>Hands the platform back every image this window had realised.</summary>
  /// <remarks>
  /// Neither the list's image list nor the canvas owns what is put into them, and a form has no
  /// disposal of its own to hang this on, so the window releases them when it closes.
  /// </remarks>
  private void _ReleaseImages() {
    this._ReleaseDisplayed();
    this._pictures.Dispose();
    this._thumbnails.Dispose();
    this._icons.Dispose();
  }

  private void _ReleaseDisplayed() {
    ++this._zoomGuard;
    try {
      this._viewport.Image = null;
    } finally {
      --this._zoomGuard;
    }

    if (this._displayedOwned)
      this._displayed?.Dispose();
    this._displayed = null;
    this._displayedOwned = false;
  }

  private void _Complain(string caption, string message)
    => MessageBox.Show(this, message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);

  /// <summary>Reports a failure in the status bar rather than in a dialog.</summary>
  /// <remarks>
  /// Opening files is not always something the user asked for one file at a time: walking a folder,
  /// running a slideshow and restoring a selection all open pictures on their own, and one that will
  /// not decode must not stop the application with a box somebody has to dismiss. A dialog here also
  /// wedges a run that has no one to dismiss it, which is exactly what the start-up check is.
  /// </remarks>
  private void _Note(string message) {
    this._notice = message;
    this._UpdateStatus();
  }

  private static string _ReadableFilter() {
    var patterns = FolderModel.ReadableExtensions.Select(e => $"*{e}").OrderBy(e => e, StringComparer.OrdinalIgnoreCase);
    return $"Pictures|{string.Join(";", patterns)}|All files|*.*";
  }

  private static string _FormatSize(long bytes) {
    string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
    var value = (double)Math.Max(0, bytes);
    var unit = 0;
    while (value >= 1024 && unit < units.Length - 1) {
      value /= 1024;
      ++unit;
    }

    return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
  }
}
