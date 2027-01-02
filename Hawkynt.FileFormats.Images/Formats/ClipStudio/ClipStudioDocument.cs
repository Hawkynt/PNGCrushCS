using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Sqlite;

namespace FileFormat.ClipStudio;

/// <summary>What the database of a document says about its canvas and layers.</summary>
internal sealed class ClipStudioDocument {

  /// <summary>More than these no canvas may have.</summary>
  public const long MaximumPixels = 1L << 28;

  private const long _PlausiblePixels = 1L << 24;
  private const int _PixelsPerByte = 4096;
  private const int _MaximumDepth = 256;

  private const int _RasterBit = 1;
  private const int _RootType = 256;
  private const int _StoryInfoType = 800;
  private const int _PaperType = 1584;
  private const int _CorrectionBit = 4096;
  private const int _LightTableType = 10016;

  private readonly ClipStudioContainer _container;
  private readonly Dictionary<long, SqliteRow> _layers;
  private readonly Dictionary<long, SqliteRow> _mipmaps;
  private readonly Dictionary<long, SqliteRow> _levels;
  private readonly Dictionary<long, SqliteRow> _offscreens;
  private readonly HashSet<long> _withVectors;

  public int Width { get; }
  public int Height { get; }
  public double Dpi { get; }

  /// <summary>The layers and folders, the lowest first.</summary>
  public IReadOnlyList<ClipStudioLayer> Layers { get; }

  /// <summary>The picture the application has kept of the whole canvas, as a PNG file, or null.</summary>
  public byte[]? Preview { get; }

  public ClipStudioDocument(byte[] data) {
    this._container = new(data);
    var database = new SqliteDatabase(this._container.Database);
    if (database.Read("Canvas") is not [var canvas, ..])
      throw new InvalidDataException("The document has no canvas.");

    this._layers = _ById(database, "Layer");
    this._mipmaps = _ById(database, "Mipmap");
    this._levels = _ById(database, "MipmapInfo");
    this._offscreens = _ById(database, "Offscreen");
    this._withVectors = [.. database.Read("VectorObjectList").Select(static row => row.Integer("LayerId"))];

    this.Dpi = canvas.Real("CanvasResolution");
    this.Width = _ToPixels(canvas, "CanvasWidth", this.Dpi);
    this.Height = _ToPixels(canvas, "CanvasHeight", this.Dpi);
    if (!IsPlausible(this.Width, this.Height, data.Length))
      throw new InvalidDataException($"A canvas of {this.Width} by {this.Height} pixels does not come in {data.Length} bytes.");

    this.Preview = database.Read("CanvasPreview").Select(static row => row.Bytes("ImageData")).FirstOrDefault(static bytes => bytes?.Length > 0);
    HashSet<long> seen = [];
    this.Layers = this._layers.TryGetValue(canvas.Integer("CanvasRootFolder"), out var root) ? this._ReadChildren(root, seen, 0) : [];
  }

  /// <summary>Whether that many pixels may come out of that many bytes.</summary>
  public static bool IsPlausible(long width, long height, long bytes) {
    if (width <= 0 || height <= 0 || width > MaximumPixels || height > MaximumPixels)
      return false;

    var pixels = width * height;
    return pixels <= MaximumPixels && (pixels <= _PlausiblePixels || pixels / _PixelsPerByte <= bytes);
  }

  private static Dictionary<long, SqliteRow> _ById(SqliteDatabase database, string table) {
    Dictionary<long, SqliteRow> result = [];
    foreach (var row in database.Read(table))
      result.TryAdd(row.Integer("MainId"), row);
    return result;
  }

  private static int _ToPixels(SqliteRow canvas, string column, double dpi) {
    var length = canvas.Real(column) * canvas.Integer("CanvasUnit") switch {
      1 => dpi / 2.54,
      2 => dpi / 25.4,
      3 => dpi,
      5 => dpi / 72,
      _ => 1
    };
    return length is > 0 and < int.MaxValue ? (int)Math.Round(length) : throw new InvalidDataException($"The canvas has an edge of {length} pixels.");
  }

  /// <summary>Follows the chain of layers in a folder.</summary>
  private List<ClipStudioLayer> _ReadChildren(SqliteRow folder, HashSet<long> seen, int depth) {
    if (depth > _MaximumDepth)
      throw new InvalidDataException("The folders of the document are nested too deeply.");

    List<ClipStudioLayer> result = [];
    for (var id = folder.Integer("LayerFirstChildIndex"); id != 0 && this._layers.TryGetValue(id, out var row); id = row.Integer("LayerNextIndex")) {
      if (!seen.Add(id))
        throw new InvalidDataException($"The layer {id} is in the document twice.");

      if (row.Integer("LayerType") != _LightTableType) // those are shown beside the canvas only
        result.Add(this._ReadLayer(id, row, seen, depth));
    }

    return result;
  }

