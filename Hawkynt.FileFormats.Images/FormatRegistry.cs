using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.ComicArchive;
using FileFormat.Core;
using FileFormat.EsriCompactCache;
using FileFormat.EsriRaster;
using FileFormat.Gould;
using FileFormat.ImagicStack;
using FileFormat.SrtmHgt;

namespace Hawkynt.FileFormats.Images;

/// <summary>
/// Public, zero-runtime-reflection registry of all image formats discovered at compile time
/// by <c>FileFormat.Registry.Generator</c>. Provides:
/// <list type="bullet">
///   <item>Format detection from <see cref="ReadOnlySpan{T}">bytes</see>, <see cref="Stream"/>s, file paths, extensions, or MIME types</item>
///   <item>Format → file-extension and format → MIME-type lookups (and reverse)</item>
///   <item>High-level <see cref="Read(FileInfo)"/> / <see cref="Write(RawImage, ImageFormat)"/> convenience helpers</item>
///   <item>Programmatic enumeration of every supported format</item>
/// </list>
/// </summary>
public static class FormatRegistry {

  private static readonly Dictionary<ImageFormat, FormatEntry> _byFormat = new();

  /// <summary>The format an extension names on its own: the first to claim it, except where a later one is better known by it.</summary>
  private static readonly Dictionary<string, ImageFormat> _byExtension = new(StringComparer.OrdinalIgnoreCase) { [".ras"] = ImageFormat.SunRaster };

  /// <summary>Every format that claims an extension, in registration order.</summary>
  /// <remarks>
  /// An extension does not name a format. Fifty-odd of them here are claimed by two or more — .pbm
  /// is both an Amiga IFF chunk and a Netpbm bitmap, .iff is six different things — and keeping
  /// only the first meant every other reader for that extension was unreachable, however correct
  /// it was. Holding all of them lets a caller try each against the actual bytes, which is what
  /// tells them apart.
  /// </remarks>
  private static readonly Dictionary<string, List<ImageFormat>> _candidatesByExtension = new(StringComparer.OrdinalIgnoreCase);

  private static void _AddExtension(string extension, ImageFormat format) {
    _byExtension.TryAdd(extension, format);

    if (!_candidatesByExtension.TryGetValue(extension, out var candidates))
      _candidatesByExtension[extension] = candidates = [];

    if (!candidates.Contains(format))
      candidates.Add(format);
  }
  private static readonly Dictionary<string, ImageFormat> _byMimeType = new(StringComparer.OrdinalIgnoreCase);
  private static SignatureEntry[] _signatureEntries = Array.Empty<SignatureEntry>();
  private static readonly List<SignatureEntry> _detectionOnlyEntries = new();

  private readonly record struct SignatureEntry(
    ImageFormat Format,
    MagicSignature[] MagicSignatures,
    Func<byte[], bool?>? MatchesSignature,
    int DetectionPriority);

  static FormatRegistry() => FormatRegistration.Initialize();

  // ============================================================================================
  // Internal registration API — called only by source-generated code in FormatRegistration.g.cs
  // ============================================================================================

  internal static void Register(FormatEntry entry) {
    if (entry.Format != ImageFormat.Unknown) _byFormat.TryAdd(entry.Format, entry);
    foreach (var ext in entry.AllExtensions) _AddExtension(ext, entry.Format);
    foreach (var mime in entry.MimeTypes) _byMimeType.TryAdd(mime, entry.Format);
  }

  internal static void RegisterDetectionOnly(
    ImageFormat format, string name, string[] extensions, string[] mimeTypes,
    MagicSignature[] magicSignatures, Func<byte[], bool?>? matchesSignature, int detectionPriority) {
    foreach (var ext in extensions) _AddExtension(ext, format);
    foreach (var mime in mimeTypes) _byMimeType.TryAdd(mime, format);
    _detectionOnlyEntries.Add(new(format, magicSignatures, matchesSignature, detectionPriority));
  }

