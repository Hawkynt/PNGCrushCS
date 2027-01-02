using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;
using FileFormat.Png;
using FileFormat.Sqlite;

namespace FileFormat.ClipStudio;

/// <summary>Writes documents of CLIP STUDIO PAINT.</summary>
/// <remarks>
/// A new document has what the application itself puts into one: its tables, their description, the settings of the project and
/// the canvas, a root folder and one layer of pixels in all their sizes. The same picture always gives the same bytes.
/// </remarks>
public static class ClipStudioWriter {

  private const long _CanvasId = 1;
  private const long _ItemBankId = 1;
  private const long _CutBankId = 2;
  private const long _LayerCompManagerId = 3;
  private const long _RootId = 2;
  private const long _LayerId = 3;

  private const int _MaximumPreviewEdge = 2048;
  private const int _SmallestEdge = 128;
  private const int _FewestLevels = 4;
  private const int _ThumbnailEdge = 512;
  private const double _DefaultDpi = 72;

  /// <summary>An empty list of the layers that are shown beside the canvas.</summary>
  private static ReadOnlySpan<byte> _NoLightTable => "\u0001\u0001\u0001\u0008typename\u0006\0\0"u8;

  public static byte[] ToBytes(ClipStudioFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return (byte[])file.Data.Clone();
  }

  /// <summary>Makes a document whose one layer is the picture.</summary>
  internal static byte[] Assemble(RawImage image) {
    var pixels = (byte[])image.ToRgba32().Clone();
    for (var i = 0; i < pixels.Length; i += 4)
      if (pixels[i + 3] == 0) // no colour is kept for what cannot be seen
        pixels.AsSpan(i, 3).Clear();

    var dpi = image.Metadata?.DpiX is > 0 and < 100_000 and var found ? found : _DefaultDpi;
    return new Assembly(image.Width, image.Height, dpi, pixels).ToBytes();
  }

  private sealed class Assembly(int width, int height, double dpi, byte[] pixels) {

    private readonly SqliteWriter _database = new();
    private readonly List<(string Id, byte[] Payload)> _externals = [];

    /// <summary>The highest number given to a row of each table so far.</summary>
    private readonly Dictionary<string, long> _numbers = [];

    private readonly byte[] _seed = SHA256.HashData([.. BitConverter.GetBytes(width), .. BitConverter.GetBytes(height), .. SHA256.HashData(pixels)]);
    private int _ids;

    public byte[] ToBytes() {
      foreach (var statement in _ReadLines("NewDocument.sql"))
        if (statement.StartsWith("CREATE TABLE", StringComparison.Ordinal))
          this._database.AddTable(statement.TrimEnd(';'));
        else if (statement.StartsWith("CREATE INDEX", StringComparison.Ordinal))
          this._database.AddIndex(statement.TrimEnd(';'));

      this._AddProject();
      this._AddCanvas();

      // The sizes of the picture: each is half the one before, at least four, and down to a small one.
      List<(int Width, int Height, byte[] Pixels)> sizes = [(width, height, pixels)];
      while (sizes.Count < _FewestLevels || Math.Max(sizes[^1].Width, sizes[^1].Height) > _SmallestEdge)
        sizes.Add(_Halve(sizes[^1]));

      this._AddLayer(_RootId, 256, "", isFolder: true, sizes);
      this._AddLayer(_LayerId, 1, "Layer 1", isFolder: false, sizes);
      this._AddPreview(sizes.First(static s => Math.Max(s.Width, s.Height) <= _MaximumPreviewEdge));
      this._AddDescriptions();

      var offsets = ClipStudioContainer.OffsetsOf(this._externals);
      for (var i = 0; i < offsets.Length; ++i)
        this._database.AddRow("ExternalChunk", ("ExternalID", this._externals[i].Id), ("Offset", offsets[i]));
      return ClipStudioContainer.Assemble(this._NewId(), this._externals, this._database.ToBytes());
    }

    /// <summary>Makes an id in the shape of a random UUID, but always the same ones for the same picture.</summary>
    private byte[] _NewId() {
      var result = SHA256.HashData([.. this._seed, .. BitConverter.GetBytes(this._ids++)])[..16];
      result[6] = (byte)(result[6] & 0x0F | 0x40);
      result[8] = (byte)(result[8] & 0x3F | 0x80);
      return result;
    }