  private ClipStudioLayer _ReadLayer(long id, SqliteRow row, HashSet<long> seen, int depth) {
    var kind = this._KindOf(id, row);
    var visibility = row.Integer("LayerVisibility");
    var mode = (ClipStudioBlendMode)Math.Clamp(row.Integer("LayerComposite"), -1, int.MaxValue);
    var isKnownMode = Enum.IsDefined(mode);
    var pixels = row.Integer("LayerRenderMipmap");
    var mask = row.Integer("LayerLayerMaskMipmap");
    var offset = _Pair(row, "LayerOffset", (0, 0));

    // Which image of an animation shows, and where a moving layer is, is told by keys on a time line.
    var isAnimated = row.IsSet("AnimationFolder") || row.IsSet("TimeLineLayerKeyFrameEnabled") && row.IsSet("TimeLineOriginalMipmap");
    var isDrawable = isKnownMode && !isAnimated;

    ClipStudioBorder? border = null;
    ClipStudioCorrection? correction = null;
    ClipStudioGradient? gradient = null;
    ClipStudioPlacement? placement = null;
    IReadOnlyList<ClipStudioTextBlock> texts = [];
    try {
      if (row.IsSet("LayerEffectAttached") && row.Bytes("LayerEffectInfo") is { } effects) {
        border = ClipStudioBorder.Read(effects, out var hasOthers);
        isDrawable &= !hasOthers;
      }

      switch (kind) {
        case ClipStudioLayerKind.Correction:
          correction = new(row.Bytes("FilterLayerInfo"));
          break;
        case ClipStudioLayerKind.Gradient:
          gradient = new(row.Bytes("GradationFillInfo"));
          break;
        case ClipStudioLayerKind.ImageMaterial when !this._HasPixels(pixels):
          placement = new(row.Bytes("ResizableImageInfo"), row.Integer("ResizableOriginalMipmap"));
          isDrawable &= this._HasPixels(placement.Picture);
          break;
        case ClipStudioLayerKind.Text or ClipStudioLayerKind.StoryInfo:
          texts = ClipStudioTextBlock.ReadAll(row.Bytes("TextLayerString"), row.Bytes("TextLayerAttributes"), row.Bytes("TextLayerStringArray"), row.Bytes("TextLayerAttributesArray"));
          isDrawable &= this._HasPixels(pixels) || !this._withVectors.Contains(id) && texts.All(t => t.Text.Length == 0 || !t.IsInBalloon && this._HasData(t.Picture));
          break;
        case ClipStudioLayerKind.Vector:
          isDrawable &= this._HasPixels(pixels) || !this._withVectors.Contains(id);
          break;
        case ClipStudioLayerKind.FrameFolder:
          isDrawable = false;
          break;
        case ClipStudioLayerKind.ThreeDimensional or ClipStudioLayerKind.Other:
          isDrawable &= this._HasPixels(pixels);
          break;
      }
    } catch (InvalidDataException) {
      // One layer that is not understood does not keep the others from being read.
      isDrawable = false;
    }

    return new() {
      Name = row.Text("LayerName") ?? string.Empty,
      Kind = kind,
      BlendMode = isKnownMode ? mode : ClipStudioBlendMode.Normal,
      Opacity = Math.Clamp(row.Integer("LayerOpacity", 256), 0, 256) / 256f,
      IsVisible = (visibility & 1) != 0,
      IsClipped = row.IsSet("LayerClip"),
      IsMasked = (visibility & 2) != 0 && mask != 0,
      Text = texts.Count > 0 ? string.Join('\n', texts.Select(static t => t.Text)) : null,
      Children = kind is ClipStudioLayerKind.Folder or ClipStudioLayerKind.FrameFolder ? this._ReadChildren(row, seen, depth + 1) : [],
      IsDrawable = isDrawable || kind == ClipStudioLayerKind.StoryInfo,
      IsSkipped = isAnimated,
      Pixels = pixels,
      PixelOrigin = _Pair(row, "LayerRenderOffscrOffset", offset),
      Mask = mask,
      MaskOrigin = _Pair(row, "LayerMaskOffscrOffset", _Pair(row, "LayerMaskOffset", offset)),
      Offset = offset,
      Tint = _ReadTint(row),
      Border = border,
      Correction = correction,
      Gradient = gradient,
      Placement = placement,
      TextBlocks = texts
    };
  }

