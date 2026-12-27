using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hawkynt.FileFormats.Images.Tests;

/// <summary>
/// The extensions two or more formats claim, the files that exercise them, and the few pairs that
/// cannot be told apart. Shared by the library's and the optimizer's detection tests, so both are
/// held to the same answers.
/// </summary>
internal static class SharedExtensionCases {

  /// <summary>The variable naming a folder of sample folders as published at https://sembiance.com/fileFormatSamples/image/.</summary>
  public const string CorpusVariable = "SHARED_EXTENSION_CORPUS";

  /// <summary>
  /// Sample folder, the format its files are, and the extensions to present them under. Each file is
  /// held to the answer only when that format's own reader takes it; the folders also hold variants
  /// no reader here supports, and a Prism Paint picture sits among the DeskMate Paint ones.
  /// </summary>
  public static readonly (string Folder, string Format, string[] Extensions)[] Corpus = [
    ("macPaint", "MacPaint", [".pnt", ".mac"]),
    ("deskMatePaint", "DeskMatePaint", [".pnt"]),
    ("prismPaint", "PrismPaint", [".pnt"]),
    ("magicDraw", "MagicDraw", [".shr"]),
    ("a2gs320x", "AppleIIgs", [".shr"]),
    ("a2gsPreferred", "ApplePreferred", [".shr"]),
    ("radiance", "Hdr", [".rad"]),
    ("radastan", "ZxUnoRadastan", [".rad"]),
    ("pixArt", "PixArt", [".pix"]),
    ("aliasPIX", "AliasPix", [".pix"]),
    ("esmSoftwarePIX", "EsmSoftwarePix", [".pix"]),
    ("lotusManuscriptGraphic", "LotusManuscript", [".rle", ".bit"]),
    ("compuServeRLE", "CompuServeRle", [".rle"]),
    ("utahRLE", "UtahRle", [".rle"]),
    ("zxSCR", "ZxSpectrum", [".scr"]),
    ("zxULAPlus", "ZxUlaPlus", [".scr"]),
    ("timexHiColor", "ZxTimex", [".scr"]),
    ("timexHiRes", "TimexGigascreen", [".scr"]),
    ("zxGigascreen", "ZxGigascreen", [".img"]),
    ("funnyPaint", "FunnyPaint", [".fun"]),
    ("funpaint", "FunPainter", [".fun"]),
  ];

  /// <summary>
  /// Pairs that store the same bytes for the same picture, so nothing in a file can say which of the
  /// two wrote it, and whose readers nonetheless draw it differently. The extension's default keeps
  /// these; the disagreement between the two readers is a defect of its own.
  /// </summary>
  public static readonly HashSet<(string Extension, string Written, string Detected)> SameLayout = [
    (".g3", "FaxG3", "Ccitt"),
    (".gr8", "AtariGr8", "Atari8Bit"),
    (".gr9", "AtariGraphics9", "Atari8Bit"),
    (".nol", "NokiaOperatorLogo", "NokiaLogo"),
  ];

  /// <summary>Every extension two or more formats claim, compound ones such as <c>.nii.gz</c> included.</summary>
  public static IEnumerable<string> SharedExtensions()
    => FormatRegistry.AllFormats
      .SelectMany(e => e.AllExtensions)
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .Where(ext => FormatRegistry.DetectCandidatesFromExtension(ext).Count > 1)
      .OrderBy(ext => ext, StringComparer.Ordinal);

  /// <summary>Every format with a writer among an extension's candidates, as (extension, format).</summary>
  public static IEnumerable<(string Extension, ImageFormat Format)> WriterCases()
    => from ext in SharedExtensions()
       from format in FormatRegistry.DetectCandidatesFromExtension(ext)
       where FormatRegistry.GetEntry(format)?.SupportsWrite == true
       select (ext, format);

  /// <summary>A file the format's own writer produces, at the first size the format declares that it takes.</summary>
  public static byte[]? Written(ImageFormat format) {
    var entry = FormatRegistry.GetEntry(format);
    if (entry?.ConvertFromRawImage == null)
      return null;

    foreach (var (width, height, mode) in OracleProbePicture.CasesFor(entry)) {
      try {
        if (entry.ConvertFromRawImage(OracleProbePicture.Sample(width, height, mode)) is { Length: > 0 } bytes)
          return bytes;
      } catch (Exception) {
        // This size is not one the writer takes; try the next.
      }
    }

    return null;
  }

  /// <summary>The same, stored as a file, with the companions its writer makes where the bytes alone do not say what they are.</summary>
  /// <remarks>Raw samples say nothing without the header beside them.</remarks>
  public static byte[]? Written(ImageFormat format, FileInfo target) {
    if (Written(format) is not { } bytes)
      return null;

    File.WriteAllBytes(target.FullName, bytes);
    if (FormatRegistry.DetectFromFile(target) == format)
      return bytes;

    foreach (var (width, height, mode) in OracleProbePicture.CasesFor(FormatRegistry.GetEntry(format)!)) {
      try {
        if (FormatRegistry.Write(OracleProbePicture.Sample(width, height, mode), format, target))
          return File.ReadAllBytes(target.FullName);
      } catch (Exception) {
        // This size is not one the writer takes; try the next.
      }
    }

    return bytes;
  }

  /// <summary>Whether two formats' readers make the same picture of the same bytes.</summary>
  public static bool DecodeAlike(ImageFormat written, ImageFormat detected, byte[] bytes) {
    var a = FormatRegistry.GetEntry(written)?.LoadRawImageFromBytes(bytes);
    var b = FormatRegistry.GetEntry(detected)?.LoadRawImageFromBytes(bytes);
    return a != null && b != null && a.Width == b.Width && a.Height == b.Height && a.ToRgb24().AsSpan().SequenceEqual(b.ToRgb24());
  }

  /// <summary>Copies of the corpus files, each under one of the extensions it is to be detected by.</summary>
  public static IEnumerable<(string Sample, string Format, string Extension)> CorpusSamples(string root) {
    foreach (var (folder, format, extensions) in Corpus) {
      var directory = Path.Combine(root, folder);
      if (!Directory.Exists(directory))
        continue;

      foreach (var sample in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
      foreach (var extension in extensions)
        yield return (sample, format, extension);
    }
  }

  /// <summary>Whether the format's own reader takes the file at all.</summary>
  public static bool ReadableAs(string format, byte[] bytes)
    => Enum.TryParse<ImageFormat>(format, out var parsed) && FormatRegistry.GetEntry(parsed)?.LoadRawImageFromBytes(bytes) is { } image && image.HasEnoughPixelData;
}