    private long _NextNumber(string table) => this._numbers[table] = this._numbers.GetValueOrDefault(table) + 1;

    /// <summary>What the application says of a comic, which it writes for every project and canvas.</summary>
    private static readonly (string, object?)[] _Story = [
      ("ComicStoryStoryName", ""), ("ComicStoryUseStoryIndex", 0L), ("ComicStoryStoryIndex", 1L), ("ComicStorySubTitle", ""),
      ("ComicStoryStoryPosition", 1L), ("ComicStoryAuthorName", ""), ("ComicStoryAuthorPosition", 2L), ("ComicStoryUsePageNumber", 0L),
      ("ComicStoryPageNumberStart", 1L), ("ComicStoryPageNumberPosition", 3L), ("ComicStoryNombreStart", 1L), ("ComicStoryNombreFont", ""),
      ("ComicStoryNombreFontSize", 9.0), ("ComicStoryNombreFontPostScriptName", ""), ("ComicStoryUseShownNombre", 0L),
      ("ComicStoryNombrePosition", 5L), ("ComicStoryNombrePrefix", ""), ("ComicStoryNombreSuffix", ""), ("ComicStoryUseHiddenNombre", 0L),
      ("ComicStoryNombreColor", 0L), ("ComicStoryNombreUseEdge", 0L), ("ComicStoryNombreEdgeWidth", 0.5), ("ComicStoryNombreEdgeUnit", 2L),
      ("ComicStoryYPageNombreOffset", 5.0), ("ComicStoryYPageNombreOffsetUnit", 2L), ("ComicStoryXPageNombreOffset", 0.0), ("ComicStoryXPageNombreOffsetUnit", 2L)
    ];

    private void _AddProject() => this._database.AddRow("Project", [
      ("ProjectInternalVersion", "1.1.0"), ("ProjectName", ""), ("ProjectCanvas", _CanvasId), ("ProjectItemBank", _ItemBankId),
      ("ProjectCutBank", _CutBankId), ("ProjectLayerCompManager", _LayerCompManagerId), ("ProjectRootCanvasNode", 0L),
      .. _Story,
      ("DefaultPageUnit", 0L), ("DefaultPageWidth", (double)width), ("DefaultPageHeight", (double)height), ("DefaultPageResolution", dpi),
      ("DefaultPageChannelBytes", 1L), ("DefaultPageChannelOrder", 33L), ("DefaultPageColorType", 0L), ("DefaultPageBlackChecked", 1L),
      ("DefaultPageWhiteChecked", 1L), ("DefaultPageToneLine", 60.0), ("DefaultPageUsePaper", 0L), ("DefaultPagePaperRed", 0xFFFFFFFFL),
      ("DefaultPagePaperGreen", 0xFFFFFFFFL), ("DefaultPagePaperBlue", 0xFFFFFFFFL), ("DefaultPageUseTemplate", 0L), ("DefaultPageTemplatePath", ""),
      ("DefaultPageTemplatePath2", ""), ("DefaultPageTemplateName", ""), ("DefaultPageIsUserTemplate", 0L), ("DefaultPageDoublePage", 0L),
      ("DefaultPagePresetID", ""), ("DefaultPageCheckBookBinding", 0L), ("DefaultPageCelUseTemplate", 0L), ("DefaultPageCelTemplatePath", ""),
      ("DefaultPageCelTemplatePath2", ""), ("DefaultPageCelTemplateName", ""), ("DefaultPageCelTemplateUUID", ""), ("DefaultPageCelIsUserTemplate", 0L),
      ("DefaultPageUseCropFrame", 0L), ("DefaultPageTemplateUUID", ""), ("DefaultPageUseDefaultCoverInfo", 0L), ("DefaultPageSettingType", "Illust"),
      ("DefaultPageRecordTimeLapse", 0L), ("DefaultPageTimeLapseCodec", 0L)
    ]);