  internal static void AugmentMultiImage(
    ImageFormat format,
    Func<FileInfo, int> getImageCount,
    Func<FileInfo, int, RawImage?> loadRawImageAtIndex,
    Func<FileInfo, IReadOnlyList<RawImage>?> loadAllRawImages) {
    if (!_byFormat.TryGetValue(format, out var existing)) return;
    _byFormat[format] = existing with {
      GetImageCount = getImageCount,
      LoadRawImageAtIndex = loadRawImageAtIndex,
      LoadAllRawImages = loadAllRawImages,
    };
  }

  internal static void AugmentInfoReader(ImageFormat format, Func<byte[], ImageInfo?> readImageInfo) {
    if (!_byFormat.TryGetValue(format, out var existing)) return;
    _byFormat[format] = existing with { ReadImageInfo = readImageInfo };
  }

  internal static void AugmentChunkLayout(ImageFormat format, Func<byte[], IReadOnlyList<ChunkSpan>> enumerateChunks) {
    if (!_byFormat.TryGetValue(format, out var existing)) return;
    _byFormat[format] = existing with { EnumerateChunks = enumerateChunks };
  }

  internal static void AugmentChunkRewriter(ImageFormat format, Func<byte[], IReadOnlyList<ChunkRewriteRule>, byte[]> rewriteChunks) {
    if (!_byFormat.TryGetValue(format, out var existing)) return;
    _byFormat[format] = existing with { RewriteChunks = rewriteChunks };
  }

  internal static void AugmentChunkPlanRewriter(ImageFormat format, Func<byte[], ChunkRewritePlan, ChunkRewriteResult> applyChunkPlan) {
    if (!_byFormat.TryGetValue(format, out var existing)) return;
    _byFormat[format] = existing with { ApplyChunkPlan = applyChunkPlan };
  }

  /// <summary>Builds the priority-sorted signature table after all registrations are complete.
  /// Called by <see cref="FormatRegistration.Initialize"/>.</summary>
  internal static void BuildSignatureTable() {
    var sigFromFull = _byFormat.Values
      .Where(e => e.MagicSignatures.Length > 0 || e.MatchesSignature != null)
      .Select(e => new SignatureEntry(e.Format, e.MagicSignatures, e.MatchesSignature, e.DetectionPriority));
    _signatureEntries = sigFromFull
      .Concat(_detectionOnlyEntries)
      .OrderBy(e => e.DetectionPriority)
      .ThenBy(e => e.Format.ToString(), StringComparer.Ordinal)
      .ToArray();
  }

  // ============================================================================================
  // Public lookup API
  // ============================================================================================

  /// <summary>Returns the registered <see cref="FormatEntry"/> for a given <see cref="ImageFormat"/>,
  /// or <c>null</c> if the format is unknown or has no registered handler.</summary>
  public static FormatEntry? GetEntry(ImageFormat format) => _byFormat.GetValueOrDefault(format);

  /// <summary>Returns the canonical file extension (e.g. <c>".png"</c>), or empty string if unknown.</summary>
  public static string PrimaryExtension(ImageFormat format) => GetEntry(format)?.PrimaryExtension ?? "";

  /// <summary>All recognized file extensions for a format (including aliases like <c>.tif</c>/<c>.tiff</c>).</summary>
  public static IReadOnlyList<string> AllExtensions(ImageFormat format) =>
    GetEntry(format)?.AllExtensions ?? Array.Empty<string>();

  /// <summary>The primary/preferred MIME type for a format. Returns <c>"application/octet-stream"</c> if unknown.</summary>
  public static string PrimaryMimeType(ImageFormat format) =>
    GetEntry(format)?.PrimaryMimeType ?? "application/octet-stream";

  /// <summary>All MIME types associated with a format, in declaration order.</summary>
  public static IReadOnlyList<string> AllMimeTypes(ImageFormat format) =>
    GetEntry(format)?.MimeTypes ?? Array.Empty<string>();

  /// <summary>Every registered format entry. Useful for building UI pickers or capability tables.</summary>
  public static IEnumerable<FormatEntry> AllFormats => _byFormat.Values;

  /// <summary>Formats that support reading (decoding to <see cref="RawImage"/>).</summary>
  public static IEnumerable<FormatEntry> SupportedReadFormats => _byFormat.Values.Where(e => e.SupportsRead);

