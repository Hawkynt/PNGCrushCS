using System;
using FileFormat.Core;

namespace FileFormat.Ilbm.Tests;

/// <summary>
/// An ILBM with masking 2 (<c>mskHasTransparentColor</c>): the BMHD's transparent colour index is
/// drawn clear, as Deark draws it.
/// </summary>
/// <remarks>
/// The two files below were built by hand and decoded by Deark (ilbm module, commit 70c2acb); the
/// expected RGBA is its PNG output. Deark applies the key only to an indexed picture of at most eight
/// planes that is not HAM, after the half-brite palette is expanded.
/// </remarks>
[TestFixture]
public sealed class IlbmTransparentColourTests {

  // 4x2, two planes, CMAP black/red/green/blue, masking 2, transparent colour 2, pixels 0 1 2 3 / 2 2 1 0.
  private static readonly byte[] _Indexed = Convert.FromHexString(
    "464F524D00000044494C424D424D4844000000140004000200000000020200000002010100040002434D41500000000C"
    + "000000FF000000FF000000FF424F445900000008500030002000C000");

  private static readonly byte[] _IndexedDeark = [
    0, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 0, 0, 0, 255, 255,
    0, 255, 0, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255,
  ];

  // 4x1, six planes, CAMG half-brite, 32-entry CMAP, masking 2, transparent colour 40, pixels 8 40 8 41.
  private static readonly byte[] _HalfBrite = Convert.FromHexString(
    "464F524D000000A8494C424D424D4844000000140004000100000000060200000028010100040001434D415000000060"
    + "00FF0008F72810EF5018E77820DFA028D7C830CFF038C71840BF4048B76850AF9058A7B8609FE0689708708F30788758"
    + "807F808877A8906FD09867F8A05F20A85748B04F70B84798C03FC0C837E8D02F10D82738E01F60E81788F00FB0F807D8"
    + "43414D470000000400000080424F44590000000C100000000000F00000005000");

  private static readonly byte[] _HalfBriteDeark = [
    64, 191, 64, 255, 32, 95, 32, 0, 64, 191, 64, 255, 36, 91, 52, 255,
  ];

  [Test]
  [Category("Unit")]
  public void Masking2_IndexedPicture_MatchesDeark() {
    var raw = IlbmFile.ToRawImage(IlbmReader.FromBytes(_Indexed));

    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(raw.AlphaTable, Is.Not.Null);
      Assert.That(raw.ToRgba32(), Is.EqualTo(_IndexedDeark));
    });
  }

  [Test]
  [Category("Unit")]
  public void Masking2_HalfBritePicture_KeysTheExpandedIndex() {
    var raw = IlbmFile.ToRawImage(IlbmReader.FromBytes(_HalfBrite));
    Assert.That(raw.ToRgba32(), Is.EqualTo(_HalfBriteDeark));
  }

  [Test]
  [Category("Unit")]
  public void NoMasking_DecodesOpaque() {
    var file = IlbmReader.FromBytes(_Indexed) with { Masking = IlbmMasking.None };
    Assert.That(IlbmFile.ToRawImage(file).AlphaTable, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Masking2_HamPicture_DecodesOpaque() {
    // HAM colours are not palette entries, so Deark leaves the key unapplied.
    var file = IlbmReader.FromBytes(_HalfBrite) with { ViewportMode = 0x800 };
    var raw = IlbmFile.ToRawImage(file);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgb24));
  }
}
