using System;
using System.IO;
using System.Text;

namespace Hawkynt.FileFormats.Video;

/// <summary>
/// Finds the bytes a streaming manifest names: segments, initialisation sections and keys of an HLS
/// playlist or a DASH MPD.
/// </summary>
/// <remarks>
/// Local only, on purpose. A manifest is a list of URIs and most of the ones in the wild are
/// <c>https:</c>, but a format library that opened sockets whenever it was handed a text file would
/// be a library nobody could safely hand a text file to. So three kinds of reference are followed —
/// a path relative to the manifest's own location, an absolute <c>file:</c> URI, and an RFC 2397
/// <c>data:</c> URI carrying the bytes inline — and anything with a network scheme is refused by
/// name rather than fetched.
/// <para/>
/// RFC 3986 reference resolution is <see cref="Uri"/>'s own; the relative forms a manifest uses
/// (<c>seg1.ts</c>, <c>../audio/seg1.m4s</c>, <c>/abs/path</c>) resolve against a <c>file:</c>
/// base exactly as they would against an <c>https:</c> one.
/// </remarks>
internal static class ManifestResources {

  /// <summary>The base every relative reference in a manifest stored as <paramref name="file"/> resolves against.</summary>
  internal static string BaseOf(FileInfo file) => new Uri(file.FullName, UriKind.Absolute).AbsoluteUri;

  /// <summary>Whether a reference is an inline <c>data:</c> URI.</summary>
  /// <remarks>
  /// Kept out of <see cref="Uri"/> altogether: a segment inlined as base64 is easily longer than the
  /// 65,519 characters <see cref="Uri"/> will hold.
  /// </remarks>
  internal static bool IsData(string reference) => reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether a reference needs a base to mean anything.</summary>
  internal static bool IsRelative(string reference) {
    reference = reference.Trim();
    if (IsData(reference) || Path.IsPathRooted(reference) && !reference.StartsWith('/'))
      return false;

    return !Uri.TryCreate(reference, UriKind.Absolute, out var absolute) || absolute.IsFile && !reference.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Resolves a reference against a base, leaving an absolute one as it is.</summary>
  /// <returns>An absolute reference: a <c>data:</c> URI as given, or an absolute URI's text.</returns>
  /// <exception cref="InvalidDataException">A relative reference with no base to resolve it against.</exception>
  internal static string Resolve(string reference, string? baseReference) {
    ArgumentNullException.ThrowIfNull(reference);
    reference = reference.Trim();

    if (IsData(reference))
      return reference;

    if (!IsRelative(reference))
      return new Uri(reference, UriKind.Absolute).AbsoluteUri;

    if (baseReference == null)
      throw new InvalidDataException(
        $"The manifest names '{reference}' relative to its own location, which bytes alone do not carry; open it from its file, or through VideoFormatRegistry.ReadFile, so the reference can be resolved.");

    if (IsData(baseReference))
      throw new InvalidDataException($"'{reference}' cannot be resolved against a data: URI.");

    return new Uri(new Uri(baseReference, UriKind.Absolute), reference).AbsoluteUri;
  }

  /// <summary>Reads the bytes a resolved reference names, optionally only a byte range of them.</summary>
  /// <param name="reference">An absolute reference from <see cref="Resolve"/>.</param>
  /// <param name="offset">Where the range starts, or <c>0</c>.</param>
  /// <param name="length">How long it is, or <c>null</c> for everything from <paramref name="offset"/> on.</param>
  /// <exception cref="NotSupportedException">The reference needs the network.</exception>
  /// <exception cref="FileNotFoundException">The file a reference names is not there.</exception>
  internal static byte[] Fetch(string reference, long offset = 0, long? length = null) {
    ArgumentNullException.ThrowIfNull(reference);
    if (offset < 0 || length is < 0)
      throw new InvalidDataException($"Byte range {offset}+{length} of '{_Short(reference)}' is negative.");

    if (IsData(reference))
      return _Slice(_DecodeDataUri(reference), offset, length, reference);

    var path = _LocalPath(reference);
    if (!File.Exists(path))
      throw new FileNotFoundException($"The manifest names '{path}', which does not exist.", path);

    using var stream = File.OpenRead(path);
    if (offset > stream.Length)
      throw new InvalidDataException($"Byte range starting at {offset} lies beyond the end of '{path}' ({stream.Length} bytes).");

    var available = stream.Length - offset;
    var take = length is { } wanted ? Math.Min(wanted, available) : available;
    if (take > Array.MaxLength)
      throw new NotSupportedException($"'{path}' is too large to hold in memory.");

    var result = new byte[take];
    stream.Position = offset;
    stream.ReadExactly(result);
    return result;
  }

  /// <summary>Whether a resource exists without reading it — used where a manifest leaves a count open.</summary>
  internal static bool Exists(string reference) {
    if (IsData(reference))
      return true;

    try {
      return File.Exists(_LocalPath(reference));
    } catch (NotSupportedException) {
      return false;
    }
  }

  /// <summary>An RFC 2397 <c>data:</c> URI for the given bytes, base64 coded.</summary>
  internal static string DataUri(string mediaType, ReadOnlySpan<byte> data)
    => "data:" + mediaType + ";base64," + Convert.ToBase64String(data);

  private static string _LocalPath(string reference) {
    var uri = new Uri(reference, UriKind.Absolute);
    if (!uri.IsFile)
      throw new NotSupportedException(
        $"'{_Short(reference)}' is a {uri.Scheme}: resource. This library reads local files and data: URIs only and never fetches from the network; download the presentation first.");

    return uri.LocalPath;
  }

  private static byte[] _Slice(byte[] data, long offset, long? length, string reference) {
    if (offset > data.Length)
      throw new InvalidDataException($"Byte range starting at {offset} lies beyond the end of '{_Short(reference)}' ({data.Length} bytes).");

    var take = (int)Math.Min(length ?? long.MaxValue, data.Length - offset);
    return data.AsSpan((int)offset, take).ToArray();
  }

  /// <summary>Decodes the payload of an RFC 2397 <c>data:</c> URI.</summary>
  private static byte[] _DecodeDataUri(string text) {
    var comma = text.IndexOf(',');
    if (comma < 0)
      throw new InvalidDataException("A data: URI has no ',' before its payload.");

    var header = text[5..comma];
    var payload = text[(comma + 1)..];
    if (header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
      try {
        // Percent-escapes only; '+' is a base64 digit here and not a space.
        return Convert.FromBase64String(payload.Contains('%') ? Uri.UnescapeDataString(payload) : payload);
      } catch (FormatException e) {
        throw new InvalidDataException("A data: URI's base64 payload is malformed.", e);
      }

    return Encoding.Latin1.GetBytes(Uri.UnescapeDataString(payload));
  }

  private static string _Short(string text) => text.Length <= 80 ? text : text[..77] + "...";
}
