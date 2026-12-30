using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Sai2.Tests;

[TestFixture]
public sealed class Sai2ReaderTests {

  /// <summary>Rows of blocks out of two real documents, as the application packed them.</summary>
  private const string _RealRow = "FF080900FFA24F0080FD80FD80FD80FD80FD80FD80FD809D80FD80FD80FD80FD80FD80FD80FD809D80FD80FD80FD80FD80FD807DD302AE2C603FE036603F603F603F603F603F60DFF5802B3FB38029B30BB8B280FD805BFF033400FFA8CF0080FD80F5B3802BB72DE0C92CE0CC02B62C60CB02AECC02C62C60DB02B62C603F603F603F6010603F603FE0C9D4029E4C3DE0CA02C62D60CB02B62D603F603F603FE02F603F60FCDC880B7872CAA7029EDC8E08B8F2BB8027D32F60CAFD2EE0C9F4BB802D0FD8B20B9872BF8029F30BD8B2F7802D0FF8B2802B3B802DF3802D0BD80FD80DD80F187FCAA822E089A0EDEB8027CAA7029ECCFE3FE0C9A53EE0C9CCFF039E5CEA03BE3C60CB3FE0C9CC3F60CAFD03B6FC3D60CB03A6CCF6802B7F0BB8722A60CB03B6EC00BE2C603F6017FF090900FFF3";

  private const string _OtherRealRow = "FF0B1300FFAFE300800FE8011B008B044303F5C0E1B09F70C17087D040C00EF4840D844586F18412E201E6005350966BC07EC07EC07EC07EC07EC07EC0FE027C40135803B828B81D8809668731854B8669841C0276A029AC215C341C29641123B0079882BA7C03F603F603F603F603F603F603F617E0038E013102F4305095606520FE20CD82980D1A266C2460078E053112F470D063E12AA112D80030051F233B603F603F603F603F603F603F607F013E602A505CC07300AA1C6C150C26A8D6601104CD16CE15B0035383E20A9E4310AA6165A12F18043005BBE346C07EC07EC07EC07EC07EC07EC0FE02FF003600FFF7";

  private static byte[] _Record(uint id, string name, string kind = "norm", string mode = "norm", int opacity = 100, int depth = 0, int locks = 0, int seen = 1, int clipped = 0, (int X, int Y, int Columns, int Rows) grid = default, bool hasMask = false) {
    var text = Encoding.Unicode.GetBytes(name);
    return [
      .. "layr"u8, .. _Numbers((int)id, 0, 1), .. Encoding.ASCII.GetBytes(kind), .. _Numbers(0, 0, grid.X, grid.Y, grid.Columns, grid.Rows), .. Encoding.ASCII.GetBytes(mode),
      .. _Numbers(opacity), (byte)depth, (byte)locks, (byte)seen, (byte)clipped,
      .. hasMask ? (byte[])[.. "lmsk"u8, .. _Numbers(24), .. new byte[24]] : [],
      .. "name"u8, .. _Numbers(2 + text.Length), (byte)name.Length, 0, .. text, .. _Numbers(0)
    ];
  }

  private static byte[] _Numbers(params int[] values) => [.. values.SelectMany(BitConverter.GetBytes)];

  private static byte[] _Document(int width, int height, bool hasOpacity, params (string, uint, byte[])[] chunks) => Sai2Container.Write(width, height, 72, hasOpacity, 0, chunks);

  private static byte[] _Bits(string bits) {
    var result = new byte[(bits.Replace(" ", "").Length + 7) / 8];
    var at = 0;
    foreach (var bit in bits.Where(static c => c != ' '))
      result[at / 8] |= (byte)((bit - '0') << at++ % 8);
    return result;
  }

