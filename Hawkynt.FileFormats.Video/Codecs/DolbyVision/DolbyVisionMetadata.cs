using System.Collections.Generic;

namespace FileFormat.Codecs;

/// <summary>One block of display metadata: advice for fitting the picture to a display.</summary>
/// <param name="Level">The kind of block, 1 to 11 and 253 to 255.</param>
/// <param name="Values">The fields of the block by name; empty for a kind this library does not know.</param>
public sealed record DolbyVisionDisplayBlock(int Level, IReadOnlyDictionary<string, int> Values);

/// <summary>What the Dolby Vision metadata of a picture says beside how it is composed.</summary>
/// <param name="Profile">The profile the metadata looks like: 4, 5, 7 or 8, or 0 for none of them.</param>
/// <param name="SourceMinimum">The darkest light of the mastering display, as a 12-bit PQ code.</param>
/// <param name="SourceMaximum">The brightest light of the mastering display, as a 12-bit PQ code.</param>
/// <param name="DisplayBlocks">The blocks of display metadata in the order of the stream. They are not applied.</param>
public sealed record DolbyVisionMetadata(
  int Profile, int SourceMinimum, int SourceMaximum, IReadOnlyList<DolbyVisionDisplayBlock> DisplayBlocks);
