using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.RealMedia;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.RealVideo6.Tests;

/// <summary>Decodes the two RealVideo 6 films of FFmpeg's FATE suite and compares every picture.</summary>
/// <remarks>
/// The films (<c>rv60/test72x72.rmhd</c>, <c>rv60/test512x512.rmhd</c> from fate-suite.ffmpeg.org) are
/// not redistributed here. Set <c>RV60_SAMPLES</c> to a folder holding them. The expected MD5 of each
/// picture's 4:2:0 planes is FFmpeg 9.1's <c>-threads 1 -f framemd5 -pix_fmt yuv420p</c> output for the
/// same files, captured once and kept below so the comparison does not need FFmpeg at test time. Both
/// files are cut short by the suite, and FFmpeg drops the final, incomplete picture of each, as the
/// RealMedia reader here does.
/// </remarks>
[TestFixture]
public sealed class Rv60DecoderSampleTests {

  private const string _VARIABLE = "RV60_SAMPLES";

  private static readonly string[] _Expected72 = [
    "faef4b1ddbf8b635d9e91f0ca6660972", "11f46dc0e9d4911405e3e832747876a8", "43640534a02909a3d6f2dd097b6b1472",
    "5e8cda9d296f866a2b0bc59e56defc71", "3888dd72ad99ea8ed395d7aee15a8f41", "289ac47c26eba556cd63a705e94b261b",
    "21c0f291ad88e6ae1bba959ed3fd268a", "3f95476d05cb5c693aefdd7c796ebdcc", "a7993fc4beb2c814f63ac496fc9039f6",
    "820aaf44372837dcdd0165ec25c61308", "47da976676334941fe05b29b2f21954f", "3652a5ea9312548db7126037373a342c",
    "466972c238ddce40593665ce2d4b963b", "ea97eb59e037208d7add40c11c88b80c", "091c835e991cc30477a4a77ae9fd9587",
    "8af85db236fcdc6d152cd15d7509aa2d", "9e917dfa7f8f1bf92a0b1db69f20660f", "ea9fc99351686afeb80455031197662d",
    "83ed85b23238e5a73b6d2b079bb50096", "3fa77fdfa0bec7d4116efab6d1fde11f", "356dd70b18cafb193126655ec4fa8ba4",
    "4b6731d1945cdb05e061584e3f2ccee9", "c797d7e83112497bf0412b03c4baa519", "3027ef7831c669eaf4dd01014c07db05",
    "9ea6ad2f6be52913a45b5255fa6553d7", "e68d4985ff4d8cff3401fb9dab87cc1b", "fef6dc2953011359aedf893a6fd25759",
    "8a184d8a7f21701b39010127f2427fbc", "7f74bd2bc7224ec94b4856eb6775df4e", "c36fd783ef5a80d3fbc8e5bd58270cf7",
    "b6d0881ac698da5d2fdc6baeea53170b", "034d7827c5c3ab4668d84bc999f0cab0", "2b08ac9b35b52a20c073012357253e3b",
    "5c878e1715644d7880cd666521dc7aa9", "c731a402e489babbc7024883397246a7",
  ];

  private static readonly string[] _Expected512 = [
    "5f714989eb86bd9efde324586d270bd0", "c4eecc342471327d34767d4ef131eed1",
    "dc556c5104cc6381ee4b88921019db4a", "764437898d6f1e9d0287f9758223273a",
  ];

  private static IEnumerable<TestCaseData> _Films() {
    yield return new TestCaseData("test72x72.rmhd", 72, 72, _Expected72).SetName("Fate72x72_MatchesFFmpegPictureForPicture");
    yield return new TestCaseData("test512x512.rmhd", 512, 512, _Expected512).SetName("Fate512x512_MatchesFFmpegPictureForPicture");
  }

  [TestCaseSource(nameof(_Films))]
  [Category("Regression")]
  public void FateFilm(string name, int width, int height, string[] expected) {
    var directory = Environment.GetEnvironmentVariable(_VARIABLE);
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, name);
    if (path == null || !File.Exists(path))
      Assert.Inconclusive($"Set {_VARIABLE} to a folder holding FFmpeg's FATE file rv60/{name}.");

    var bytes = File.ReadAllBytes(path!);
    Assert.That(VideoFormatRegistry.Detect(bytes, ".rmhd"), Is.EqualTo(VideoFormatRegistry.Detect(bytes, ".rm")));
    var container = RealMediaReader.FromBytes(bytes);
    var stream = container.StreamInfos.Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(Rv60VideoDecoder.Accepts(stream), Is.True);
    Assert.That((stream.Width, stream.Height), Is.EqualTo((width, height)));

    var decoder = Rv60VideoDecoder.Create(stream);
    var pictures = new List<RawImage>();
    foreach (var packet in RealMediaContainer.ReadPackets(container, stream.Index))
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());

    var actual = pictures.Select(static p => Convert.ToHexStringLower(MD5.HashData(p.PixelData))).ToArray();
    Assert.That(actual, Is.EqualTo(expected));
  }

  [Test]
  [Category("Regression")]
  public void EveryFilmInTheFolder_MatchesFFmpeg()
    => RealSampleComparison.Run(_VARIABLE, Rv60VideoDecoder.Accepts, "yuv420p");
}