  // One line for each kind of code: zeros, a one, the last bit of the code; then the lower bits of the size, the lowest first, and the sign.
  [TestCase("10", new short[] { 0 })]
  [TestCase("11 0 0", new short[] { 1 })]
  [TestCase("11 0 1", new short[] { -1 })]
  [TestCase("11 1 0", new short[] { 2 })]
  [TestCase("010 00 0", new short[] { 3 })]
  [TestCase("010 11 1", new short[] { -6 })]
  [TestCase("011 101 0", new short[] { 12 })]
  [TestCase("000000010 10000000000000 1 10", new short[] { -16384, 0 })]
  [TestCase("000000011 0000000", new short[] { 0, 0, 0, 0, 0, 0, 0, 0 })]
  [TestCase("000000011 1000000 11 0 0", new short[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 })]
  [Category("Unit")]
  public void Differences_AreReadAndWrittenBitByBit(string bits, short[] expected) {
    var data = _Bits(bits);
    var values = new short[expected.Length];
    var reader = new Sai2BitReader(data);
    reader.Read(values);
    var writer = new Sai2BitWriter();
    writer.Write(expected);

    Assert.That(values, Is.EqualTo(expected));
    Assert.That(reader.BytesRead, Is.EqualTo(data.Length));
    Assert.That(writer.Finish(), Is.EqualTo(data));
  }

  /// <summary>The application never writes a run of more than 134, though the bits could say 135.</summary>
  [TestCase(134, 1)]
  [TestCase(135, 2)]
  [TestCase(142, 2)]
  [Category("Unit")]
  public void LongRuns_AreCutWhereTheApplicationCutsThem(int length, int runs) {
    var writer = new Sai2BitWriter();
    writer.Write(new short[length]);
    var data = writer.Finish();
    var tail = length - 134;

    Assert.That(data[..2], Is.EqualTo(_Bits("000000011 0111111")));
    Assert.That(data, Has.Length.EqualTo(runs == 1 ? 2 : tail < 8 ? 2 + (2 * tail + 7) / 8 : 4));
    var back = new short[length];
    new Sai2BitReader(data).Read(back);
    Assert.That(back, Is.All.Zero);
  }

  [TestCase(_RealRow, 8, 75, 2)]
  [TestCase(_OtherRealRow, 43, 76, 1)]
  [Category("Unit")]
  public void ARealRowOfBlocks_IsUnpackedAndPackedAsItWas(string row, int left, int columns, int count) {
    var packed = Convert.FromHexString(row);
    byte[] chunk = [.. "dpcm"u8, .. _Numbers(packed.Length), .. packed, .. new byte[-packed.Length & 3]];
    var blocks = new Dictionary<int, ushort[]>();
    Sai2Blocks.Unpack(chunk, left, columns, 1, 4, (column, _, values) => {
      lock (blocks)
        blocks.Add(column, values.ToArray());
    });

    Assert.That(blocks, Has.Count.EqualTo(count));
    Assert.That(blocks.Values.SelectMany(static values => Enumerable.Range(0, 3072).Select(i => values[i] <= values[3072 + i % 1024])), Is.All.True, "colours are premultiplied");
    Assert.That(Sai2Blocks.Pack(left, columns, 1, 4, (column, _, values) => {
      if (!blocks.TryGetValue(column, out var known))
        return false;

      known.CopyTo(values);
      return true;
    }), Is.EqualTo(chunk));
  }

