using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace FileFormat.Lottie;

/// <summary>The ZIP package of a dotLottie file, versions 1 and 2.</summary>
internal static class LottiePackage {

  public const string Manifest = "manifest.json";

  private const int _MaximumParts = 1 << 16;
  private const int _LargestPart = 256 << 20;

  /// <summary>As much as all animations of a package may have together.</summary>
  private const long _LargestSum = 512L << 20;

  /// <summary>The folders of the animations, those of version 2 first.</summary>
  private static readonly string[] _AnimationFolders = ["a/", "animations/"];

  /// <summary>The folders of the pictures and fonts, those of version 2 first.</summary>
  private static readonly string[] _OtherFolders = ["i/", "images/", "f/", "fonts/"];

  /// <summary>The animations in the order the manifest names them, or by name where it does not.</summary>
  public static List<LottieAnimation> Read(byte[] data) {
    using var archive = _Open(data);
    var parts = archive.Entries.Where(static entry => _AnimationFolders.Any(folder => entry.FullName.StartsWith(folder, StringComparison.Ordinal)) && entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
    if (parts.Count == 0)
      throw new InvalidDataException("The package has no animation, so it is no dotLottie file.");

    var order = _Order(archive);
    var result = new List<LottieAnimation>(parts.Count);
    var sum = 0L;
    foreach (var (part, id) in parts.Select(static part => (part, Path.GetFileNameWithoutExtension(part.FullName))).OrderBy(item => order.TryGetValue(item.Item2, out var place) ? place : int.MaxValue).ThenBy(static item => item.Item2, StringComparer.Ordinal)) {
      var json = _Unzip(part);
      if ((sum += json.Length) > _LargestSum)
        throw new InvalidDataException("The animations of the package are too large.");
      result.Add(new(json, (folder, name) => _Find(data, folder, name), id));
    }

    return result;
  }

  public static byte[] Write(IEnumerable<(string Name, byte[] Data)> parts) {
    using var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true, Encoding.UTF8))
      foreach (var (name, data) in parts) {
        // Pictures are packed already. The time is fixed, so that the same pictures always make the same file.
        var entry = archive.CreateEntry(name, name.EndsWith(".png", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.SmallestSize);
        entry.LastWriteTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(data);
      }

    return memory.ToArray();
  }

  /// <summary>Whether the names at the start of a package are those of a dotLottie file.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header) {
    var (hasManifest, hasAnimation) = (false, false);
    for (var i = 0; i < 64 && header.Length >= 30 && header.StartsWith("PK\u0003\u0004"u8); ++i) {
      var length = header[26] | header[27] << 8;
      if (length > header.Length - 30)
        break;

      var name = Encoding.UTF8.GetString(header.Slice(30, length));
      hasManifest |= name == Manifest;
      hasAnimation |= _AnimationFolders.Any(folder => name.StartsWith(folder, StringComparison.Ordinal)) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
      if (hasManifest && hasAnimation)
        return true;

      var next = header[(30 + length)..].IndexOf("PK\u0003\u0004"u8);
      if (next < 0)
        break;
      header = header[(30 + length + next)..];
    }

    return false;
  }

  private static ZipArchive _Open(byte[] data) {
    try {
      var archive = new ZipArchive(new MemoryStream(data, false), ZipArchiveMode.Read, false, Encoding.UTF8);
      return archive.Entries.Count <= _MaximumParts ? archive : throw new InvalidDataException($"The package has {archive.Entries.Count} parts.");
    } catch (Exception failure) when (failure is ArgumentException or IOException or NotSupportedException) {
      throw new InvalidDataException($"The package is damaged: {failure.Message}", failure);
    }
  }

  private static Dictionary<string, int> _Order(ZipArchive archive) {
    var order = new Dictionary<string, int>();
    if (archive.GetEntry(Manifest) is not { } part)
      return order;

    try {
      using var manifest = LottieJson.Parse(_Unzip(part));
      foreach (var animation in manifest.RootElement.Member("animations").Items())
        if (animation.Member("id").Text() is { } id)
          order.TryAdd(id, order.Count);
    } catch (InvalidDataException) {
      // The animations are there without it, too.
    }

    return order;
  }

  /// <summary>A picture or font of the package. Files write the folder in several ways, or not at all.</summary>
  private static byte[]? _Find(byte[] data, string folder, string name) {
    var file = name.Replace('\\', '/').TrimStart('/');
    if (file.Length == 0)
      return null;

    using var archive = _Open(data);
    var whole = (folder.Replace('\\', '/').Trim('/') + '/' + file).TrimStart('/');
    var plain = file[(file.LastIndexOf('/') + 1)..];
    var part = archive.GetEntry(whole) ?? archive.GetEntry(file) ?? _OtherFolders.Select(place => archive.GetEntry(place + plain)).FirstOrDefault(static entry => entry != null);
    try {
      return part == null ? null : _Unzip(part);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Unpacks one part, going by what comes out of it and not by the size it announces.</summary>
  private static byte[] _Unzip(ZipArchiveEntry entry) {
    try {
      using var packed = entry.Open();
      using var unpacked = new MemoryStream();
      var buffer = new byte[16384];
      for (int count; (count = packed.Read(buffer)) > 0;) {
        if (unpacked.Length + count > _LargestPart)
          throw new InvalidDataException($"The part {entry.FullName} unpacks to more than {_LargestPart} bytes.");
        unpacked.Write(buffer, 0, count);
      }

      return unpacked.ToArray();
    } catch (Exception failure) when (failure is IOException or NotSupportedException or ArgumentException) {
      throw new InvalidDataException($"The part {entry.FullName} is damaged: {failure.Message}", failure);
    }
  }
}
