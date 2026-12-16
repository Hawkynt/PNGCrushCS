using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Frwu;

/// <summary>
/// FRWU (Forward Uncompressed), <c>FRWU</c>: the two-field UYVY packet the decoder reads, checked
/// against packets laid out by hand where the answer is known without an oracle, and against the
/// refusals a malformed packet deserves by name.
/// </summary>
/// <remarks>
/// Nothing here is built by the encoder beside it: a decoder and an encoder written from the same
/// reading of a format agree with each other whether or not that reading is right, so every packet
/// below is laid out from the format's own description — the <c>FRW1</c> marker, the two field
/// headers, the even rows in the first field and the odd rows in the second — and the picture that
/// must come out of it is worked out by hand alongside. What a hand-built packet cannot prove — that
/// the layout matches what the world writes — is proved in the sample tests over the FATE
/// <c>frwu.avi</c> and in the oracle tests over ffmpeg's own decoder.
/// </remarks>
[TestFixture]
public sealed class FrwuVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void FrwuHasADecoderOfItsOwn() {
    var stream = _Stream(64, 48);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<FrwuVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void AcceptsNamesTheCodecAndNothingElse() {
    Assert.Multiple(() => {
      Assert.That(FrwuVideoDecoder.Accepts(_Stream(8, 8)), Is.True);
      Assert.That(FrwuVideoDecoder.Accepts(_StreamOf("frwu", 8, 8)), Is.True, "the tag is matched without regard to case");
      Assert.That(FrwuVideoDecoder.Accepts(_AudioStream(8, 8)), Is.False, "a sound stream is not a picture");
      Assert.That(FrwuVideoDecoder.Accepts(_StreamOf("UYVY", 8, 8)), Is.False, "another packed 4:2:2 codec is not FRWU");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheFirstFieldLandsOnTheEvenRowsAndTheSecondOnTheOdd() {
    // A 4x3 picture — an odd height, so the top field carries two rows and the bottom one. Each row
    // is given its own luma and chroma so the picture that comes back says which field each of its
    // rows came from: row 0 and row 2 from the first field, row 1 from the second. A decoder that
    // swapped the fields would put the bottom field's row on top and leave a row of noughts below.
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    var field0 = Concat(_UyvyRow(4, y: 10, cb: 20, cr: 30), _UyvyRow(4, y: 70, cb: 80, cr: 90));
    var field1 = _UyvyRow(4, y: 40, cb: 50, cr: 60);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(field0, field1)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(4));
      Assert.That(frame.Height, Is.EqualTo(3));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      // Y, then Cb, then Cr, tightly packed: rows 10, 40, 70 in luma; 20, 50, 80 in Cb; 30, 60, 90 in Cr.
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
        10, 10, 10, 10,  40, 40, 40, 40,  70, 70, 70, 70,
        20, 20,          50, 50,          80, 80,
        30, 30,          60, 60,          90, 90,
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnEvenHeightSplitsTheRowsEvenlyBetweenTheTwoFields() {
    // 4x4: two rows to each field. The first field takes rows 0 and 2, the second rows 1 and 3.
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 4));
    var field0 = Concat(_UyvyRow(4, y: 10, cb: 0, cr: 0), _UyvyRow(4, y: 30, cb: 0, cr: 0));
    var field1 = Concat(_UyvyRow(4, y: 20, cb: 0, cr: 0), _UyvyRow(4, y: 40, cb: 0, cr: 0));

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(field0, field1)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData!.AsSpan(0, 16).ToArray(), Is.EqualTo(new byte[] {
        10, 10, 10, 10,  20, 20, 20, 20,  30, 30, 30, 30,  40, 40, 40, 40,
      }), "the luma rows interleave back into 10, 20, 30, 40");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFieldWiderThanItsRowsSkipsThePadding() {
    // The first field states four bytes more than its two rows hold. The decoder copies the rows it
    // needs and steps over the rest with the stated size, so the picture is the same one the
    // unpadded packet gives.
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    var rows = Concat(_UyvyRow(4, y: 10, cb: 20, cr: 30), _UyvyRow(4, y: 70, cb: 80, cr: 90));
    var field0 = Concat(rows, new byte[4]);
    var field1 = _UyvyRow(4, y: 40, cb: 50, cr: 60);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(field0, field1)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData!.AsSpan(0, 12).ToArray(), Is.EqualTo(new byte[] {
        10, 10, 10, 10,  40, 40, 40, 40,  70, 70, 70, 70,
      }), "the padded field decodes to the same luma rows");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfHDSizeDecodes() {
    // 1920x1080 is a size this codec is written at in the wild, and the row arithmetic here is
    // 32-bit all the way down, so the large frame is checked rather than assumed.
    const int width = 1920;
    const int height = 1080;
    var decoder = FrwuVideoDecoder.Create(_Stream(width, height));

    var field0 = new byte[width * 2 * ((height + 1) / 2)];
    var field1 = new byte[width * 2 * (height / 2)];
    for (var i = 0; i < field0.Length; ++i)
      field0[i] = (byte)(i & 0xFF);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(field0, field1)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    });
  }

  // ============================================================================================
  // The refusals, by name
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void AnOddWidthIsRefusedAtCreateByName() {
    // Two pixels to a macropixel leaves no half of one, which PackedYuv422Packing turns down for
    // every packed 4:2:2 codec here — the UYVY decoder included — before a packet is ever read.
    Assert.Throws<NotSupportedException>(() => FrwuVideoDecoder.Create(_StreamOf("FRWU", 33, 17)));
    Assert.Throws<NotSupportedException>(() => FrwuVideoDecoder.Create(_StreamOf("FRWU", 1, 1)));
  }

  [Test]
  [Category("Unit")]
  public void APacketShorterThanOneWholePictureIsRefused() {
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, new byte[20]), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("at least 44"));
  }

  [Test]
  [Category("Unit")]
  public void APacketThatDoesNotOpenWithTheMarkerIsRefused() {
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    // The first field is laid out at two rows' worth so the packet clears the 44-byte floor and
    // reaches the marker check rather than stopping at the size check.
    var packet = _Packet(Concat(_UyvyRow(4, 10, 20, 30), new byte[8]), _UyvyRow(4, 10, 20, 30));
    packet[0] = (byte)'X';

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, packet), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("'FRW1' marker"));
  }

  [Test]
  [Category("Unit")]
  public void AFieldSmallerThanItsRowsIsRefused() {
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    var packet = _Packet(Concat(_UyvyRow(4, 10, 20, 30), new byte[8]), _UyvyRow(4, 10, 20, 30));
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), 4); // first field claims four bytes, its two rows need sixteen

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, packet), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("fewer than the 16"));
  }

  [Test]
  [Category("Unit")]
  public void AFieldLargerThanThePacketCarriesIsRefused() {
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    var packet = _Packet(Concat(_UyvyRow(4, 10, 20, 30), new byte[8]), _UyvyRow(4, 10, 20, 30));
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), 400_000);

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, packet), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("400000"));
  }

  [Test]
  [Category("Unit")]
  public void APacketThatRunsOutOfFieldHeadersIsRefused() {
    // Big enough to clear the floor, and the first field's stated size eats past the room left for
    // the second field's header: the decoder must stop at the header rather than read past the end.
    var decoder = FrwuVideoDecoder.Create(_Stream(4, 3));
    var packet = new byte[46];
    "FRW1"u8.CopyTo(packet.AsSpan(0, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), 30); // first field: 30 bytes, leaving four before the end

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, packet), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("runs out before field 1"));
  }

  // ============================================================================================

  private static byte[] _UyvyRow(int width, byte y, byte cb, byte cr) {
    var row = new byte[width * 2];
    for (var macropixel = 0; macropixel < width / 2; ++macropixel) {
      row[macropixel * 4 + 0] = cb;
      row[macropixel * 4 + 1] = y;
      row[macropixel * 4 + 2] = cr;
      row[macropixel * 4 + 3] = y;
    }

    return row;
  }

  private static byte[] _Packet(byte[] field0, byte[] field1) {
    var data = new byte[4 + 8 + field0.Length + 8 + field1.Length];
    "FRW1"u8.CopyTo(data.AsSpan(0, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 0);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), (uint)field0.Length);
    field0.CopyTo(data, 12);
    var second = 12 + field0.Length;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second, 4), 0x8000_0000u);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(second + 4, 4), (uint)field1.Length);
    field1.CopyTo(data, second + 8);
    return data;
  }

  private static byte[] Concat(byte[] first, byte[] second) {
    var joined = new byte[first.Length + second.Length];
    first.CopyTo(joined, 0);
    second.CopyTo(joined, first.Length);
    return joined;
  }

  private static MediaStreamInfo _Stream(int width, int height) => _StreamOf("FRWU", width, height);

  private static MediaStreamInfo _StreamOf(string codec, int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(codec),
    Handler = CodecTag.FromCharacters(codec),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static MediaStreamInfo _AudioStream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Audio,
    Codec = CodecTag.FromCharacters("FRWU"),
    Handler = CodecTag.FromCharacters("FRWU"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };
}