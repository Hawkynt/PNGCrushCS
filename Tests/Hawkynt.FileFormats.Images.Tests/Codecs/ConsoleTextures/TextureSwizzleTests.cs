using System.Linq;
using FileFormat.Codecs.ConsoleTextures;

namespace FileFormat.Codecs.ConsoleTextures.Tests;

[TestFixture]
public sealed class TextureSwizzleTests {

  [TestCase(0, 0, 32, 0)]
  [TestCase(15, 0, 32, 15)]
  [TestCase(16, 0, 32, 128)]
  [TestCase(0, 1, 32, 16)]
  [TestCase(0, 8, 32, 256)]
  [TestCase(17, 9, 32, 256 + 128 + 16 + 1)]
  [Category("Unit")]
  public void PspByteOffset_FollowsSixteenByEightBlocks(int column, int row, int stride, int expected)
    => Assert.That(TextureSwizzle.PspByteOffset(column, row, stride), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void PspSwizzle_RoundTrips() {
    var linear = Enumerable.Range(0, 64 * 16).Select(static i => (byte)(i * 7)).ToArray();
    var stored = new byte[linear.Length];
    var back = new byte[linear.Length];
    TextureSwizzle.PspSwizzle(linear, stored, 64, 16);
    TextureSwizzle.PspUnswizzle(stored, back, 64, 16);
    Assert.Multiple(() => {
      Assert.That(stored, Is.Not.EqualTo(linear));
      Assert.That(back, Is.EqualTo(linear));
    });
  }

  /// <summary>Vita: x on the odd bits, y on the even ones; the order a real 256×256 GXT file decodes with.</summary>
  [TestCase(0, 0, 4, 4, 0)]
  [TestCase(0, 1, 4, 4, 1)]
  [TestCase(1, 0, 4, 4, 2)]
  [TestCase(1, 1, 4, 4, 3)]
  [TestCase(0, 2, 4, 4, 4)]
  [TestCase(2, 0, 4, 4, 8)]
  [TestCase(3, 3, 4, 4, 15)]
  [TestCase(4, 0, 8, 4, 16)]
  [TestCase(0, 4, 4, 8, 16)]
  [Category("Unit")]
  public void VitaSwizzledIndex_MatchesKnownPositions(int x, int y, int width, int height, int expected)
    => Assert.That(TextureSwizzle.VitaSwizzledIndex(x, y, width, height), Is.EqualTo(expected));

  /// <summary>RSX: x on the even bits first, leftover bits of the longer side on top (GtfDdsSharp's order).</summary>
  [TestCase(1, 0, 4, 4, 1)]
  [TestCase(0, 1, 4, 4, 2)]
  [TestCase(2, 0, 4, 4, 4)]
  [TestCase(0, 2, 4, 4, 8)]
  [TestCase(4, 0, 8, 2, 8)]
  [TestCase(1, 1, 8, 2, 3)]
  [TestCase(0, 3, 2, 8, 6)]
  [Category("Unit")]
  public void RsxSwizzledIndex_MatchesKnownPositions(int x, int y, int width, int height, int expected)
    => Assert.That(TextureSwizzle.RsxSwizzledIndex(x, y, width, height), Is.EqualTo(expected));

  [TestCase(16, 16)]
  [TestCase(32, 8)]
  [TestCase(8, 32)]
  [Category("Unit")]
  public void MortonOrders_ArePermutations(int width, int height) {
    var vita = new bool[width * height];
    var rsx = new bool[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      vita[TextureSwizzle.VitaSwizzledIndex(x, y, width, height)] = true;
      rsx[TextureSwizzle.RsxSwizzledIndex(x, y, width, height)] = true;
    }
    Assert.Multiple(() => {
      Assert.That(vita, Has.All.True);
      Assert.That(rsx, Has.All.True);
    });
  }

  [TestCase(0, 0, 64, 0)]
  [TestCase(31, 0, 64, 31)]
  [TestCase(0, 1, 64, 32)]
  [TestCase(32, 0, 64, 1024)]
  [TestCase(0, 32, 64, 2048)]
  [TestCase(0, 32, 40, 2048)]
  [Category("Unit")]
  public void VitaTiledIndex_UsesThirtyTwoSquareTiles(int x, int y, int width, int expected)
    => Assert.That(TextureSwizzle.VitaTiledIndex(x, y, width), Is.EqualTo(expected));

  /// <summary>Spot values of addrlib's micro-tile pixel index.</summary>
  [TestCase(1, 0, 32, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable, 1)]
  [TestCase(0, 1, 32, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable, 2)]
  [TestCase(7, 7, 64, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable, 63)]
  [TestCase(4, 0, 32, (int)TextureSwizzle.GcnMicroTileType.NonDisplayable, 16)]
  [TestCase(0, 1, 32, (int)TextureSwizzle.GcnMicroTileType.Displayable, 4)]
  [TestCase(4, 0, 32, (int)TextureSwizzle.GcnMicroTileType.Displayable, 8)]
  [TestCase(0, 1, 8, (int)TextureSwizzle.GcnMicroTileType.Displayable, 16)]
  [TestCase(0, 1, 128, (int)TextureSwizzle.GcnMicroTileType.Displayable, 1)]
  [TestCase(1, 0, 16, (int)TextureSwizzle.GcnMicroTileType.Rotated, 8)]
  [Category("Unit")]
  public void GcnThinMicroTileIndex_MatchesAddrlib(int x, int y, int bits, int type, int expected)
    => Assert.That(TextureSwizzle.GcnThinMicroTileIndex(x, y, bits, (TextureSwizzle.GcnMicroTileType)type), Is.EqualTo(expected));

  [Test]
  [Category("Unit")]
  public void Gcn1DThin_PlacesMicroTilesInRows() {
    Assert.Multiple(() => {
      Assert.That(TextureSwizzle.Gcn1DThinIndex(8, 0, 16, 32, TextureSwizzle.GcnMicroTileType.NonDisplayable), Is.EqualTo(64));
      Assert.That(TextureSwizzle.Gcn1DThinIndex(0, 8, 16, 32, TextureSwizzle.GcnMicroTileType.NonDisplayable), Is.EqualTo(128));
    });
  }
}