  /// <summary>Formats that support writing (encoding from <see cref="RawImage"/>).</summary>
  public static IEnumerable<FormatEntry> SupportedWriteFormats => _byFormat.Values.Where(e => e.SupportsWrite);

  /// <summary>Formats that expose their byte-level chunk structure (PNG, JPEG, GIF, TIFF, MP4 atoms, ...).</summary>
  public static IEnumerable<FormatEntry> SupportedChunkLayoutFormats => _byFormat.Values.Where(e => e.SupportsChunkLayout);

  /// <summary>Formats that can rewrite their internal chunk arrangement (re-order, remove, fuse).</summary>
  public static IEnumerable<FormatEntry> SupportedChunkRewriteFormats => _byFormat.Values.Where(e => e.SupportsChunkRewrite);

  // ============================================================================================
  // Public chunk-layout API — used by layout-analysis and metadata-rearrangement tools.
  // ============================================================================================

  /// <summary>
  /// Enumerates the top-level structural chunks of <paramref name="data"/>. The format is auto-detected
  /// from the bytes. Returns an empty list if the format isn't recognised or doesn't expose chunk layout.
  /// </summary>
  /// <example>
  /// <code>
  /// foreach (var chunk in FormatRegistry.EnumerateChunks(File.ReadAllBytes("photo.png")))
  ///   Console.WriteLine($"{chunk.Name} @ {chunk.Offset} ({chunk.Length} bytes, {chunk.Kind}, {chunk.Mobility})");
  /// </code>
  /// </example>
  public static IReadOnlyList<ChunkSpan> EnumerateChunks(byte[] data) {
    if (data == null || data.Length == 0) return Array.Empty<ChunkSpan>();
    var format = DetectFromBytes(data);
    if (format == ImageFormat.Unknown) return Array.Empty<ChunkSpan>();
    return EnumerateChunks(format, data);
  }

  /// <summary>
  /// Enumerates the top-level structural chunks of <paramref name="data"/> using the specified format.
  /// Skips auto-detection — useful when the caller already knows the format. Returns an empty list if
  /// the format doesn't expose chunk layout.
  /// </summary>
  public static IReadOnlyList<ChunkSpan> EnumerateChunks(ImageFormat format, byte[] data) {
    if (data == null || data.Length == 0) return Array.Empty<ChunkSpan>();
    var entry = GetEntry(format);
    if (entry?.EnumerateChunks == null) return Array.Empty<ChunkSpan>();
    return entry.EnumerateChunks(data);
  }

  /// <summary>
  /// Applies <paramref name="rules"/> to <paramref name="data"/> and returns the rewritten file bytes.
  /// The format is auto-detected. Returns a copy of <paramref name="data"/> when the format isn't
  /// recognised or doesn't support rewriting.
  /// </summary>
  /// <example>
  /// <code>
  /// // Move EXIF + tEXt metadata before IDAT, drop iTXt, fuse split IDATs.
  /// var rewritten = FormatRegistry.RewriteChunks(File.ReadAllBytes("photo.png"), [
  ///   new ChunkRewriteRule("eXIf", ChunkPlacement.BeforeData),
  ///   new ChunkRewriteRule("tEXt", ChunkPlacement.BeforeData),
  ///   new ChunkRewriteRule("iTXt", ChunkPlacement.Remove),
  ///   new ChunkRewriteRule("IDAT", ChunkPlacement.Fuse),
  /// ]);
  /// File.WriteAllBytes("photo.png", rewritten);
  /// </code>
  /// </example>
  public static byte[] RewriteChunks(byte[] data, IReadOnlyList<ChunkRewriteRule> rules) {
    if (data == null) return Array.Empty<byte>();
    if (rules == null || rules.Count == 0) return (byte[])data.Clone();
    var format = DetectFromBytes(data);
    if (format == ImageFormat.Unknown) return (byte[])data.Clone();
    return RewriteChunks(format, data, rules);
  }

  /// <summary>
  /// Applies <paramref name="rules"/> to <paramref name="data"/> using the specified format.
  /// Returns a copy of <paramref name="data"/> when the format doesn't support rewriting.
  /// </summary>
  public static byte[] RewriteChunks(ImageFormat format, byte[] data, IReadOnlyList<ChunkRewriteRule> rules) {
    if (data == null) return Array.Empty<byte>();
    if (rules == null || rules.Count == 0) return (byte[])data.Clone();
    var entry = GetEntry(format);
    if (entry?.RewriteChunks == null) return (byte[])data.Clone();
    return entry.RewriteChunks(data, rules);
  }

