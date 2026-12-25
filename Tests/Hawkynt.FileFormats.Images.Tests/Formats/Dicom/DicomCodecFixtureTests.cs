using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Dicom;

namespace FileFormat.Dicom.Tests;

/// <summary>Decodes files GDCM compressed and compares with what pydicom decoded from them; see <see cref="DicomCodecFixtures"/>.</summary>
[TestFixture]
public sealed class DicomCodecFixtureTests {

  /// <summary>Largest difference allowed from pydicom's samples: zero for lossless syntaxes, IDCT / wavelet rounding for lossy ones.</summary>
  private static readonly Dictionary<string, int> _Tolerance = new() {
    ["jpeg_baseline_gray8"] = 1,
    ["jpeg_baseline_rgb8"] = 1,
    ["j2k_lossy_gray8"] = 1,
  };

  private static IEnumerable<TestCaseData> _Cases()
    => DicomCodecFixtures.All.Select(f => new TestCaseData(f).SetName($"DicomFixture_{f.Name}"));

  [TestCaseSource(nameof(_Cases))]
  [Category("Integration")]
  public void Decode_MatchesPydicom(DicomCodecFixtures.Fixture fixture) {
    var file = DicomReader.FromBytes(Convert.FromBase64String(fixture.File));
    var expectedBytes = Convert.FromBase64String(fixture.Samples);
    var expected = new long[expectedBytes.Length / 2];
    for (var i = 0; i < expected.Length; ++i)
      expected[i] = expectedBytes[i * 2] | expectedBytes[i * 2 + 1] << 8;

    var actual = DicomFile.GetFrameSamples(file, 0);
    Assert.That(actual, Has.Length.EqualTo(expected.Length));

    var tolerance = _Tolerance.GetValueOrDefault(fixture.Name);
    var worst = 0L;
    for (var i = 0; i < expected.Length; ++i)
      worst = Math.Max(worst, Math.Abs(actual[i] - expected[i]));

    Assert.That(worst, Is.LessThanOrEqualTo(tolerance), $"{fixture.Name}: largest difference from pydicom");
  }
}