  private ClipStudioLayerKind _KindOf(long id, SqliteRow row) {
    var type = row.Integer("LayerType");
    return type switch {
      _PaperType => ClipStudioLayerKind.Paper,
      _StoryInfoType => ClipStudioLayerKind.StoryInfo,
      _RootType => ClipStudioLayerKind.Folder,
      _ when (row.Integer("LayerFolder") & 1) != 0 => row.IsSet("ComicFrameLineMipmap") ? ClipStudioLayerKind.FrameFolder : ClipStudioLayerKind.Folder,
      _ when row["TextLayerString"] != null => ClipStudioLayerKind.Text,
      _ when row.IsSet("GradationFillInfo") => ClipStudioLayerKind.Gradient,
      _ when row.IsSet("FilterLayerInfo") || (type & _CorrectionBit) != 0 => ClipStudioLayerKind.Correction,
      _ when row.IsSet("FirstLayerObject") => ClipStudioLayerKind.ThreeDimensional,
      _ when row.IsSet("ResizableImageInfo") => ClipStudioLayerKind.ImageMaterial,
      _ when this._withVectors.Contains(id) => ClipStudioLayerKind.Vector,
      _ when (type & _RasterBit) != 0 => ClipStudioLayerKind.Raster,

      // A layer for vectors on which nothing was drawn yet.
      0 when row["VectorNormalStrokeIndex"] != null => ClipStudioLayerKind.Vector,
      _ => ClipStudioLayerKind.Other
    };
  }

  private static (long X, long Y) _Pair(SqliteRow row, string prefix, (long X, long Y) start)
    => (start.X + (int)row.Integer(prefix + "X"), start.Y + (int)row.Integer(prefix + "Y"));

  private static ClipStudioTint? _ReadTint(SqliteRow row)
    => row.IsSet("DrawColorEnable") && _ReadColor(row, "DrawColorMain") is { } main ? new(main, _ReadColor(row, "DrawColorSub") ?? (255, 255, 255)) : null;

  /// <summary>Reads a colour, of whose 32 bits a channel the highest 8 count.</summary>
  private static (byte R, byte G, byte B)? _ReadColor(SqliteRow row, string prefix)
    => row[prefix + "Red"] is long r && row[prefix + "Green"] is long g && row[prefix + "Blue"] is long b ? ((byte)(r >> 24), (byte)(g >> 24), (byte)(b >> 24)) : null;

  /// <summary>Whether the document has data for the full size of these pixels.</summary>
  private bool _HasPixels(long mipmap) => this._LevelsOf(mipmap).Select(level => this._HasData(level.Offscreen)).FirstOrDefault();

  private bool _HasData(long offscreen) => this._offscreens.TryGetValue(offscreen, out var row) && this._container.TryGetExternal(row.Bytes("BlockData"), out _);

  /// <summary>The sizes in which pixels are stored, the full one first.</summary>
  private IEnumerable<(double Scale, long Offscreen)> _LevelsOf(long mipmap) {
    if (mipmap == 0 || !this._mipmaps.TryGetValue(mipmap, out var row))
      yield break;

    var id = row.Integer("BaseMipmapInfo");
    for (var i = 0; i < 32 && id != 0 && this._levels.TryGetValue(id, out var level); ++i) {
      yield return (level.Real("ThisScale") / 100, level.Integer("Offscreen"));
      id = level.Integer("NextIndex");
    }
  }

  /// <summary>The full size of these pixels, or null where the document has no data for them.</summary>
  public ClipStudioOffscreen? ReadPixels(long mipmap) => this._LevelsOf(mipmap).Select(level => this.ReadOffscreen(level.Offscreen)).FirstOrDefault() is { IsStored: true } result ? result : null;

  /// <summary>The smallest size of these pixels that is stored and not smaller than <paramref name="scale"/>, else the full one.</summary>
  public ClipStudioOffscreen? ReadPixels(long mipmap, double scale)
    => this._LevelsOf(mipmap).Where(level => level.Scale >= scale - 1e-9 && this._HasData(level.Offscreen)).OrderBy(static level => level.Scale).Select(level => this.ReadOffscreen(level.Offscreen)).FirstOrDefault()
       ?? this.ReadPixels(mipmap);

  /// <summary>A mask, which has a meaning even without data, or null where there is none.</summary>
  public ClipStudioOffscreen? ReadMask(long mipmap) => this._LevelsOf(mipmap).Select(level => this.ReadOffscreen(level.Offscreen)).FirstOrDefault();

  public ClipStudioOffscreen? ReadOffscreen(long id)
    => this._offscreens.TryGetValue(id, out var row)
      ? new(row.Bytes("Attribute"), this._container.TryGetExternal(row.Bytes("BlockData"), out var payload) ? payload : null)
      : null;
}
