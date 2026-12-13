using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Core;

/// <summary>One format an extension names, with the checks that can tell it from the others.</summary>
/// <typeparam name="TFormat">The registry's format identifier.</typeparam>
/// <param name="Format">The format.</param>
/// <param name="Priority">Its detection priority; lower is more trusted, as with <see cref="FormatDetectionPriorityAttribute"/>.</param>
/// <param name="MatchesMagic">Whether the format's magic bytes are present.</param>
/// <param name="MatchesSignature">The format's <see cref="IImageFormatMetadata{TSelf}.MatchesSignature"/>.</param>
/// <param name="MatchesContent">The format's <see cref="IImageFormatMetadata{TSelf}.MatchesContent"/>.</param>
/// <param name="TryParse">Whether the format's reader accepts the bytes.</param>
public readonly record struct SharedExtensionCandidate<TFormat>(
  TFormat Format,
  int Priority,
  Func<byte[], bool>? MatchesMagic,
  Func<byte[], bool?>? MatchesSignature,
  Func<byte[], bool?>? MatchesContent,
  Func<byte[], bool>? TryParse);

/// <summary>Chooses among the formats that share a file extension by what the file contains.</summary>
/// <remarks>
/// An extension such as <c>.pnt</c> is claimed by MacPaint, DeskMate Paint and Prism Paint, and the
/// name alone cannot say which one a file is. The bytes can. The checks run cheapest and most
/// trusted first, and each tier is consulted only when the ones before it decided nothing:
/// <list type="number">
///   <item>The format the global magic table found in the header, when the extension names it and no
///   other candidate outranks it: nothing beyond the header is read.</item>
///   <item>A candidate's magic bytes or <see cref="IImageFormatMetadata{TSelf}.MatchesSignature"/> over
///   the content, ranked by priority — a signature further in than the header shows counts here; a
///   format outside the candidates that matched with a better priority keeps the file. A candidate
///   whose signature check answers <c>false</c> is out of the running.</item>
///   <item>A format outside the candidates that matched by real magic bytes and whose reader takes the
///   file: a structural guess never takes a file away from a signature.</item>
///   <item>A candidate's structural check, <see cref="IImageFormatMetadata{TSelf}.MatchesContent"/>; one
///   answering <c>false</c> is out of the running for the trial parse too.</item>
///   <item>A trial parse by each remaining candidate's reader, in priority then registration order,
///   only when the whole file is in hand.</item>
///   <item>A heuristic signature match outside the candidates, then the extension's default.</item>
/// </list>
/// Only extensions with two or more candidates come this way; every other file is detected exactly
/// as before.
/// </remarks>
public static class SharedExtensionDetection {

  /// <summary>The most bytes read to decide among candidates; a longer file gets no trial parse.</summary>
  public const int ContentLimit = 8 * 1024 * 1024;

  /// <summary>Reads the start of a file, up to <paramref name="limit"/> bytes.</summary>
  public static byte[] ReadPrefix(Stream stream, int limit) {
    ArgumentNullException.ThrowIfNull(stream);
    var length = stream.CanSeek ? (int)Math.Min(limit, Math.Max(0, stream.Length - stream.Position)) : limit;
    var buffer = new byte[length];
    var total = 0;
    while (total < buffer.Length) {
      var read = stream.Read(buffer, total, buffer.Length - total);
      if (read <= 0)
        break;

      total += read;
    }

    return total == buffer.Length ? buffer : buffer[..total];
  }

  /// <summary>What the global magic table made of a header.</summary>
  /// <param name="Format">The format found, or the registry's unknown value.</param>
  /// <param name="Priority">Its detection priority.</param>
  /// <param name="ByMagicBytes">Whether it matched by magic bytes rather than a heuristic check.</param>
  /// <param name="TryParse">Whether that format's reader accepts the bytes; a format outside the
  /// extension's candidates keeps a file by its magic only if it can read it.</param>
  public readonly record struct MagicMatch<TFormat>(TFormat Format, int Priority, bool ByMagicBytes, Func<byte[], bool>? TryParse = null);

  /// <summary>Detects the format of a file whose extension several formats share.</summary>
  /// <param name="stream">The file, positioned at its start.</param>
  /// <param name="candidates">The formats the extension names, in registration order; the first is the extension's default.</param>
  /// <param name="headerLength">How much of the file the global magic table is shown.</param>
  /// <param name="detectMagic">The registry's global magic-table walk.</param>
  /// <param name="unknown">The registry's value for no format.</param>
  /// <remarks>
  /// Reads only the header when the magic table already names a candidate that no other candidate
  /// outranks; otherwise reads up to <see cref="ContentLimit"/> bytes and lets <see cref="Resolve{TFormat}"/> decide.
  /// </remarks>
  public static TFormat Detect<TFormat>(
    Stream stream,
    IReadOnlyList<SharedExtensionCandidate<TFormat>> candidates,
    int headerLength,
    Func<byte[], MagicMatch<TFormat>> detectMagic,
    TFormat unknown) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(detectMagic);
    var start = stream.CanSeek ? stream.Position : 0;
    var header = ReadPrefix(stream, headerLength);
    if (header.Length < 2)
      return unknown;

    var magic = detectMagic(header);
    if (_IsUnrivalledCandidate(candidates, magic, unknown))
      return magic.Format;