    private void _AddCanvas() {
      this._database.AddRow("Canvas", [
        ("MainId", _CanvasId), ("CanvasUnit", 0L), ("CanvasWidth", (double)width), ("CanvasHeight", (double)height), ("CanvasResolution", dpi),
        ("CanvasChannelBytes", 1L), ("CanvasDefaultChannelOrder", 33L), ("CanvasRootFolder", _RootId), ("CanvasCurrentLayer", _LayerId),
        ("CanvasDoSimulateColor", 0L), ("CanvasSimulateRenderingIntent", 1L), ("CanvasSimulateUseLibraryType", 2L), ("CanvasUseColorAdjustment", 0L),
        ("CanvasDefaultColorTypeIndex", 0L), ("CanvasDefaultColorBlackChecked", 1L), ("CanvasDefaultColorWhiteChecked", 1L), ("CanvasDefaultToneLine", 60.0),
        ("CanvasDoublePage", 0L), ("CanvasRenderMipmapForceSaved", 0L), ("CanvasWorkTime", 0L), ("ComicBindPosition", 1L), ("ComicHasComicCover", 0L),
        ("ComicHasDoubleCover", 0L), ("ComicPageIndex", 0L), ("ComicIsLeftPage", 1L),
        .. _Story,
        ("TimeLapseCodec", 0L)
      ]);
      this._database.AddRow("CanvasItemBank", ("MainId", _ItemBankId), ("ModelBankMainIndex", 0L), ("BankRootItemMainIndex", 0L));
      this._database.AddRow("AnimationCutBank", ("MainId", _CutBankId), ("FirstTimeLine", 0L), ("FirstScenario", 0L), ("CurrentIndex", 0L), ("Enable", 0L));
      this._database.AddRow("LayerCompManager", ("MainId", _LayerCompManagerId), ("FirstLayerCompIndex", 0L), ("LastStateLayerCompIndex", 0L), ("AppliedLayerCompIndex", -1L));
      this._numbers["Canvas"] = this._numbers["Project"] = 1;
    }