  /// <summary>
  /// Applies a concrete <paramref name="plan"/> to <paramref name="data"/>. Unlike <see cref="RewriteChunks(byte[], IReadOnlyList{ChunkRewriteRule})"/>'s
  /// best-effort by-name policy, this validates every directive against per-chunk
  /// <see cref="ChunkSpan.AllowedZones"/> and <see cref="ChunkSpan.Mobility"/>: any rejected directive surfaces
  /// in <see cref="ChunkRewriteResult.Failures"/> and the file is NOT rewritten (atomic — all or nothing).
  /// <para/>
  /// Callers should typically enumerate chunks first, inspect each one's <see cref="ChunkSpan.AllowedZones"/>
  /// to know what's movable, build a <see cref="ChunkRewritePlan"/> that respects those constraints,
  /// then submit it here.
  /// </summary>
  /// <example>
  /// <code>
  /// var bytes = File.ReadAllBytes("photo.png");
  /// var chunks = FormatRegistry.EnumerateChunks(bytes);
  ///
  /// // Find every movable metadata chunk and request it land in PostData.
  /// var placements = chunks
  ///   .Where(c => c.Kind == ChunkKind.Metadata && (c.AllowedZones &amp; AllowedZones.PostData) != 0)
  ///   .Select(c => new ChunkPlacementDirective(new ChunkReference(c.Name, c.Ordinal), ChunkZone.PostData))
  ///   .ToArray();
  ///
  /// var result = FormatRegistry.ApplyChunkPlan(bytes, new ChunkRewritePlan { Placements = placements });
  /// if (result.Success) File.WriteAllBytes("photo.png", result.Bytes!);
  /// else foreach (var f in result.Failures)
  ///   Console.WriteLine($"REJECTED {f.Operation} {f.ChunkName}#{f.Ordinal}: {f.Reason}");
  /// </code>
  /// </example>
  public static ChunkRewriteResult ApplyChunkPlan(byte[] data, ChunkRewritePlan plan) {
    if (data == null) return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Validate", "(input)", 0, "data was null")] };
    if (plan == null) return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Validate", "(input)", 0, "plan was null")] };
    var format = DetectFromBytes(data);
    if (format == ImageFormat.Unknown)
      return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Detect", "(input)", 0, "Unrecognised format.")] };
    return ApplyChunkPlan(format, data, plan);
  }

  /// <summary>Plan-based rewrite using an explicit format.</summary>
  public static ChunkRewriteResult ApplyChunkPlan(ImageFormat format, byte[] data, ChunkRewritePlan plan) {
    if (data == null) return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Validate", "(input)", 0, "data was null")] };
    if (plan == null) return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Validate", "(input)", 0, "plan was null")] };
    var entry = GetEntry(format);
    if (entry?.ApplyChunkPlan == null)
      return new ChunkRewriteResult { Failures = [new ChunkRewriteFailure("Capability", format.ToString(), 0, "Format does not support plan-based rewrite.")] };
    return entry.ApplyChunkPlan(data, plan);
  }

  // ============================================================================================
  // Public detection API
  // ============================================================================================

  /// <summary>Identify a format from a file extension (with or without leading dot).</summary>
  public static ImageFormat DetectFromExtension(string extension) {
    if (string.IsNullOrEmpty(extension)) return ImageFormat.Unknown;
    var key = extension[0] == '.' ? extension : "." + extension;
    return _byExtension.GetValueOrDefault(key);
  }

  /// <summary>Every format that claims an extension, most-recently-registered last.</summary>
  /// <remarks>
  /// Use this rather than <see cref="DetectFromExtension"/> when the bytes are available: an
  /// extension shared by several formats can only be resolved by trying them.
  /// </remarks>
  public static IReadOnlyList<ImageFormat> DetectCandidatesFromExtension(string extension) {
    if (string.IsNullOrEmpty(extension))
      return [];

    var key = extension[0] == '.' ? extension : "." + extension;

    return _candidatesByExtension.GetValueOrDefault(key) ?? (IReadOnlyList<ImageFormat>)[];
  }