    byte[] content;
    bool complete;
    if (stream.CanSeek) {
      stream.Position = start;
      content = ReadPrefix(stream, ContentLimit);
      complete = stream.Position >= stream.Length;
    } else {
      var rest = ReadPrefix(stream, ContentLimit - header.Length);
      content = [.. header, .. rest];
      complete = stream.ReadByte() < 0;
    }

    return Resolve(candidates, content, complete, magic, unknown);
  }

  /// <summary>Detects the format of a file, held whole in memory, whose extension several formats share.</summary>
  public static TFormat Detect<TFormat>(
    byte[] content,
    IReadOnlyList<SharedExtensionCandidate<TFormat>> candidates,
    int headerLength,
    Func<byte[], MagicMatch<TFormat>> detectMagic,
    TFormat unknown) {
    ArgumentNullException.ThrowIfNull(content);
    ArgumentNullException.ThrowIfNull(detectMagic);
    if (content.Length < 2)
      return unknown;

    var magic = detectMagic(content.Length <= headerLength ? content : content[..headerLength]);
    return _IsUnrivalledCandidate(candidates, magic, unknown)
      ? magic.Format
      : Resolve(candidates, content, true, magic, unknown);
  }

  /// <summary>Whether the magic table named a candidate that no other candidate outranks, so nothing more need be read.</summary>
  private static bool _IsUnrivalledCandidate<TFormat>(IReadOnlyList<SharedExtensionCandidate<TFormat>> candidates, MagicMatch<TFormat> magic, TFormat unknown) {
    var comparer = EqualityComparer<TFormat>.Default;
    if (comparer.Equals(magic.Format, unknown))
      return false;

    var found = false;
    foreach (var candidate in candidates) {
      if (comparer.Equals(candidate.Format, magic.Format))
        found = true;
      else if (candidate.Priority < magic.Priority)
        return false;
    }

    return found;
  }

  /// <summary>Picks the candidate the content belongs to.</summary>
  /// <param name="candidates">The formats the extension names, in registration order; the first is the extension's default.</param>
  /// <param name="content">The file, or its first <see cref="ContentLimit"/> bytes.</param>
  /// <param name="complete">Whether <paramref name="content"/> is the whole file.</param>
  /// <param name="magic">What the global magic table found in the header.</param>
  /// <param name="unknown">The registry's value for no format.</param>
  public static TFormat Resolve<TFormat>(
    IReadOnlyList<SharedExtensionCandidate<TFormat>> candidates,
    byte[] content,
    bool complete,
    MagicMatch<TFormat> magic,
    TFormat unknown) {
    ArgumentNullException.ThrowIfNull(candidates);
    ArgumentNullException.ThrowIfNull(content);
    var comparer = EqualityComparer<TFormat>.Default;
    var hasMagic = !comparer.Equals(magic.Format, unknown);
    if (candidates.Count == 0)
      return magic.Format;

    Span<bool> rejected = candidates.Count <= 64 ? stackalloc bool[candidates.Count] : new bool[candidates.Count];
    var best = -1;
    var magicIsCandidate = false;
    for (var i = 0; i < candidates.Count; ++i)
      if (hasMagic && comparer.Equals(candidates[i].Format, magic.Format)) {
        best = i;
        magicIsCandidate = true;
        break;
      }

    for (var i = 0; i < candidates.Count; ++i) {
      if (i == best && magicIsCandidate)
        continue;

      var candidate = candidates[i];
      var signature = _Ask(candidate.MatchesSignature, content);
      if (signature == false) {
        rejected[i] = true;
        continue;
      }

      if ((signature == true || _Ask(candidate.MatchesMagic, content)) && (best < 0 || candidate.Priority < candidates[best].Priority))
        best = i;
    }

    if (best >= 0 && (!hasMagic || magicIsCandidate || candidates[best].Priority <= magic.Priority))
      return candidates[best].Format;

    // A format outside the candidates whose reader cannot take the file was a coincidence of bytes.
    if (hasMagic && complete && magic.TryParse != null && !_Ask(magic.TryParse, content)) {
      hasMagic = false;
      if (best >= 0)
        return candidates[best].Format;
    }

    if (hasMagic && magic.ByMagicBytes)
      return magic.Format;

    best = -1;
    for (var i = 0; i < candidates.Count; ++i) {
      if (rejected[i])
        continue;

      var structure = _Ask(candidates[i].MatchesContent, content);
      if (structure == false)
        rejected[i] = true;
      else if (structure == true && (best < 0 || candidates[i].Priority < candidates[best].Priority))
        best = i;
    }

    if (best >= 0)
      return candidates[best].Format;

    if (complete) {
      best = -1;
      for (var i = 0; i < candidates.Count; ++i)
        if (!rejected[i] && (best < 0 || candidates[i].Priority < candidates[best].Priority) && _Ask(candidates[i].TryParse, content))
          best = i;

      if (best >= 0)
        return candidates[best].Format;
    }

    return hasMagic ? magic.Format : candidates[0].Format;
  }

  private static bool? _Ask(Func<byte[], bool?>? check, byte[] content) {
    if (check == null)
      return null;

    try {
      return check(content);
    } catch {
      return false;
    }
  }

  private static bool _Ask(Func<byte[], bool>? check, byte[] content) {
    if (check == null)
      return false;

    try {
      return check(content);
    } catch {
      return false;
    }
  }
}