  [Test]
  [Category("Unit")]
  public void ADocument_TellsOfItsLayers() {
    var file = Sai2Reader.FromBytes(_Document(5, 4, false,
      ("layr", 7, _Record(7, "Ordner", "fold", "pass", clipped: 0x40)),
      ("layr", 8, _Record(8, "線画", "liwk", depth: 1, clipped: 1)),
      ("layr", 9, _Record(9, "Inner", "fold", depth: 1)),
      ("layr", 10, _Record(10, "Deep", opacity: 30, depth: 2, locks: 1, seen: 0x80, hasMask: true)),
      ("layr", 2, _Record(2, "Text", "text", "mult")),
      ("layr", 3, _Record(3, "", "what", "ever"))
    ));

    Assert.That(file.Layers.Select(static layer => layer.Name), Is.EqualTo(new[] { "Ordner", "Text", "" }));
    var folder = file.Layers[0];
    Assert.That(folder.Children.Select(static layer => layer.Name), Is.EqualTo(new[] { "線画", "Inner" }));
    var deep = folder.Children[1].Children.Single();
    Assert.Multiple(() => {
      Assert.That((folder.Kind, folder.BlendMode, folder.IsClipped, folder.IsVisible), Is.EqualTo((Sai2LayerKind.Folder, Sai2BlendMode.PassThrough, false, true)));
      Assert.That((folder.Children[0].Kind, folder.Children[0].IsClipped), Is.EqualTo((Sai2LayerKind.Linework, true)));
      Assert.That((deep.Id, deep.Opacity, deep.IsOpacityKept, deep.IsVisible, deep.HasMask), Is.EqualTo((10u, 30, true, false, true)));
      Assert.That((file.Layers[1].Kind, file.Layers[1].BlendMode), Is.EqualTo((Sai2LayerKind.Text, Sai2BlendMode.Multiply)));
      Assert.That((file.Layers[2].Kind, file.Layers[2].BlendMode), Is.EqualTo((Sai2LayerKind.Unknown, Sai2BlendMode.Unknown)));
      Assert.That(() => file.Draw(file.Layers[1]), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Text"));
      Assert.That(file.Draw(deep).PixelData, Is.All.Zero);
      Assert.That(() => Sai2File.ToRawImage(file), Throws.TypeOf<InvalidDataException>());
      Assert.That(file.HasClearCanvas, Is.False);
      Assert.That(file.Thumbnail, Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void ALayer_MayBeginOutsideOfTheCanvas() {
    var body = Sai2Blocks.Pack(-1, 3, 2, 4, static (column, row, values) => {
      if ((column, row) != (0, 1) && (column, row) != (2, 0))
        return false;

      // Half of a red that is not full, in blue, green, red and opacity.
      foreach (var (channel, value) in new[] { 0, 0, 4096, 8192 }.Select(static (value, channel) => (channel, value)))
        values.Slice(channel * Sai2Blocks.Pixels, Sai2Blocks.Pixels).Fill((ushort)value);
      return true;
    });
    var file = Sai2Reader.FromBytes(_Document(40, 40, true, ("layr", 4, _Record(4, "A", grid: (-1, -1, 3, 2))), ("lpix", 4, body)));
    var picture = file.Draw(file.Layers[0]);

    Assert.That(Enumerable.Range(0, 1600).Where(i => picture.PixelData[i * 4 + 3] != 0), Is.Empty);

    file = Sai2Reader.FromBytes(_Document(40, 40, true, ("layr", 4, _Record(4, "A", grid: (-1, 0, 3, 2))), ("lpix", 4, body)));
    picture = file.Draw(file.Layers[0]);
    Assert.That(Enumerable.Range(0, 1600).Where(i => picture.PixelData[i * 4 + 3] != 0), Is.EqualTo(Enumerable.Range(0, 1600).Where(static i => i % 40 >= 32 && i / 40 < 32)));
    Assert.That(picture.PixelData.AsSpan(32 * 4, 4).ToArray(), Is.EqualTo(new byte[] { 128, 0, 0, 128 }));
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyLayer_IsFourZeros() {
    var file = Sai2Reader.FromBytes(_Document(3, 3, true, ("layr", 4, _Record(4, "A")), ("lpix", 4, new byte[4])));

    Assert.That(file.Draw(file.Layers[0]).PixelData, Is.EqualTo(new byte[36]));
  }

  [TestCase(100, 100, false)]
  [TestCase(700, 300, true)]
  [Category("Unit")]
  public void TheSmallPicture_IsThereForLargeCanvasesOnly(int width, int height, bool isExpected) {
    var pixels = new byte[width * height * 4];
    for (var i = 0; i < pixels.Length; i += 4)
      (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = i / 4 % width < width / 2 ? ((byte)200, (byte)100, (byte)50, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0);
    var small = Sai2File.FromRawImage(new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels }).Thumbnail;

    Assert.That(small != null, Is.EqualTo(isExpected));
    if (small == null)
      return;

    var colours = small.ToRgba32();
    Assert.That((small.Width, small.Height), Is.EqualTo((350, 150)));
    Assert.That(colours[..4], Is.EqualTo(new byte[] { 200, 100, 50, 255 }).Within(2));
    Assert.That(colours[^4..], Is.EqualTo(new byte[] { 255, 255, 255, 255 }).Within(1));
  }

  [Test]
  [Category("Unit")]
  public void WhatIsNoDocument_IsRefused() {
    Assert.Multiple(() => {
      Assert.That(() => Sai2Reader.FromBytes(null!), Throws.ArgumentNullException);
      foreach (var other in new[] { [], "SAI-CANVAS-TYPE0"u8.ToArray(), new byte[200], [.. "SAI-CANVAS-TYPE0"u8, .. new byte[100]], [.. "\u0089PNG\r\n\u001a\n"u8, .. new byte[90]] }) {
        Assert.That(() => Sai2Reader.FromBytes(other), Throws.TypeOf<InvalidDataException>());
        Assert.That(Sai2File.ReadImageInfo(other), Is.Null);
      }

      Assert.That(() => Sai2File.ToRawImage(Sai2Reader.FromBytes(_Document(11000, 11000, false, ("intg", 0, [.. "dpcm"u8, .. new byte[8000]])))), Throws.TypeOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void ADamagedDocument_IsReadOrRefused() {
    var pixels = new byte[600 * 40 * 4];
    var random = new Random(5);
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % 4 == 3 ? 255 - i / 4 % 3 : i / 4 % 600 < 300 ? 90 : random.Next(256));
    var data = Sai2Writer.ToBytes(Sai2File.FromRawImage(new() { Width = 600, Height = 40, Format = PixelFormat.Rgba32, PixelData = pixels }));
    for (var i = 0; i < 1500; ++i) {
      var broken = (byte[])data.Clone();
      if (i % 5 == 0)
        broken = broken[..random.Next(broken.Length)];
      else
        for (var changes = random.Next(1, 4); changes > 0; --changes)
          broken[i % 5 == 1 ? random.Next(300) : random.Next(broken.Length)] = (byte)random.Next(256);

      try {
        var file = Sai2Reader.FromBytes(broken);
        foreach (var draw in new Action[] { () => Sai2File.ToRawImage(file), () => file.Layers.Select(file.Draw).ToList(), () => _ = file.Thumbnail })
          try {
            draw();
          } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
            // That is what may happen.
          }
      } catch (InvalidDataException) {
        // And that.
      }
    }
  }

  /// <summary>Real documents, which nobody gave away and which are therefore not kept here; see the README beside the fixtures of SAI 1.</summary>
  [TestCase("Bright_Charsheet_1.sai2", 1.6)]
  [TestCase("Bright_herfece_1.sai2", 0.7)]
  [TestCase("Bright_NewCanvas1tyryu6u6u_1.sai2", 1.3)]
  [Category("Integration")]
  public void RealDocuments_ArePackedAsTheyWere(string name, double difference) {
    var path = Path.Combine(Environment.GetEnvironmentVariable("SAI_SAMPLES") ?? string.Empty, name);
    if (!File.Exists(path))
      Assert.Ignore("SAI_SAMPLES does not name the folder of the samples.");

    var container = new Sai2Container(File.ReadAllBytes(path));
    var file = Sai2Reader.FromFile(new(path));
    var picture = Sai2File.ToRawImage(file).PixelData;
    Assert.That(Sai2Integrated.Pack(picture, file.Width, file.Height, 3).AsSpan().SequenceEqual(container.Read("intg").Single().Data.Span), Is.True);

    var layers = file.Layers.Where(static layer => layer is { Kind: Sai2LayerKind.Raster, Columns: > 0 }).ToArray();
    Assert.That(layers, Is.Not.Empty);
    foreach (var layer in layers) {
      var blocks = new ushort[layer.Columns * layer.Rows][];
      Sai2Blocks.Unpack(layer.Body, layer.Left, layer.Columns, layer.Rows, 4, (column, row, values) => blocks[row * layer.Columns + column] = values.ToArray());
      var packed = Sai2Blocks.Pack(layer.Left, layer.Columns, layer.Rows, 4, (column, row, values) => {
        if (blocks[row * layer.Columns + column] is not { } known)
          return false;

        known.CopyTo(values);
        return true;
      });
      Assert.That(packed.AsSpan().SequenceEqual(layer.Body.Span), Is.True, layer.Id.ToString());
    }

    var (small, own) = (file.Thumbnail!.ToRgba32(), Sai2Thumbnail.Read(Sai2Thumbnail.Write(picture, file.Width, file.Height))!.ToRgba32());
    Assert.That(small.Zip(own, static (a, b) => Math.Abs(a - b)).Average(), Is.LessThan(difference));
  }
}