  /// <summary>Identify a format from a MIME type string (e.g. <c>"image/png"</c>). Case-insensitive.</summary>
  public static ImageFormat DetectFromMimeType(string mimeType) {
    if (string.IsNullOrEmpty(mimeType)) return ImageFormat.Unknown;
    return _byMimeType.GetValueOrDefault(mimeType);
  }

  /// <summary>Identify a format from raw header bytes by walking the priority-sorted magic-byte table.
  /// Returns <see cref="ImageFormat.Unknown"/> if no match.</summary>
  public static ImageFormat DetectFromBytes(ReadOnlySpan<byte> header) => _DetectFromBytes(header, null);

  /// <summary>As <see cref="DetectFromBytes(ReadOnlySpan{byte})"/>, handing <paramref name="owned"/> to the
  /// signature matchers that need an array instead of copying the header into one.</summary>
  /// <param name="header">The bytes to identify.</param>
  /// <param name="owned">An array holding exactly <paramref name="header"/> that nobody else sees, or
  /// <c>null</c>. A whole file read only to be identified would otherwise be copied once more.</param>
  private static ImageFormat _DetectFromBytes(ReadOnlySpan<byte> header, byte[]? owned) {
    if (header.Length < 2) return ImageFormat.Unknown;

    byte[]? headerArray = owned;
    foreach (var entry in _signatureEntries) {
      if (entry.MatchesSignature != null) {
        headerArray ??= header.ToArray();
        bool? result;
        try {
          result = entry.MatchesSignature(headerArray);
        } catch (Exception) {
          // A recogniser that trips over bytes it was never meant for has not recognised them; one
          // broken check must not stop every other format from being asked.
          result = false;
        }

        if (result == true) return entry.Format;
        if (result == false) continue;
      }
      foreach (var sig in entry.MagicSignatures)
        if (header.Length >= sig.MinHeaderLength
            && header.Slice(sig.Offset, sig.Signature.Length).SequenceEqual(sig.Signature))
          return entry.Format;
    }
    return ImageFormat.Unknown;
  }

  /// <summary>Identify a format from an arbitrary stream by peeking up to <paramref name="peekBytes"/>.
  /// If the stream is seekable the position is restored on return; otherwise the consumed bytes are
  /// buffered into a returned <see cref="Stream"/> via <paramref name="bufferedStream"/> so callers
  /// can still read the file.</summary>
  /// <param name="stream">Input stream. Must support reading.</param>
  /// <param name="peekBytes">How many bytes to read for header inspection. 64 is enough for every
  /// known image format's signature.</param>
  public static ImageFormat DetectFromStream(Stream stream, int peekBytes = 64)
    => StreamDetector.Detect(stream, peekBytes);

  /// <summary>Identify a format from a stream and return a stream positioned at the start of the data.
  /// For seekable streams the original is returned (re-positioned); for non-seekable streams a buffered
  /// wrapper is returned that re-emits the consumed prefix.</summary>
  public static (ImageFormat Format, Stream RewoundStream) DetectFromStreamRewound(Stream stream, int peekBytes = 64)
    => StreamDetector.DetectAndRewind(stream, peekBytes);

  /// <summary>Identify a format from a file: tries magic-byte detection first, falls back to extension.</summary>
  /// <remarks>
  /// When several formats share the file's extension, the content decides among them rather than a
  /// per-extension default; see <see cref="SharedExtensionDetection"/>. Every other file costs one
  /// 64-byte read, as before.
  /// </remarks>
  public static ImageFormat DetectFromFile(FileInfo file) {
    if (file == null || !file.Exists) return ImageFormat.Unknown;
    if (_DetectByName(file) is var named and not ImageFormat.Unknown) return named;
    using var fs = file.OpenRead();
    var extension = _ExtensionOf(file);
    var candidates = _SharedCandidates(extension);
    if (extension.Equals(".gpr", StringComparison.OrdinalIgnoreCase)) {
      // GPR is distinguished from TIFF/DNG by the Compression tag in the raw SubIFD, not the 64-byte prefix.
      return DetectFromBytes(File.ReadAllBytes(file.FullName));
    }
    if (candidates == null) {
      var byMagic = DetectFromStream(fs);
      return byMagic != ImageFormat.Unknown ? _PreferNamedFormat(_Refine(byMagic, fs), extension) : _FromExtension(extension, fs);
    }

    var byContent = SharedExtensionDetection.Detect(fs, candidates, 64, _MagicMatch, ImageFormat.Unknown);
    return byContent != ImageFormat.Unknown ? _PreferNamedFormat(_Refine(byContent, fs), extension) : DetectFromExtension(extension);
  }

