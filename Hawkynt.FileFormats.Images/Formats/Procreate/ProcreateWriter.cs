using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Procreate;

/// <summary>Puts Procreate documents together.</summary>
public static class ProcreateWriter {

  private const int _TileSize = 256;

  /// <summary>The longer edge of the small picture the application makes.</summary>
  private const int _ThumbnailSize = 1024;

  private const double _DefaultDpi = 132;

  /// <summary>The time every part is given, so that the same picture always makes the same file.</summary>
  private static readonly DateTimeOffset _PartTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

  public static byte[] ToBytes(ProcreateFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data[..];
  }

  /// <summary>Makes a document with the picture as its only layer and as its flattened picture.</summary>
  internal static byte[] Assemble(RawImage image) {
    var rgba = image.ToRgba32();
    var hash = SHA256.HashData(rgba);
    var layer = _NewId(hash, 0);
    var composite = _NewId(hash, 1);

    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true, Encoding.UTF8)) {
      var isOpaque = true;
      for (var at = 3; at < image.Width * image.Height * 4 && isOpaque; at += 4)
        isOpaque = rgba[at] == 255;

      _Add(archive, ProcreatePackage.DocumentPart, BinaryPropertyList.Write(_Document(image, layer, composite, _NewId(hash, 2), isOpaque)));
      _Add(archive, ProcreatePackage.ThumbnailPart, _Thumbnail(rgba, image.Width, image.Height));
      for (var row = 0; row * _TileSize < image.Height; ++row)
        for (var column = 0; column * _TileSize < image.Width; ++column) {
          if (_Tile(rgba, image.Width, image.Height, column, row) is not { } tile)
            continue;

          var packed = Lzo1x.Compress(tile);
          foreach (var id in (string[])[layer, composite])
            _Add(archive, string.Create(CultureInfo.InvariantCulture, $"{id}/{column}~{row}.chunk"), packed);
        }
    }

    return memory.ToArray();
  }

  private static void _Add(ZipArchive archive, string name, byte[] data) {
    var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
    entry.LastWriteTime = _PartTime;
    using var stream = entry.Open();
    stream.Write(data);
  }

  private static string _NewId(byte[] hash, byte which) {
    var bytes = SHA256.HashData([.. hash, which]).AsSpan(0, 16);
    bytes[7] = (byte)(bytes[7] & 15 | 0x40);
    bytes[8] = (byte)(bytes[8] & 63 | 0x80);
    return new Guid(bytes).ToString("D").ToUpperInvariant();
  }

  /// <summary>One square of the canvas, whose first row is its lowest, premultiplied; null where nothing is to be seen.</summary>
  private static byte[]? _Tile(byte[] rgba, int width, int height, int column, int row) {
    var left = column * _TileSize;
    var bottom = row * _TileSize;
    var (tileWidth, tileHeight) = (Math.Min(_TileSize, width - left), Math.Min(_TileSize, height - bottom));
    var result = new byte[tileWidth * tileHeight * 4];
    var isEmpty = true;
    for (int y = 0, to = 0; y < tileHeight; ++y) {
      var from = ((height - 1 - bottom - y) * width + left) * 4;
      for (var x = 0; x < tileWidth; ++x, from += 4, to += 4) {
        int alpha = rgba[from + 3];
        if (alpha == 0)
          continue;

        isEmpty = false;
        for (var i = 0; i < 3; ++i)
          result[to + i] = (byte)((rgba[from + i] * alpha + 127) / 255);
        result[to + 3] = (byte)alpha;
      }
    }

    return isEmpty ? null : result;
  }

  /// <summary>The picture made to fit 1024 dots, each the mean of what it covers.</summary>
  private static byte[] _Thumbnail(byte[] rgba, int width, int height) {
    var longer = Math.Max(width, height);
    var (smallWidth, smallHeight) = longer <= _ThumbnailSize
      ? (width, height)
      : (Math.Max(1, (int)((long)width * _ThumbnailSize / longer)), Math.Max(1, (int)((long)height * _ThumbnailSize / longer)));

    var result = new byte[smallWidth * smallHeight * 4];
    for (int y = 0, to = 0; y < smallHeight; ++y) {
      var (top, bottom) = ((int)((long)y * height / smallHeight), (int)((long)(y + 1) * height / smallHeight));
      for (var x = 0; x < smallWidth; ++x, to += 4) {
        var (left, right) = ((int)((long)x * width / smallWidth), (int)((long)(x + 1) * width / smallWidth));
        long red = 0, green = 0, blue = 0, alpha = 0;
        for (var v = top; v < bottom; ++v)
          for (int u = left, at = (v * width + left) * 4; u < right; ++u, at += 4) {
            int own = rgba[at + 3];
            (red, green, blue, alpha) = (red + rgba[at] * own, green + rgba[at + 1] * own, blue + rgba[at + 2] * own, alpha + own);
          }

        if (alpha == 0)
          continue;
        var count = (long)(bottom - top) * (right - left);
        (result[to], result[to + 1], result[to + 2], result[to + 3]) = (
          (byte)((red + alpha / 2) / alpha), (byte)((green + alpha / 2) / alpha), (byte)((blue + alpha / 2) / alpha), (byte)((alpha + count / 2) / count));
      }
    }

    return PngWriter.ToBytes(PngFile.FromRawImage(new RawImage { Width = smallWidth, Height = smallHeight, Format = PixelFormat.Rgba32, PixelData = result }));
  }

  /// <summary>Everything a document of version 2 says about itself, in the words of the application.</summary>
  private static Dictionary<string, object> _Document(RawImage image, string layerId, string compositeId, string maskId, bool isOpaque) {
    var archive = new Archiver();
    var root = archive.Reserve();
    var (width, height) = (image.Width, image.Height);
    var size = string.Create(CultureInfo.InvariantCulture, $"{{{width}, {height}}}");
    var whole = _Numbers(0, 0, width, height);
    var metadata = image.Metadata;

    var layer = _Layer("Layer 1", layerId, 0, whole);
    var composite = _Layer(null, compositeId, 1, whole);
    var mask = _Layer(null, maskId, 2, _Numbers(0, 0, 0, 0));
    var dpi = metadata?.DpiX is > 0 and < 1e6 and var stated ? stated : _DefaultDpi;
    var (profileName, profile) = metadata?.IccProfile is { Length: > 128 } icc ? (metadata.IccProfileName ?? "ICC", icc) : (ProcreateColorProfile.Name, ProcreateColorProfile.Srgb);

    archive.Set(root, new() {
      ["$class"] = archive.Class("SilicaDocument", "ValkyrieDocument", "NSObject"),
      ["SilicaDocumentArchiveDPIKey"] = dpi,
      ["SilicaDocumentArchiveUnitKey"] = 0,
      ["SilicaDocumentTrackedTimeKey"] = 0d,
      ["SilicaDocumentVideoPurgedKey"] = false,
      ["SilicaDocumentVideoSegmentInfoKey"] = archive.Add(new Dictionary<string, object> {
        ["$class"] = archive.Class("VideoSegmentInfo", "NSObject"),
        ["bitrate"] = archive.Add(3240000d),
        ["codec"] = 1,
        ["codec2020"] = 1,
        ["colorSpace"] = 1,
        ["frameSize"] = archive.Add(size),
        ["framesPerSecond"] = 30,
        ["qualityPreferenceKey"] = archive.Add("pro50.vqGood"),
        ["resolutionPreferenceKey"] = archive.Add("pro50.vr1080"),
        ["sourceOrientation"] = 1
      }),
      ["animation"] = archive.Add(new Dictionary<string, object> {
        ["$class"] = archive.Class("ValkyrieDocumentAnimation", "NSObject"),
        ["animationMode"] = 0,
        ["frameRate"] = 15,
        ["onionSkinCount"] = 12,
        ["onionSkinOpacity"] = 0.6f,
        ["playbackDirection"] = 0,
        ["playbackMode"] = 1,
        ["primaryMixed"] = false
      }),
      ["authorName"] = _Text(ProcreateFile.AuthorKey),
      ["backgroundColor"] = archive.Add(_Color(1, 1, 1, 1)),
      ["backgroundColorHSBA"] = archive.Add(_Color(0, 0, 1, 1)),
      ["backgroundHidden"] = !isOpaque,
      ["colorProfile"] = archive.Add(new Dictionary<string, object> {
        ["$class"] = archive.Class("ValkyrieColorProfile", "NSObject"),
        ["SiColorProfileArchiveICCDataKey"] = profile,
        ["SiColorProfileArchiveICCNameKey"] = archive.Add(profileName)
      }),
      ["composite"] = composite,
      ["drawingguide"] = Archiver.Nothing,
      ["faceBackgroundHidden"] = false,
      ["featureSet"] = 1,
      ["flippedHorizontally"] = false,
      ["flippedVertically"] = false,
      ["isFirstItemAnimationForeground"] = false,
      ["isLastItemAnimationBackground"] = false,
      ["layers"] = _Array("NSMutableArray", layer),
      ["mask"] = mask,
      ["name"] = _Text(ProcreateFile.TitleKey),
      ["orientation"] = (int)ProcreateOrientation.Upright,
      ["primaryItem"] = layer,
      ["reference3D"] = false,
      ["referenceAnchor"] = 0,
      ["referenceCorner"] = 0,
      ["referenceDocked"] = false,
      ["referenceOrientation"] = 0,
      ["referenceSize"] = archive.Add("{0, 0}"),
      ["referenceVisibility"] = false,
      ["selectedLayer"] = layer,
      ["selectedSamplerLayer"] = Archiver.Nothing,
      ["size"] = archive.Add(size),
      ["solo"] = Archiver.Nothing,
      ["strokeCount"] = archive.Add(0),
      ["tileSize"] = _TileSize,
      ["unwrappedLayers"] = _Array("NSArray", layer),
      ["userSavedSelectionMasks"] = _Array("NSMutableArray"),
      ["version"] = 2,
      ["videoCodec2020Key"] = 1,
      ["videoCodecKey"] = 1,
      ["videoEnabled"] = false,
      ["videoQualityKey"] = archive.Add("pro50.vqGood"),
      ["videoResolutionKey"] = archive.Add("pro50.vr1080")
    });
    return archive.Finish(root);

    PropertyListUid _Text(string keyword)
      => metadata?.TextEntries.FirstOrDefault(entry => entry.Keyword == keyword).Text is { Length: > 0 } text ? archive.Add(text) : Archiver.Nothing;

    PropertyListUid _Array(string kind, params PropertyListUid[] members) => archive.Add(new Dictionary<string, object> {
      ["$class"] = kind == "NSArray" ? archive.Class(kind, "NSObject") : archive.Class(kind, "NSArray", "NSObject"),
      ["NS.objects"] = members.Cast<object>().ToArray()
    });

    PropertyListUid _Layer(string? name, string id, int type, byte[] contents) => archive.Add(new Dictionary<string, object> {
      ["$class"] = archive.Class("SilicaLayer", "ValkyrieLayer", "NSObject"),
      ["UUID"] = archive.Add(id),
      ["animationHeldLength"] = 0,
      ["blend"] = 0,
      ["bundledImagePath"] = Archiver.Nothing,
      ["bundledMaskPath"] = Archiver.Nothing,
      ["bundledVideoPath"] = Archiver.Nothing,
      ["clipped"] = false,
      ["contentsRect"] = archive.Add(contents),
      ["contentsRectValid"] = true,
      ["document"] = root,
      ["extendedBlend"] = 0,
      ["extendedBlend2"] = 0,
      ["hidden"] = false,
      ["locked"] = false,
      ["mask"] = Archiver.Nothing,
      ["name"] = name == null ? Archiver.Nothing : archive.Add(name),
      ["opacity"] = 1f,
      ["perspectiveAssisted"] = false,
      ["preserve"] = false,
      ["private"] = false,
      ["sizeHeight"] = height,
      ["sizeWidth"] = width,
      ["text"] = Archiver.Nothing,
      ["textPDF"] = Archiver.Nothing,
      ["textureSet"] = Archiver.Nothing,
      ["transform"] = archive.Add(_Numbers(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)),
      ["type"] = type,
      ["version"] = 4,
      ["videoTime"] = archive.Add(new Dictionary<string, object> {
        ["$class"] = archive.Class("NSDictionary", "NSObject"),
        ["NS.keys"] = new object[] { archive.Add("flags"), archive.Add("value"), archive.Add("timescale"), archive.Add("epoch") },
        ["NS.objects"] = new object[] { archive.Add(0), archive.Add(0), archive.Add(0), archive.Add(0) }
      })
    });
  }

  private static byte[] _Numbers(params double[] values) {
    var result = new byte[values.Length * 8];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteDoubleLittleEndian(result.AsSpan(i * 8), values[i]);
    return result;
  }

  private static byte[] _Color(params float[] values) {
    var result = new byte[values.Length * 4];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteSingleLittleEndian(result.AsSpan(i * 4), values[i]);
    return result;
  }

  /// <summary>Lists objects the way <c>NSKeyedArchiver</c> does.</summary>
  private sealed class Archiver {

    public static PropertyListUid Nothing => new(0);

    private readonly List<object> _objects = ["$null"];
    private readonly Dictionary<string, PropertyListUid> _classes = [];

    public PropertyListUid Reserve() => this.Add("$null");

    public PropertyListUid Add(object value) {
      this._objects.Add(value);
      return new(this._objects.Count - 1);
    }

    public void Set(PropertyListUid at, Dictionary<string, object> value) => this._objects[at.Index] = value;

    public PropertyListUid Class(params string[] names)
      => this._classes.TryGetValue(names[0], out var known) ? known : this._classes[names[0]] = this.Add(new Dictionary<string, object> { ["$classname"] = names[0], ["$classes"] = names.Cast<object>().ToArray() });

    public Dictionary<string, object> Finish(PropertyListUid root) => new() {
      ["$archiver"] = "NSKeyedArchiver",
      ["$objects"] = this._objects.ToArray(),
      ["$top"] = new Dictionary<string, object> { ["root"] = root },
      ["$version"] = 100000
    };
  }
}