    private void _AddPreview((int Width, int Height, byte[] Pixels) size) {
      var png = PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = size.Width, Height = size.Height, Format = PixelFormat.Rgba32, PixelData = size.Pixels }));
      this._database.AddRow("CanvasPreview",
        ("MainId", this._NextNumber("CanvasPreview")), ("CanvasId", _CanvasId), ("ImageType", 1L),
        ("ImageWidth", (long)size.Width), ("ImageHeight", (long)size.Height), ("ImageData", png)
      );
    }

    /// <summary>Tells the application of each table and column, which it wants to know apart from the tables themselves.</summary>
    private void _AddDescriptions() {
      foreach (var line in _ReadLines("ParamScheme.tsv"))
        this._database.AddRow("ParamScheme", [.. _ParameterColumns.Zip(line.Split('\t'), static (column, cell)
          => (column, cell == "\\N" ? null : column is "TableName" or "LabelName" or "LinkTable" ? cell : (object?)long.Parse(cell)))]);

      foreach (var line in _ReadLines("ElemScheme.tsv"))
        if (line.Split('\t') is [var table, var kind])
          this._database.AddRow("ElemScheme", ("TableName", table), ("ElemType", long.Parse(kind)), ("MaxIndex", this._numbers.GetValueOrDefault(table)));

      foreach (var (table, column) in _ExternalColumns)
        this._database.AddRow("ExternalTableAndColumnName", ("TableName", table), ("ColumnName", column));
    }

    private static readonly string[] _ParameterColumns = [
      "TableName", "LabelName", "DataType", "Flag", "OwnerType", "LockType", "LockSpecified", "AlternativeLockType", "AlternativeLockSpecified", "LinkTable"
    ];

    /// <summary>The columns that only name a chunk with the data.</summary>
    private static readonly (string, string)[] _ExternalColumns = [
      ("Offscreen", "BlockData"), ("VectorObjectList", "VectorData"), ("Canvas3DModelBank", "BankData"), ("Canvas3DModelLoader", "ModelData"),
      ("Track", "TrackActionMixer"), ("Track", "TrackActionMixer2"), ("CanvasItemBinary", "ItemBinaryData"), ("Manager3DOd", "SceneData"),
      ("ModelData3D", "Layer3DModelData"), ("TimeLapseBlob", "BlobData")
    ];

    private void _AddLayer(long id, long type, string name, bool isFolder, List<(int Width, int Height, byte[] Pixels)> sizes) {
      // A folder has the same row of sizes, but no data for them.
      var mipmap = this._NextNumber("Mipmap");
      var first = this._numbers.GetValueOrDefault("MipmapInfo") + 1;
      for (var i = 0; i < sizes.Count; ++i)
        this._database.AddRow("MipmapInfo",
          ("MainId", this._NextNumber("MipmapInfo")), ("CanvasId", _CanvasId), ("LayerId", id), ("ThisScale", 100.0 / (1L << i)),
          ("Offscreen", this._AddOffscreen(id, sizes[i].Width, sizes[i].Height, isFolder ? null : sizes[i].Pixels, isStored: !isFolder)),
          ("NextIndex", i < sizes.Count - 1 ? first + i + 1 : 0L)
        );
      this._database.AddRow("Mipmap", ("MainId", mipmap), ("CanvasId", _CanvasId), ("LayerId", id), ("MipmapCount", (long)sizes.Count), ("BaseMipmapInfo", first));

      var uuid = Convert.ToHexString(this._NewId()).ToLowerInvariant();
      this._database.AddRow("Layer", [
        ("MainId", id), ("CanvasId", _CanvasId), ("LayerName", name), ("LayerType", type), ("LayerLock", 0L), ("LayerClip", 0L), ("LayerMasking", isFolder ? 32L : 0L),
        ("LayerOffsetX", 0L), ("LayerOffsetY", 0L), ("LayerRenderOffscrOffsetX", 0L), ("LayerRenderOffscrOffsetY", 0L),
        ("LayerMaskOffsetX", 0L), ("LayerMaskOffsetY", 0L), ("LayerMaskOffscrOffsetX", 0L), ("LayerMaskOffscrOffsetY", 0L),
        ("LayerOpacity", 256L), ("LayerComposite", 0L), ("LayerUsePaletteColor", 0L), ("LayerNoticeablePaletteColor", 0L),
        ("LayerPaletteRed", 0L), ("LayerPaletteGreen", 0L), ("LayerPaletteBlue", 0L), ("LayerFolder", isFolder ? 1L : 0L), ("LayerVisibility", 1L),
        ("LayerSelect", 0L), ("LayerNextIndex", 0L), ("LayerFirstChildIndex", isFolder ? _LayerId : 0L),
        ("LayerUuid", $"{uuid[..10]}-{uuid[10..14]}-{uuid[14..18]}-{uuid[18..22]}-{uuid[22..]}"), // grouped as the application does
        ("LayerRenderMipmap", mipmap), ("LayerLayerMaskMipmap", 0L), ("LayerRenderThumbnail", this._AddThumbnail(id)), ("LayerLayerMaskThumbnail", 0L),
        .. isFolder ? default(ReadOnlySpan<(string, object?)>) : [
          ("LightTableInfo", _NoLightTable.ToArray()), ("LayerColorTypeIndex", 0L), ("LayerColorTypeBlackChecked", 1L), ("LayerColorTypeWhiteChecked", 1L)
        ]
      ]);
      this._numbers["Layer"] = id;
    }

    /// <summary>Adds a small picture that is still clear, and tells the application to draw it.</summary>
    private long _AddThumbnail(long layer) {
      const long TO_BE_DRAWN = 5;
      const long HIGHEST_BIT = 0x80000000;
      var number = this._NextNumber("LayerThumbnail");
      this._database.AddRow("LayerThumbnail", [
        ("MainId", number), ("CanvasId", _CanvasId), ("LayerId", layer),
        ("ThumbnailSmallerNeedRefresh", TO_BE_DRAWN), ("ThumbnailSmallNeedRefresh", TO_BE_DRAWN), ("ThumbnailMiddleNeedRefresh", TO_BE_DRAWN),
        ("ThumbnailLargeNeedRefresh", TO_BE_DRAWN), ("ThumbnailLargerNeedRefresh", TO_BE_DRAWN), ("ThumbnailMiddle2xNeedRefresh", TO_BE_DRAWN),
        ("ThumbnailLarger2xNeedRefresh", TO_BE_DRAWN), ("ThumbnailSmallerNeedRefresh1", TO_BE_DRAWN), ("ThumbnailSmallNeedRefresh1", TO_BE_DRAWN),
        ("ThumbnailMiddleNeedRefresh1", TO_BE_DRAWN), ("ThumbnailLargeNeedRefresh1", TO_BE_DRAWN), ("ThumbnailLargerNeedRefresh1", TO_BE_DRAWN),
        ("ThumbnailMiddle2xNeedRefresh1", TO_BE_DRAWN), ("ThumbnailLarger2xNeedRefresh1", TO_BE_DRAWN),
        ("ThumbnailDrewMode", 0L), ("ThumbnailFixMode", -1L), ("ThumbnailCanvasWidth", (long)width), ("ThumbnailCanvasHeight", (long)height),
        ("ThumbnailUseDrawColor", 0L), ("ThumbnailMainColorRed", 0L), ("ThumbnailMainColorGreen", 0L), ("ThumbnailMainColorBlue", 0L),
        ("ThumbnailSubColorRed", 0L), ("ThumbnailSubColorGreen", 0L), ("ThumbnailSubColorBlue", 0L),
        ("ThumbnailOffscreen", this._AddOffscreen(layer, _ThumbnailEdge, _ThumbnailEdge, null, isStored: true)),
        ("ThumbnailColorTypeIndex", 0L), ("ThumbnailColorTypeBlack", 1L), ("ThumbnailColorTypeWhite", 1L),
        ("ThumbnailPrewviewColorTypeIndex", 0L), ("ThumbnailPrewviewColorTypeBlack", 1L), ("ThumbnailPrewviewColorTypeWhite", 1L),
        ("ThumbnailPrewviewColorTypeOpacity", 1L), ("ThumbnailPrewviewColorTypeImage", HIGHEST_BIT), ("ThumbnailPrewviewColorTypeAlpha", HIGHEST_BIT),
        ("ThumbnailPrewviewMaskBinarize", 0L), ("ThumbnailPrewviewMaskThreshold", HIGHEST_BIT),
        ("ThumbnailDrewUseCanvasAspect0", 1L), ("ThumbnailDrewUseCanvasAspect1", 1L)
      ]);
      return number;
    }

    /// <summary>Adds pixels. Those that are not stored name a chunk that the file does not have.</summary>
    private long _AddOffscreen(long layer, int width, int height, byte[]? pixels, bool isStored) {
      var (attribute, payload) = ClipStudioOffscreen.Write(width, height, pixels);
      var id = "extrnlid" + Convert.ToHexString(this._NewId());
      if (isStored)
        this._externals.Add((id, payload));

      var number = this._NextNumber("Offscreen");
      this._database.AddRow("Offscreen", ("MainId", number), ("CanvasId", _CanvasId), ("LayerId", layer), ("Attribute", attribute), ("BlockData", Encoding.ASCII.GetBytes(id)));
      return number;
    }
  }

  /// <summary>Makes each square of two by two pixels one, in which clear pixels do not count for the colour.</summary>
  private static (int Width, int Height, byte[] Pixels) _Halve((int Width, int Height, byte[] Pixels) image) {
    var (width, height) = (Math.Max(image.Width / 2, 1), Math.Max(image.Height / 2, 1));
    var result = new byte[4 * width * height];
    Span<int> sum = stackalloc int[4];
    for (int y = 0, at = 0; y < height; ++y)
      for (var x = 0; x < width; ++x, at += 4) {
        sum.Clear();
        for (var i = 0; i < 4; ++i) {
          var source = 4 * (Math.Min(2 * y + (i >> 1), image.Height - 1) * image.Width + Math.Min(2 * x + (i & 1), image.Width - 1));
          var alpha = image.Pixels[source + 3];
          for (var c = 0; c < 3; ++c)
            sum[c] += image.Pixels[source + c] * alpha;
          sum[3] += alpha;
        }

        if (sum[3] == 0)
          continue;

        for (var c = 0; c < 3; ++c)
          result[at + c] = (byte)((sum[c] + sum[3] / 2) / sum[3]);
        result[at + 3] = (byte)((sum[3] + 2) / 4);
      }

    return (width, height, result);
  }

  private static IEnumerable<string> _ReadLines(string name) {
    using var stream = typeof(ClipStudioWriter).Assembly.GetManifestResourceStream("FileFormat.ClipStudio." + name)
      ?? throw new InvalidOperationException($"{name} is not in the assembly.");
    using var reader = new StreamReader(stream, Encoding.UTF8);
    while (reader.ReadLine() is { } line)
      yield return line;
  }
}