  /// <summary>
  /// The formats whose files open with bare samples, which can look like any signature: an SRTM tile is known by its
  /// name and size, an Esri raster by the header beside it, an IMAGIC .img by the .hed beside it. A Gould file opens
  /// with bare numbers and is known by its name and the size they state. A comic book is an archive like any other but for
  /// its name. An Esri cache is known by the parts of its package or by its conf.xml.
  /// </summary>
  private static ImageFormat _DetectByName(FileInfo file)
    => SrtmHgtReader.IsBareTile(file) ? ImageFormat.SrtmHgt
      : EsriRasterReader.IsLabelled(file) ? ImageFormat.EsriRaster
      : ImagicStackReader.IsPair(file) ? ImageFormat.ImagicStack
      : GouldFile.IsNamed(file) ? ImageFormat.Gould
      : ComicArchiveFile.IsNamed(file) ? ImageFormat.ComicArchive
      : EsriCompactCacheFile.IsNamed(file) ? ImageFormat.EsriCompactCache
      : ImageFormat.Unknown;

  /// <summary>
  /// Formats whose extension is better known for files that are no pictures: .dv for raw DV video, .rm for RealMedia,
  /// .stk for game archives, .xml for anything, .bundle for archives of Git, .hex for the contents of memory chips. The extension alone does not name them; their signature has to be there as well.
  /// </summary>
  private static readonly HashSet<ImageFormat> _signatureRequired = [ImageFormat.DeltaVision, ImageFormat.NasaRasterMetafile, ImageFormat.MetaMorphStk, ImageFormat.Pds4, ImageFormat.UnifontHex, ImageFormat.GeoPackage, ImageFormat.EsriCompactCache];

  /// <summary>How much of a file is read to find the signature of a format its extension alone does not name.</summary>
  /// <remarks>A PDS4 label opens with a list of its schemas, which takes one to three thousand bytes.</remarks>
  private const int _SIGNATURE_WINDOW = 1 << 14;

  private static ImageFormat _FromExtension(string extension, Stream stream) {
    var named = DetectFromExtension(extension);
    if (!_signatureRequired.Contains(named))
      return named;

    stream.Position = 0;
    return GetEntry(named)?.MatchesSignature?.Invoke(SharedExtensionDetection.ReadPrefix(stream, _SIGNATURE_WINDOW)) == true ? named : ImageFormat.Unknown;
  }

  /// <summary>
  /// Formats recognised by a trait other formats share rather than by a signature of their own: the
  /// 128 ASCII zeros Barudan U01 opens with open Eltac EXY and Fortron FXY too, and headerless
  /// Barudan DAT records read the same as Toyota 10o's. Content alone claims such a file, but where
  /// its extension names another format, the extension decides.
  /// </summary>
  private static readonly HashSet<ImageFormat> _sharedTraitFormats = [ImageFormat.U01, ImageFormat.EmbroideryDat];

  private static ImageFormat _PreferNamedFormat(ImageFormat detected, string extension) {
    if (!_sharedTraitFormats.Contains(detected))
      return detected;

    var named = DetectCandidatesFromExtension(extension);
    return named.Count == 0 || named.Contains(detected) ? detected : named[0];
  }

