using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using FileFormat.Heif;

namespace FileFormat.Avif;

public static partial class AvifWriter {

  /// <summary>
  /// The <c>moov</c> box of an image sequence (brand <c>avis</c>): a <c>pict</c> track of <c>av01</c>
  /// samples and, where the frames have alpha, an <c>auxv</c> track that refers to it. Each sample is a
  /// key frame, since this library's AV1 encoder codes nothing else, so every one is a sync sample and
  /// the file is larger than an inter-coded one would be.
  /// </summary>
  private static byte[] _BuildMoovBox(_Content content, IReadOnlyList<AvifFrame> frames, int? playCount, uint mediaOffset) {
    // Coding constraints, which HEIF demands in every sample entry of a sequence: all reference
    // pictures are intra-coded, intra prediction is used, and a picture refers to no other.
    var constraints = _FullBox(IsoBmffBox.FourCC("ccst"), [0xC0, 0, 0, 0]);

    List<byte[]> colourEntry = [_BuildAv1CBox(false), _BuildColrBox()];
    if (content.IccProfile != null)
      colourEntry.Add(_BuildIccBox(content.IccProfile));
    colourEntry.Add(constraints);

    List<IsoBmffTrackLayout> tracks = [
      new("av01", colourEntry, _Sizes(content.Colour), _Start(content.Colour), Meta: _BuildTrackMetaBox(content, mediaOffset)),
    ];
    if (content.Alpha.Count > 0)
      tracks.Add(new(
        "av01",
        [_BuildAv1CBox(true), constraints, _FullBox(IsoBmffBox.FourCC("auxi"), Encoding.ASCII.GetBytes(_ALPHA_URN))],
        _Sizes(content.Alpha), _Start(content.Alpha), "auxv", 1));

    var durations = frames.Select(frame => (uint)Math.Max(0, frame.DurationMilliseconds)).ToList();
    return IsoBmffTrackWriter.BuildMoov(content.Width, content.Height, durations, tracks, playCount);

    uint _Start(IReadOnlyList<_Extent> samples) => checked(mediaOffset + (uint)samples[0].Offset);
    static List<int> _Sizes(IReadOnlyList<_Extent> samples) => samples.Select(sample => sample.Length).ToList();
  }
}
