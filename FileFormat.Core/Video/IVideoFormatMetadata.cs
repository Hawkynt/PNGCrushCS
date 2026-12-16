using System;

namespace FileFormat.Core;

/// <summary>
/// Declares a container format's identity: extensions and signature matching. The counterpart of
/// <see cref="IImageFormatMetadata{TSelf}"/> for containers.
/// </summary>
/// <remarks>
/// Separate from the image one rather than shared because the parts of it a container has no meaning
/// for are the larger half. A container has no palette, no dimensions of its own and no video mode
/// in the sense the image side uses the word — those belong to the streams inside it, and a stream
/// is not the file.
/// </remarks>
public interface IVideoFormatMetadata<TSelf> where TSelf : IVideoFormatMetadata<TSelf> {

  /// <summary>The canonical file extension for this container (e.g. ".avi").</summary>
  static abstract string PrimaryExtension { get; }

  /// <summary>All recognised file extensions for this container.</summary>
  static abstract string[] FileExtensions { get; }

  /// <summary>Tests whether the given file header matches this container's signature. Returns
  /// <c>true</c> (match), <c>false</c> (explicitly not this format), or <c>null</c> (no opinion —
  /// fall back to attribute-based matching).</summary>
  static virtual bool? MatchesSignature(ReadOnlySpan<byte> header) => null;

  /// <summary>How many leading bytes <see cref="MatchesExtendedProbe"/> needs, or zero for a container
  /// whose signature fits the ordinary header that <see cref="MatchesSignature"/> is handed.</summary>
  /// <remarks>
  /// For a container whose identifying bytes lie past that header, such as a cartridge image whose
  /// player stores its media pointers several kilobytes in. Detection asks such a container only
  /// after every ordinary signature has declined a file.
  /// </remarks>
  static virtual int ExtendedProbeLength => 0;

  /// <summary>Tests the first <see cref="ExtendedProbeLength"/> bytes of a file, together with its
  /// total length, against this container's signature.</summary>
  static virtual bool MatchesExtendedProbe(ReadOnlySpan<byte> probe, long length) => false;
}