  /// <summary>
  /// Formats that share another format's magic and are told apart only by structures past the 64-byte prefix: a
  /// camera raw built on TIFF is known by its directories, a MetaMorph stack by its UIC tags, a Windows library of fonts
  /// by its resources, a ZSK DSZ or DSB by the records after its DST header, a Wilcom EMB, a Melco OFM or a Visio drawing by the
  /// streams of its compound file, whose list may stand at the very end, a MINC volume by the image inside its netCDF or HDF5 file.
  /// Where the prefix names the first format, the window is consulted as reading the whole file would be, and only
  /// one of the formats refining it may come out of it.
  /// </summary>
  private static readonly (ImageFormat Magic, int Window, ImageFormat Refined)[] _prefixRefinements = [
    (ImageFormat.Tiff, 1 << 20, ImageFormat.CameraRaw),
    (ImageFormat.Tiff, 1 << 20, ImageFormat.MetaMorphStk),
    (ImageFormat.PeResource, 1 << 20, ImageFormat.WindowsFont),
    (ImageFormat.Dst, 1 << 16, ImageFormat.ZskDsz),
    (ImageFormat.Dst, 1 << 16, ImageFormat.ZskDsb),
    (ImageFormat.Fpx, 1 << 20, ImageFormat.WilcomEmb),
    (ImageFormat.Fpx, 1 << 20, ImageFormat.Ofm),
    (ImageFormat.Fpx, 1 << 26, ImageFormat.Visio),
    (ImageFormat.NetCdf, 1 << 20, ImageFormat.Minc),
    (ImageFormat.Hdf5, 1 << 20, ImageFormat.Minc),
  ];

  private static ImageFormat _Refine(ImageFormat detected, Stream stream) {
    if (!stream.CanSeek)
      return detected;

    byte[]? prefix = null;
    var found = ImageFormat.Unknown;
    foreach (var (magic, window, refined) in _prefixRefinements) {
      if (detected != magic)
        continue;

      var length = (int)Math.Min(stream.Length, window);
      if (prefix == null || prefix.Length != length) {
        stream.Position = 0;
        prefix = new byte[length];
        stream.ReadExactly(prefix);
        found = DetectFromBytes(prefix);
      }

      if (found == refined)
        return refined;
    }

    return detected;
  }

  /// <summary>The registered extension a file name ends in, a compound one such as <c>.nii.gz</c> included.</summary>
  private static string _ExtensionOf(FileInfo file) {
    var name = file.Name;
    var last = name.LastIndexOf('.');
    if (last > 0) {
      var previous = name.LastIndexOf('.', last - 1);
      if (previous > 0 && _candidatesByExtension.ContainsKey(name[previous..]))
        return name[previous..];
    }

    return file.Extension;
  }

  private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SharedExtensionCandidate<ImageFormat>[]?> _sharedByExtension
    = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The candidates of an extension claimed by two or more formats, or <c>null</c>.</summary>
  private static SharedExtensionCandidate<ImageFormat>[]? _SharedCandidates(string extension) {
    if (string.IsNullOrEmpty(extension))
      return null;

    return _sharedByExtension.GetOrAdd(extension, static ext => {
      var formats = DetectCandidatesFromExtension(ext);
      if (formats.Count < 2)
        return null;

      var result = new SharedExtensionCandidate<ImageFormat>[formats.Count];
      for (var i = 0; i < formats.Count; ++i)
        result[i] = _Candidate(formats[i]);

      return result;
    });
  }

  private static SharedExtensionCandidate<ImageFormat> _Candidate(ImageFormat format) {
    var signature = Array.Find(_signatureEntries, e => e.Format == format);
    var magic = signature.MagicSignatures ?? [];
    var entry = GetEntry(format);
    return new(
      format,
      entry?.DetectionPriority ?? signature.DetectionPriority,
      magic.Length == 0 ? null : data => _MatchesMagic(magic, data),
      entry?.MatchesSignature ?? signature.MatchesSignature,
      entry?.MatchesContent,
      entry?.TryParse);
  }

  private static bool _MatchesMagic(MagicSignature[] signatures, ReadOnlySpan<byte> data) {
    foreach (var sig in signatures)
      if (data.Length >= sig.MinHeaderLength
          && data.Length >= sig.Offset + sig.Signature.Length
          && data.Slice(sig.Offset, sig.Signature.Length).SequenceEqual(sig.Signature))
        return true;

    return false;
  }

