using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs.H263;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.RealVideo.Tests;

[TestFixture]
public sealed class RealVideo2DecoderTests {

  /// <summary>Bitstream version 2.1 (micro 3), no size table, short vectors: what FFmpeg's muxer writes.</summary>
  private static readonly byte[] _Version21 = [0, 0, 0, 8, 0x20, 0x10, 0x30, 0x01];

  /// <summary>Bitstream version 2.2 (micro 1), a three-entry size table, as RealProducer writes.</summary>
  private static readonly byte[] _Version22 = [0x01, 0x01, 0x98, 0x38, 0x20, 0x20, 0x10, 0x02, 0x20, 0x18];

  internal static MediaStreamInfo Stream(string code = "RV20", int width = 64, int height = 48, byte[]? privateData = null)
    => new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters(code),
      Width = width,
      Height = height,
      TimeBase = new(1, 1000),
      CodecPrivateData = privateData ?? _Version21,
    };

  [TestCase("RV20")]
  [TestCase("RVTR")]
  [TestCase("rv20")]
  [Category("Unit")]
  public void ItTakesTheCodesRealVideoTwoIsNamedBy(string code) {
    Assert.That(RealVideo2Decoder.Accepts(Stream(code)), Is.True);
    Assert.That(VideoFormatRegistry.CanDecode(Stream(code)), Is.True);
  }

  [TestCase("RV10")]
  [TestCase("RV30")]
  [TestCase("RV40")]
  [Category("Unit")]
  public void OtherGenerationsAreNotTaken(string code)
    => Assert.That(RealVideo2Decoder.Accepts(Stream(code)), Is.False);

  [Test]
  [Category("Unit")]
  public void ASoundStreamIsNotTaken()
    => Assert.That(RealVideo2Decoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("RV20") }), Is.False);

  [Test]
  [Category("Unit")]
  public void PrivateDataTooShortForTheVersion_IsRefused()
    => Assert.Throws<NotSupportedException>(() => RealVideo2Decoder.Create(Stream(privateData: [0, 0, 0, 8])));

  [Test]
  [Category("Unit")]
  public void AVersionOfAnotherGeneration_IsRefused()
    => Assert.Throws<NotSupportedException>(
      () => RealVideo2Decoder.Create(Stream(privateData: [0, 0, 0, 8, 0x30, 0x20, 0, 0x01])));

  [TestCase(0, 48)]
  [TestCase(64, 0)]
  [TestCase(-16, 48)]
  [TestCase(65535, 65535)]
  [TestCase(int.MaxValue, int.MaxValue)]
  [Category("Unit")]
  public void AnAbsurdSize_IsRefusedBeforeAnythingIsAllocated(int width, int height) {
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<NotSupportedException>(() => RealVideo2Decoder.Create(Stream(width: width, height: height)));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Unit")]
  public void TheSizeTableIsAccepted() {
    var decoder = RealVideo2Decoder.Create(Stream(width: 320, height: 240, privateData: _Version22));
    Assert.That(decoder, Is.Not.Null);
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketGivesNoPicture() {
    var decoder = RealVideo2Decoder.Create(Stream());
    Assert.That(decoder.TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void AFlatIntraPictureDecodesFlat() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, static (_, _, _) => 90);
    var decoder = RealVideo2Decoder.Create(stream);

    Assert.That(decoder.TryDecode(packets[0], out var picture), Is.True);
    var luma = picture.PixelData.AsSpan(0, 64 * 48).ToArray();
    Assert.Multiple(() => {
      Assert.That(picture.Width, Is.EqualTo(64));
      Assert.That(picture.Height, Is.EqualTo(48));
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(luma.Distinct().ToArray(), Is.EqualTo(new byte[] { 90 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void APredictedPictureWithoutAReference_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 2, RealVideo2EncoderTests.Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packets[1], out _));
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedPicture_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, RealVideo2EncoderTests.Moving);
    var whole = packets[0].Data.ToArray();
    for (var length = 1; length < whole.Length; length += Math.Max(1, whole.Length / 16)) {
      var decoder = RealVideo2Decoder.Create(stream);
      var cut = whole.AsMemory(0, length);
      Assert.Throws<InvalidDataException>(
        () => decoder.TryDecode(new CodedPacket(0, cut, FragmentOffsets: [0]), out _), $"cut at {length}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ForeignBytes_AreRefusedOrDecodeWithoutRunningAway() {
    var stream = Stream();
    var random = new Random(1125);
    for (var trial = 0; trial < 200; ++trial) {
      var bytes = new byte[random.Next(1, 400)];
      random.NextBytes(bytes);
      var decoder = RealVideo2Decoder.Create(stream);
      try {
        decoder.TryDecode(new CodedPacket(0, bytes, FragmentOffsets: [0]), out _);
      } catch (InvalidDataException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void ASliceTableThatPointsPastThePicture_IsRefused() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, RealVideo2EncoderTests.Moving);
    var decoder = RealVideo2Decoder.Create(stream);
    var broken = packets[0] with { FragmentOffsets = [0, packets[0].Data.Length + 10] };
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(broken, out _));
  }

  /// <summary>
  /// Given a picture of one slice that is a few bytes longer than a RealMedia packet, when the
  /// container cuts it wherever the packet is full, then it decodes as the uncut picture does.
  /// </summary>
  /// <remarks>
  /// RealNetworks' packetiser does this to pictures of 599, 600, 1000 and 1400 bytes. A macroblock may
  /// end at the very bit of the cut, so every cut is tried.
  /// </remarks>
  [Test]
  [Category("Unit")]
  public void ASliceTheContainerCutsAnywhere_DecodesAsTheWholeOne() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 2, RealVideo2EncoderTests.Moving);
    var whole = RealVideo2Decoder.Create(stream);
    Assert.That(whole.TryDecode(packets[0], out var intra), Is.True);
    Assert.That(whole.TryDecode(packets[1], out var predicted), Is.True);

    for (var picture = 0; picture < 2; ++picture)
      for (var cut = 1; cut < packets[picture].Data.Length; ++cut) {
        var decoder = RealVideo2Decoder.Create(stream);
        if (picture == 1)
          decoder.TryDecode(packets[0], out _);
        var pieces = packets[picture] with { FragmentOffsets = [0, cut] };
        Assert.That(decoder.TryDecode(pieces, out var decoded), Is.True, $"picture {picture} cut at {cut}");
        Assert.That(decoded.PixelData.AsSpan().SequenceEqual((picture == 0 ? intra : predicted).PixelData), Is.True,
          $"picture {picture} cut at {cut}");
      }
  }

  [Test]
  [Category("Unit")]
  public void ASliceCutIntoThreePieces_DecodesAsTheWholeOne() {
    var (stream, packets) = RealVideo2EncoderTests.Encode(64, 48, 1, RealVideo2EncoderTests.Moving);
    RealVideo2Decoder.Create(stream).TryDecode(packets[0], out var expected);
    var third = packets[0].Data.Length / 3;
    var pieces = packets[0] with { FragmentOffsets = [0, third, 2 * third] };
    Assert.That(RealVideo2Decoder.Create(stream).TryDecode(pieces, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(expected.PixelData));
  }

  /// <summary>
  /// Given a picture followed by a parity slice, as RealNetworks' servers send them against packet loss,
  /// when it is decoded, then it is the picture without the parity slice.
  /// </summary>
  [TestCase(64, 48)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void AParitySliceBehindThePicture_ChangesNothing(int width, int height) {
    var random = new Random(7);
    var noise = new byte[width * height];
    random.NextBytes(noise);
    var (stream, packets) = RealVideo2EncoderTests.Encode(width, height, 1, (x, y, _) => noise[y * width + x]);
    RealVideo2Decoder.Create(stream).TryDecode(packets[0], out var expected);

    var data = packets[0].Data.ToArray();
    var starts = packets[0].Fragments;
    var ends = starts.Skip(1).Append(data.Length).ToArray();
    var parity = new byte[starts.Select((start, i) => ends[i] - start).Max() + 1];
    for (var i = 0; i < starts.Count; ++i)
      for (var at = starts[i]; at < ends[i]; ++at)
        parity[at - starts[i]] ^= data[at];
    parity[0] = (byte)(data[0] | 0x20);
    parity[^1] = 0x01;

    var sent = packets[0] with { Data = data.Concat(parity).ToArray(), FragmentOffsets = [.. starts, data.Length] };
    Assert.That(RealVideo2Decoder.Create(stream).TryDecode(sent, out var decoded), Is.True);
    Assert.That(decoded.PixelData.AsSpan().SequenceEqual(expected.PixelData), Is.True);
  }

  /// <summary>A slice whose header is damaged is not the rest of the slice before it.</summary>
  [Test]
  [Category("Unit")]
  public void ASliceWithADamagedHeader_IsRefused() {
    var random = new Random(7);
    var noise = new byte[640 * 480];
    random.NextBytes(noise);
    var (stream, packets) = RealVideo2EncoderTests.Encode(640, 480, 1, (x, y, _) => noise[y * 640 + x]);
    var second = packets[0].FragmentOffsets![1];
    for (var bit = 0; bit < 16; ++bit) {
      var bytes = packets[0].Data.ToArray();
      bytes[second + (bit >> 3)] ^= (byte)(0x80 >> (bit & 7));
      if (bit is 1 or (> 2 and < 8))
        continue; // 0 and 1 both name an intra picture, and another quantiser is no damage a header shows
      Assert.Throws<InvalidDataException>(
        () => RealVideo2Decoder.Create(stream).TryDecode(packets[0] with { Data = bytes }, out _), $"bit {bit}");
    }
  }

  /// <summary>
  /// Given a stream with a size table, when a picture chooses another size, then the picture comes out
  /// at that size and the next one that chooses the stream's own goes back to it.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void APictureChoosesItsSizeFromTheTable() {
    var (stream, packets, expected) = SizeSwitchingFilm();
    var decoder = RealVideo2Decoder.Create(stream);
    for (var n = 0; n < packets.Length; ++n) {
      Assert.That(decoder.TryDecode(packets[n], out var picture), Is.True, $"picture {n}");
      Assert.That((picture.Width, picture.Height), Is.EqualTo((expected[n].Width, expected[n].Height)), $"picture {n}");
      Assert.That(picture.PixelData, Is.EqualTo(expected[n].PixelData), $"picture {n}");
    }
  }

  /// <summary>
  /// A film whose groups of pictures take the stream's own size, then sizes 2, 1 and 3 of its table,
  /// then its own again, with the pictures a decoder of each size alone makes of it.
  /// </summary>
  internal static (MediaStreamInfo Stream, CodedPacket[] Packets, RawImage[] Expected) SizeSwitchingFilm() {
    (int Width, int Height, int Choice)[] parts = [(176, 144, 0), (88, 72, 2), (128, 96, 1), (240, 180, 3), (176, 144, 0)];
    byte[] privateData = [0, 3, 0, 8, 0x20, 0x10, 0x30, 0x01, 128 / 4, 96 / 4, 88 / 4, 72 / 4, 240 / 4, 180 / 4];
    var packets = new System.Collections.Generic.List<CodedPacket>();
    var expected = new System.Collections.Generic.List<RawImage>();
    foreach (var (width, height, choice) in parts) {
      var (plain, coded) = RealVideo2EncoderTests.Encode(width, height, 3, RealVideo2EncoderTests.Moving);
      var alone = RealVideo2Decoder.Create(plain);
      foreach (var packet in coded) {
        Assert.That(alone.TryDecode(packet, out var picture), Is.True);
        expected.Add(picture);
        packets.Add(new(0, _WithSizeChoice(packet.Data.Span, choice), PresentationTimestamp: packets.Count * 100,
          DecodeTimestamp: packets.Count * 100, IsKeyFrame: packet.IsKeyFrame, FragmentOffsets: [0]));
      }
    }

    return (Stream(width: 176, height: 144, privateData: privateData), packets.ToArray(), expected.ToArray());
  }

  /// <summary>Puts a two-bit size choice behind the sixteen bits of type, quantiser and sequence number.</summary>
  private static byte[] _WithSizeChoice(ReadOnlySpan<byte> slice, int choice) {
    var result = new byte[slice.Length + 1];
    slice[..2].CopyTo(result);
    var carry = choice;
    for (var i = 2; i < slice.Length; ++i) {
      result[i] = (byte)((carry << 6) | (slice[i] >> 2));
      carry = slice[i] & 3;
    }

    result[^1] = (byte)(carry << 6);
    return result;
  }

  // ============================================================================================
  // Pictures built by hand: what this package's encoder does not write
  // ============================================================================================

  /// <summary>Bitstream version 2.2 with one further picture size, 16x16.</summary>
  private static readonly byte[] _Version22Sizes = [0, 1, 0, 8, 0x20, 0x20, 0x10, 0x02, 16 / 4, 16 / 4];

  private static H263BitWriter _Header(int kind, int sequence, int size, int firstMacroblock) {
    var writer = new H263BitWriter();
    writer.Write(kind, 2);
    writer.WriteBit(0);
    writer.Write(1, 5); // quantiser
    writer.WriteBit(1); // loop filter
    writer.Write(sequence, 13);
    writer.WriteBit(size);
    writer.Write(firstMacroblock, Rv20Tables.MacroblockAddressBits(4));
    writer.WriteBit(0); // rounding
    return writer;
  }

  /// <summary>An intra picture of this package's encoder under the header of version 2.2.</summary>
  private static CodedPacket _Intra(int width, int height, int sequence) {
    var random = new Random(3);
    var columns = new byte[width];
    random.NextBytes(columns);
    var (_, packets) = RealVideo2EncoderTests.Encode(width, height, 1, (x, y, _) => (byte)(columns[x] / 2 + 5 * y));
    var bytes = packets[0].Data.Span;
    var writer = new H263BitWriter();
    writer.Write(1, 2);
    writer.WriteBit(0);
    writer.Write(bytes[0] & 31, 5);
    writer.WriteBit(1);
    writer.Write(sequence, 13);
    writer.WriteBit(0);
    foreach (var b in bytes[2..])
      writer.Write(b, 8);
    return new(0, writer.ToArray(), IsKeyFrame: true, FragmentOffsets: [0]);
  }

  /// <summary>Writes an uncoded macroblock of four vectors, given as differences from their predictors.</summary>
  private static void _FourVectors(H263BitWriter writer, params (int X, int Y)[] differences) {
    void Symbol(Rv20Vlc table, int symbol) => writer.Write(table.Codes[symbol], table.CodeLengths[symbol]);
    void Component(int value) {
      Symbol(Rv20Tables.MotionVector, Math.Abs(value));
      if (value != 0)
        writer.WriteBit(value < 0 ? 1 : 0);
    }

    writer.WriteBit(0); // not skipped
    Symbol(Rv20Tables.InterMcbpc, 16);
    Symbol(Rv20Tables.Cbpy, 15);
    foreach (var (x, y) in differences) {
      Component(x);
      Component(y);
    }
  }

  private static CodedPacket _Packet(params H263BitWriter[] slices) {
    var bytes = slices.Select(static s => s.ToArray()).ToArray();
    var offsets = bytes.Select((_, i) => bytes.Take(i).Sum(static b => b.Length)).ToArray();
    return new(0, bytes.SelectMany(static b => b).ToArray(), FragmentOffsets: offsets);
  }

  /// <summary>
  /// Given a macroblock of four vectors and a second slice that begins right behind it, when a B picture
  /// copies its vectors in direct mode, then it copies the ones the macroblock was coded with.
  /// </summary>
  /// <remarks>
  /// FFmpeg n9.1 overwrites the vector of the lower right block with nought when it predicts the first
  /// macroblock of the second slice, and then takes the B picture's block from the wrong place.
  /// </remarks>
  [Test]
  [Category("Unit")]
  public void DirectModeTakesTheVectorsAMacroblockWasCodedWith() {
    var decoder = RealVideo2Decoder.Create(Stream(width: 32, height: 16, privateData: _Version22Sizes));
    var first = _Header(2, 30, 0, 0);
    _FourVectors(first, (0, 0), (0, 0), (0, 0), (4, 0)); // the lower right block comes from two samples on
    var second = _Header(2, 30, 0, 1);
    _FourVectors(second, (0, 0), (0, 0), (0, 0), (0, 0));
    var between = _Header(3, 20, 0, 0);
    between.Write(3, 2); // two macroblocks in direct mode without coefficients

    Assert.That(decoder.TryDecode(_Intra(32, 16, 10), out _), Is.False);
    Assert.That(decoder.TryDecode(_Packet(first, second), out var intra), Is.True);
    Assert.That(decoder.TryDecode(_Packet(between), out var picture), Is.True);

    for (var y = 10; y < 14; ++y)
      for (var x = 11; x < 14; ++x)
        Assert.That(picture.PixelData[y * 32 + x], Is.EqualTo(intra.PixelData[y * 32 + x + 1]), $"{x}, {y}");
  }

  /// <summary>
  /// Given the same pictures in a stream that states 32 rows and in one that states 20, when both are
  /// decoded, then the second is the first without its last rows.
  /// </summary>
  /// <remarks>
  /// All 32 rows are coded either way. FFmpeg n9.1 keeps the blocks of a macroblock of four vectors
  /// within the 20 stated ones, though not those of a macroblock of one.
  /// </remarks>
  [Test]
  [Category("Unit")]
  public void TheStatedHeightOnlyCropsThePicture() {
    RawImage Decode(int height) {
      var decoder = RealVideo2Decoder.Create(Stream(width: 32, height: height, privateData: _Version22Sizes));
      var predicted = _Header(2, 30, 0, 0);
      predicted.Write(3, 2); // two skipped macroblocks
      _FourVectors(predicted, (0, 14), (0, 0), (0, 0), (0, 0)); // from seven samples below
      predicted.WriteBit(1);
      decoder.TryDecode(_Intra(32, 32, 10), out _);
      decoder.TryDecode(_Packet(predicted), out _);
      return decoder.Flush().Single();
    }

    var whole = Decode(32);
    var cropped = Decode(20);
    Assert.Multiple(() => {
      Assert.That((cropped.Width, cropped.Height), Is.EqualTo((32, 20)));
      Assert.That(cropped.PixelData[..(32 * 20)], Is.EqualTo(whole.PixelData[..(32 * 20)]));
    });
  }

  [Test]
  [Category("Unit")]
  public void ABPictureOfAnotherSizeThanItsReferences_IsRefused() {
    var decoder = RealVideo2Decoder.Create(Stream(width: 32, height: 16, privateData: _Version22Sizes));
    var predicted = _Header(2, 30, 0, 0);
    predicted.Write(3, 2);
    var between = _Header(3, 20, 1, 0);
    between.WriteBit(1);

    decoder.TryDecode(_Intra(32, 16, 10), out _);
    decoder.TryDecode(_Packet(predicted), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet(between), out _));
  }
}
