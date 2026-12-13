using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Optimizer.Image;

/// <summary>Top-level magic-signature record (lifted out of <see cref="FormatRegistry"/> nested type
/// so the source-generator's emitted unqualified <c>new MagicSignature(...)</c> resolves here).</summary>
internal readonly record struct MagicSignature(byte[] Signature, int Offset, int MinHeaderLength);

/// <summary>Data-driven registry mapping <see cref="ImageFormat"/> to format-specific operations. Zero runtime reflection — all registrations are source-generated.</summary>
internal static class FormatRegistry {

  internal sealed record FormatEntry(
    ImageFormat Format,
    string Name,
    string PrimaryExtension,
    string[] AllExtensions,
    Func<FileInfo, RawImage?> LoadRawImage,
    Func<byte[], RawImage?> LoadRawImageFromBytes,
    Func<RawImage, byte[]>? ConvertFromRawImage,
    FormatCapability Capabilities,
    MagicSignature[] MagicSignatures,
    Func<byte[], bool?>? MatchesSignature,
    int DetectionPriority,
    Func<byte[], ImageInfo?>? ReadImageInfo = null,
    Func<FileInfo, int>? GetImageCount = null,
    Func<FileInfo, int, RawImage?>? LoadRawImageAtIndex = null,
    Func<FileInfo, IReadOnlyList<RawImage>?>? LoadAllRawImages = null,
    VideoMode[]? VideoModes = null,
    Func<byte[], IReadOnlyList<ChunkSpan>>? EnumerateChunks = null,
    Func<byte[], IReadOnlyList<ChunkRewriteRule>, byte[]>? RewriteChunks = null,
    Func<byte[], ChunkRewritePlan, ChunkRewriteResult>? ApplyChunkPlan = null
  ) {
    internal RawImageWriteCapability[] TypedWriteCapabilities { get; init; } = [];

    /// <summary>The format's structural check, for choosing among formats sharing an extension.</summary>
    internal Func<byte[], bool?>? MatchesContent { get; init; }

    /// <summary>Whether the format's reader accepts the bytes, as a last resort among formats sharing an extension.</summary>
    internal Func<byte[], bool>? TryParse { get; init; }
  }


  private static readonly Dictionary<ImageFormat, FormatEntry> _byFormat = new();
  private static readonly Dictionary<string, ImageFormat> _byExtension = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Every format that claims an extension, in registration order; the first is the extension's default.</summary>
  private static readonly Dictionary<string, List<ImageFormat>> _candidatesByExtension = new(StringComparer.OrdinalIgnoreCase);

  private static void _AddExtension(string extension, ImageFormat format) {
    _byExtension.TryAdd(extension, format);
    if (!_candidatesByExtension.TryGetValue(extension, out var candidates))
      _candidatesByExtension[extension] = candidates = [];

    if (!candidates.Contains(format))
      candidates.Add(format);
  }

  private static SignatureEntry[] _signatureEntries = [];

  private readonly record struct SignatureEntry(
    ImageFormat Format,
    MagicSignature[] MagicSignatures,
    Func<byte[], bool?>? MatchesSignature,
    int DetectionPriority
  );

  static FormatRegistry() => FormatRegistration.Initialize();

  // --- Registration API (called by FormatRegistration, not by reflection) ---

  internal static void Register(FormatEntry entry) {
    if (entry.Format != ImageFormat.Unknown)
      _byFormat.TryAdd(entry.Format, entry);
    foreach (var ext in entry.AllExtensions)
      _AddExtension(ext, entry.Format);
  }

  internal static void RegisterDetectionOnly(
    ImageFormat format, string name,
    string[] extensions,
    MagicSignature[] magicSignatures,
    Func<byte[], bool?>? matchesSignature,
    int detectionPriority
  ) {
    foreach (var ext in extensions)
      _AddExtension(ext, format);
    // Detection-only entries are tracked via _detectionOnly for signature table building
    _detectionOnlyEntries.Add(new(format, magicSignatures, matchesSignature, detectionPriority));
  }

  private static readonly List<SignatureEntry> _detectionOnlyEntries = [];

  internal static void AugmentMultiImage(
    ImageFormat format,
    Func<FileInfo, int> getImageCount,
    Func<FileInfo, int, RawImage?> loadRawImageAtIndex,
    Func<FileInfo, IReadOnlyList<RawImage>?> loadAllRawImages
  ) {
    if (!_byFormat.TryGetValue(format, out var existing))
      return;

    _byFormat[format] = existing with {
      GetImageCount = getImageCount,
      LoadRawImageAtIndex = loadRawImageAtIndex,
      LoadAllRawImages = loadAllRawImages
    };
  }

  internal static void AugmentInfoReader(
    ImageFormat format,
    Func<byte[], ImageInfo?> readImageInfo
  ) {
    if (!_byFormat.TryGetValue(format, out var existing))
      return;

    _byFormat[format] = existing with { ReadImageInfo = readImageInfo };
  }

  internal static void AugmentChunkLayout(
    ImageFormat format,
    Func<byte[], IReadOnlyList<ChunkSpan>> enumerateChunks
  ) {
    if (!_byFormat.TryGetValue(format, out var existing))
      return;

    _byFormat[format] = existing with { EnumerateChunks = enumerateChunks };
  }

  internal static void AugmentChunkRewriter(
    ImageFormat format,
    Func<byte[], IReadOnlyList<ChunkRewriteRule>, byte[]> rewriteChunks
  ) {
    if (!_byFormat.TryGetValue(format, out var existing))
      return;

    _byFormat[format] = existing with { RewriteChunks = rewriteChunks };
  }