  private static SharedExtensionDetection.MagicMatch<ImageFormat> _MagicMatch(byte[] header) {
    var format = DetectFromBytes(header);
    var signature = Array.Find(_signatureEntries, e => e.Format == format);
    return new(
      format,
      signature.DetectionPriority,
      format != ImageFormat.Unknown && _MatchesMagic(signature.MagicSignatures ?? [], header),
      GetEntry(format)?.TryParse);
  }

  // ============================================================================================
  // Public high-level read/write API
  // ============================================================================================

  /// <summary>Read a file of any supported format, returning a platform-independent <see cref="RawImage"/>.
  /// Returns <c>null</c> if the format isn't recognized or decoding fails.</summary>
  public static RawImage? Read(FileInfo file) {
    if (file == null || !file.Exists)
      return null;

    // An extension several formats share is settled by the content first, so the format a caller
    // was told by DetectFromFile is the one that decodes the file. Bare samples are too.
    if ((_SharedCandidates(_ExtensionOf(file)) != null || _DetectByName(file) != ImageFormat.Unknown)
        && GetEntry(DetectFromFile(file))?.LoadRawImage(file) is { } resolved && resolved.HasEnoughPixelData)
      return resolved;

    // Magic bytes first: they describe the file rather than its name.
    var bytes = File.ReadAllBytes(file.FullName);
    var byMagic = _DetectFromBytes(bytes, bytes);
    if (byMagic != ImageFormat.Unknown && GetEntry(byMagic)?.LoadRawImage(file) is { } decoded && decoded.HasEnoughPixelData)
      return decoded;

    // Then every format the extension names, in turn. One extension can belong to several formats
    // that share nothing, so the only way to tell them apart is to let each try the bytes.
    foreach (var candidate in DetectCandidatesFromExtension(_ExtensionOf(file)))
      if (GetEntry(candidate)?.LoadRawImage(file) is { } image && image.HasEnoughPixelData)
        return image;

    return null;
  }

  /// <summary>Read raw bytes of any supported format, returning a <see cref="RawImage"/>.
  /// Returns <c>null</c> on detection or decode failure.</summary>
  public static RawImage? Read(byte[] data) {
    var fmt = DetectFromBytes(data);
    var entry = GetEntry(fmt);

    // A picture that cannot fill the size it states is not a decode; see RawImage.HasEnoughPixelData.
    return entry?.LoadRawImageFromBytes(data) is { } image && image.HasEnoughPixelData ? image : null;
  }

  /// <summary>Read a stream of any supported format. Reads the stream's full contents into memory
  /// for buffer-based decoders.</summary>
  public static RawImage? Read(Stream stream) {
    using var ms = new MemoryStream();
    stream.CopyTo(ms);
    return Read(ms.ToArray());
  }

  /// <summary>Encode a <see cref="RawImage"/> as the given format. Returns the encoded bytes,
  /// or <c>null</c> if the target format does not support writing.</summary>
  public static byte[]? Write(RawImage image, ImageFormat format) {
    var entry = GetEntry(format);
    return entry?.ConvertFromRawImage?.Invoke(image);
  }

  /// <summary>Encode a <see cref="RawImage"/> to a file, with whatever else belongs beside it.</summary>
  /// <remarks>
  /// A handful of formats keep their palette in a companion file and cannot be opened without it.
  /// Writing through the byte array alone leaves that behind, so a caller with somewhere to put it
  /// should come this way rather than writing the array itself.
  /// </remarks>
  public static bool Write(RawImage image, ImageFormat format, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);

    var entry = GetEntry(format);
    if (entry?.WriteToFile == null)
      return Write(image, format) is { } bytes && _WriteAll(target, bytes);

    entry.WriteToFile(image, target);

    return true;
  }

  private static bool _WriteAll(FileInfo target, byte[] bytes) {
    File.WriteAllBytes(target.FullName, bytes);
    return true;
  }

  /// <summary>Encode a <see cref="RawImage"/> directly into a stream. Returns <c>true</c> on success.</summary>
  public static bool Write(RawImage image, ImageFormat format, Stream output) {
    var bytes = Write(image, format);
    if (bytes == null) return false;
    output.Write(bytes, 0, bytes.Length);
    return true;
  }
}