  internal static void AugmentChunkPlanRewriter(
    ImageFormat format,
    Func<byte[], ChunkRewritePlan, ChunkRewriteResult> applyChunkPlan
  ) {
    if (!_byFormat.TryGetValue(format, out var existing))
      return;

    _byFormat[format] = existing with { ApplyChunkPlan = applyChunkPlan };
  }

  /// <summary>Builds the sorted signature table after all registrations are complete.</summary>
  internal static void BuildSignatureTable() {
    var sigFromFull = _byFormat.Values
      .Where(e => e.MagicSignatures.Length > 0 || e.MatchesSignature != null)
      .Select(e => new SignatureEntry(e.Format, e.MagicSignatures, e.MatchesSignature, e.DetectionPriority));

    _signatureEntries = sigFromFull
      .Concat(_detectionOnlyEntries)
      .OrderBy(e => e.DetectionPriority)
      .ThenBy(e => e.Format.ToString())
      .ToArray();
  }

  // --- Lookup API (unchanged) ---

  internal static FormatEntry? GetEntry(ImageFormat format)
    => _byFormat.GetValueOrDefault(format);

  internal static string GetExtension(ImageFormat format)
    => GetEntry(format)?.PrimaryExtension ?? "";

  internal static ImageFormat DetectFromExtension(string extension)
    => _byExtension.GetValueOrDefault(extension);

  internal static FormatEntry? DetectFromSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 2)
      return null;

    byte[]? headerArray = null;
    foreach (var entry in _signatureEntries) {
      if (entry.MatchesSignature != null) {
        headerArray ??= header.ToArray();
        var result = entry.MatchesSignature(headerArray);
        if (result == true)
          return _byFormat.GetValueOrDefault(entry.Format);
        if (result == false)
          continue;
      }

      foreach (var sig in entry.MagicSignatures) {
        if (header.Length >= sig.MinHeaderLength && header.Slice(sig.Offset, sig.Signature.Length).SequenceEqual(sig.Signature))
          return _byFormat.GetValueOrDefault(entry.Format);
      }
    }
    return null;
  }

  internal static ImageFormat DetectFormatFromSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 2)
      return ImageFormat.Unknown;

    byte[]? headerArray = null;
    foreach (var entry in _signatureEntries) {
      if (entry.MatchesSignature != null) {
        headerArray ??= header.ToArray();
        var result = entry.MatchesSignature(headerArray);
        if (result == true)
          return entry.Format;
        if (result == false)
          continue;
      }

      foreach (var sig in entry.MagicSignatures) {
        if (header.Length >= sig.MinHeaderLength && header.Slice(sig.Offset, sig.Signature.Length).SequenceEqual(sig.Signature))
          return entry.Format;
      }
    }
    return ImageFormat.Unknown;
  }

  /// <summary>Every format that claims an extension, in registration order.</summary>
  internal static IReadOnlyList<ImageFormat> DetectCandidatesFromExtension(string extension)
    => _candidatesByExtension.GetValueOrDefault(extension) ?? (IReadOnlyList<ImageFormat>)[];

  private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SharedExtensionCandidate<ImageFormat>[]?> _sharedByExtension
    = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The candidates of an extension claimed by two or more formats, or <c>null</c>.</summary>
  internal static SharedExtensionCandidate<ImageFormat>[]? SharedCandidates(string extension) {
    if (string.IsNullOrEmpty(extension))
      return null;

    return _sharedByExtension.GetOrAdd(extension, static ext => {
      var formats = DetectCandidatesFromExtension(ext);
      if (formats.Count < 2)
        return null;

      var result = new SharedExtensionCandidate<ImageFormat>[formats.Count];
      for (var i = 0; i < formats.Count; ++i) {
        var format = formats[i];
        var signature = Array.Find(_signatureEntries, e => e.Format == format);
        var magic = signature.MagicSignatures ?? [];
        var entry = GetEntry(format);
        result[i] = new(
          format,
          entry?.DetectionPriority ?? signature.DetectionPriority,
          magic.Length == 0 ? null : data => _MatchesMagic(magic, data),
          entry?.MatchesSignature ?? signature.MatchesSignature,
          entry?.MatchesContent,
          entry?.TryParse);
      }

      return result;
    });
  }

  /// <summary>What the global magic table makes of a header, for <see cref="SharedExtensionDetection"/>.</summary>
  internal static SharedExtensionDetection.MagicMatch<ImageFormat> MagicMatch(byte[] header) {
    var format = DetectFormatFromSignature(header);
    var signature = Array.Find(_signatureEntries, e => e.Format == format);
    return new(
      format,
      signature.DetectionPriority,
      format != ImageFormat.Unknown && _MatchesMagic(signature.MagicSignatures ?? [], header),
      GetEntry(format)?.TryParse);
  }

  private static bool _MatchesMagic(MagicSignature[] signatures, ReadOnlySpan<byte> data) {
    foreach (var sig in signatures)
      if (data.Length >= sig.MinHeaderLength
          && data.Length >= sig.Offset + sig.Signature.Length
          && data.Slice(sig.Offset, sig.Signature.Length).SequenceEqual(sig.Signature))
        return true;

    return false;
  }

  internal static IEnumerable<FormatEntry> ConversionTargets
    => _byFormat.Values.Where(e =>
      (e.Capabilities & FormatCapability.HasDedicatedOptimizer) == 0
      && e.ConvertFromRawImage != null);
}
