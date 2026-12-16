using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Wnv1;

/// <summary>
/// WNV1 (Winnov Videum), <c>WNV1</c>: the decoder beside <see cref="Wnv1VideoEncoderTests"/>, checked
/// against packets laid out by hand where the answer is known without an oracle, and against the
/// refusals a malformed packet deserves by name.
/// </summary>
/// <remarks>
/// Nothing here is built by the encoder beside it: a decoder and an encoder written from the same
/// reading of a format agree with each other whether or not that reading is right, so every packet
/// below is laid out from the format's own description — the eight-byte header, the shift in the
/// third byte's high nibble, the fixed code table with its codes assigned in table order, the
/// macropixel order of luma, Cb, luma, Cr, the prediction chains running unbroken across the picture
/// — and the picture that must come out of it is worked out by hand alongside. What a hand-built
/// packet cannot prove — that the layout matches what the world writes — is proved in the sample
/// tests over the FATE <c>wnv1-codec.avi</c> and in the oracle tests over ffmpeg's own decoder.
/// </remarks>
[TestFixture]
public sealed class Wnv1VideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void Wnv1HasADecoderOfItsOwn() {
    var stream = _Stream(64, 48);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<Wnv1VideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void AcceptsNamesTheCodecAndNothingElse() {
    Assert.Multiple(() => {
      Assert.That(Wnv1VideoDecoder.Accepts(_Stream(8, 8)), Is.True);
      Assert.That(Wnv1VideoDecoder.Accepts(_StreamOf("wnv1", 8, 8)), Is.True, "the tag is matched without regard to case");
      Assert.That(Wnv1VideoDecoder.Accepts(_AudioStream(8, 8)), Is.False, "a sound stream is not a picture");
      Assert.That(Wnv1VideoDecoder.Accepts(_StreamOf("UYVY", 8, 8)), Is.False, "another 4:2:2 codec is not WNV1");
      Assert.That(Wnv1VideoDecoder.Accepts(_StreamOf("YUV8", 8, 8)), Is.False,
        "the issue's identity table lists YUV8 beside wnv1, but no source ties that tag to this codec — "
        + "FFmpeg's tag tables nor this repository's — and a tag without evidence is not accepted");
    });
  }

  [Test]
  [Category("Unit")]
  public void AHandWorkedPictureDecodesSampleForSample() {
    // A 4x2 picture at the FATE film's shift of two, carrying one of every code the table holds:
    // the escape twice, and each of the fifteen signed deltas once. The picture that comes back is
    // worked out by hand alongside — the escape's value behind its code, the deltas against the
    // running prediction, the wraps below nought and above two hundred and fifty-five landing where
    // an eight-bit store puts them. A decoder that mis-read the escape's payload, mis-ordered the
    // macropixel's four samples, or broke a prediction chain lands on different samples here.
    var decoder = Wnv1VideoDecoder.Create(_Stream(4, 2));
    var bitstream = _Bitstream(
      _Escape(37, 6),      // Y[0,0] = 37 << 2 = 148
      _Code("100"),        // U[0,0] = 0 + 4 = 4
      _Code("101"),        // Y[1,0] = 148 - 4 = 144, the second luma predicting from the first beside it
      _Code("0"),          // V[0,0] = 0
      _Code("1100"),       // Y[2,0] = 144 + 8 = 152
      _Code("1101"),       // U[1,0] = 4 - 8 = -4, wrapping to 252
      _Code("11100"),      // Y[3,0] = 152 + 12 = 164
      _Code("11101"),      // V[1,0] = 0 - 12 = -12, wrapping to 244
      _Code("111100"),     // Y[0,1] = 164 + 16 = 180, the luma chain running on across the row's end
      _Code("111101"),     // U[0,1] = 252 - 16 = 236
      _Code("1111100"),    // Y[1,1] = 180 + 20 = 200
      _Code("1111101"),    // V[0,1] = 244 - 20 = 224
      _Escape(63, 6),      // Y[2,1] = 63 << 2 = 252
      _Code("11111100"),   // U[1,1] = 236 + 24 = 260, wrapping to 4
      _Code("11111101"),   // Y[3,1] = 252 - 24 = 228
      _Code("111111100")); // V[1,1] = 224 + 28 = 252

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, bitstream)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(4));
      Assert.That(frame.Height, Is.EqualTo(2));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      // Y, then Cb, then Cr, tightly packed.
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
        148, 144, 152, 164,  180, 200, 252, 228,
        4, 252,  236, 4,
        0, 244,  224, 252,
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ATwoByTwoPictureCarriesTheTablesExtremes() {
    // Two pixels wide, two rows — a macropixel to a row — carrying the table's most negative
    // delta, the escape at the top of its grid, and a prediction chain running from one row into
    // the next.
    var decoder = Wnv1VideoDecoder.Create(_Stream(2, 2));
    var bitstream = _Bitstream(
      _Escape(63, 6),      // Y[0,0] = 252
      _Code("111111101"),  // U[0,0] = 0 - 28 = -28, wrapping to 228
      _Code("0"),          // Y[1,0] = 252
      _Code("111111100"),  // V[0,0] = 0 + 28 = 28
      _Code("11111101"),   // Y[2,0] = 252 - 24 = 228
      _Code("11111100"),   // U[1,0] = 228 + 24 = 252
      _Code("111101"),     // Y[3,0] = 228 - 16 = 212
      _Code("100"));       // V[1,0] = 28 + 4 = 32

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(2, 2, bitstream)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(2));
      Assert.That(frame.Height, Is.EqualTo(2));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
        252, 252, 228, 212,
        228, 252,
        28, 32,
      }));
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(0, 4)]   // eight minus the nibble, clamped to four
  [TestCase(4, 4)]   // eight minus the nibble, within the clamp
  [TestCase(5, 3)]
  [TestCase(6, 2)]   // the FATE film's own value, asked for directly
  [TestCase(7, 1)]
  [TestCase(15, 1)]  // eight minus the nibble, clamped up to one
  public void TheShiftComesFromTheHeaderNibble(int nibble, int shift) {
    // The third header byte's high nibble asks for the picture's shift, the way the reference derives
    // it: six asks for two, any other nibble for eight minus the nibble clamped to one through four.
    // A two-pixel-wide picture of one macropixel, every sample a delta of one grid step up from the
    // prediction and the escape landing on the grid's value, so the shift the decoder actually used
    // shows in every sample of the picture that comes back.
    var decoder = Wnv1VideoDecoder.Create(_Stream(2, 1));
    var grid = 1 << shift;
    var bitstream = _Bitstream(
      _Escape(1, 8 - shift), // Y[0,0] = 1 << shift
      _Code("100"),          // U[0,0] = 0 + grid
      _Code("0"),            // Y[1,0] = grid
      _Code("101"));         // V[0,0] = 0 - grid, wrapping below nought

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(2, 1, bitstream, (byte)(nibble << 4))), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
        (byte)grid, (byte)grid, (byte)grid, (byte)(256 - grid),
      }), $"nibble {nibble} decodes at a shift of {shift}");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheHeadersSizeRestatementIsInformationalAndIgnored() {
    // The little-endian width and height at bytes four through seven are the picture's own size
    // restated; the reference reads neither and neither does this decoder, which takes the geometry
    // from the stream description alone. A header restating a different size decodes to the picture
    // the stream describes.
    var decoder = Wnv1VideoDecoder.Create(_Stream(4, 2));
    var bitstream = _Bitstream(
      _Escape(37, 6), _Code("100"), _Code("101"), _Code("0"),
      _Code("1100"), _Code("1101"), _Code("11100"), _Code("11101"),
      _Code("111100"), _Code("111101"), _Code("1111100"), _Code("1111101"),
      _Escape(63, 6), _Code("11111100"), _Code("11111101"), _Code("111111100"));

    var packet = _Packet(4, 2, bitstream);
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), 999);
    BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), 888);

    Assert.That(decoder.TryDecode(new CodedPacket(0, packet), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(4));
      Assert.That(frame.Height, Is.EqualTo(2));
      Assert.That(frame.PixelData!.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 148, 144, 152, 164 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfHDSizeDecodes() {
    // 1920x1080 is the size this codec is written at in the wild, and the whole picture is walked
    // here: every sample a code of one grid step up, so the running prediction has to carry the
    // picture from the first sample to the last without a break, and the chroma planes have to
    // start where the luma ends.
    const int width = 1920;
    const int height = 1080;
    var decoder = Wnv1VideoDecoder.Create(_Stream(width, height));

    // "100" is three bits; the picture is 2 * 1920 * 1080 samples of it, least-significant-first.
    var bitstream = new byte[2 * width * height * 3 / 8];
    for (var i = 0; i < bitstream.Length; ++i)
      for (var k = 0; k < 8; ++k)
        if (((i * 8 + k) % 3) == 0)
          bitstream[i] |= (byte)(1 << k);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(width, height, bitstream)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData!.Length, Is.EqualTo(width * height * 2));
      // Every chain runs from nought one grid step at a time: luma 4, 8, 12, ... within the row,
      // the row's end wrapping the next row's first sample back round.
      Assert.That(frame.PixelData[0], Is.EqualTo(4), "Y[0,0]");
      Assert.That(frame.PixelData[1], Is.EqualTo(8), "Y[1,0], the second luma predicting from the first beside it");
      Assert.That(frame.PixelData[width], Is.EqualTo(4), "Y[0,1], the luma chain running on across the row's end");
      Assert.That(frame.PixelData[width * height], Is.EqualTo(4), "the Cb plane starts where the luma ends");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheDecoderHoldsNoStateBetweenPictures() {
    // The codec is intra-only: every prediction chain starts at nought with each picture. Decoding
    // one picture, another, and the first again hands back the first picture unchanged.
    var decoder = Wnv1VideoDecoder.Create(_Stream(4, 2));
    var a = _Bitstream(
      _Escape(37, 6), _Code("100"), _Code("101"), _Code("0"),
      _Code("1100"), _Code("1101"), _Code("11100"), _Code("11101"),
      _Code("111100"), _Code("111101"), _Code("1111100"), _Code("1111101"),
      _Escape(63, 6), _Code("11111100"), _Code("11111101"), _Code("111111100"));
    var b = _Bitstream(Enumerable.Repeat(_Code("0"), 16).ToArray());

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, a)), out var first), Is.True);
    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, b)), out var second), Is.True);
    Assert.That(decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, a)), out var third), Is.True);
    Assert.Multiple(() => {
      Assert.That(third.PixelData, Is.EqualTo(first.PixelData), "the first picture comes back unchanged after another");
      Assert.That(second.PixelData, Is.Not.EqualTo(first.PixelData), "the two pictures differ, so the check has teeth");
    });
  }

  // ============================================================================================
  // The refusals, by name
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void AnOddWidthIsRefusedAtCreateByName() {
    // Two pixels to a macropixel leaves no half of one. FFmpeg decodes such a picture but codes
    // nothing for its last luma column, leaving it to whatever the frame pool held — measured to
    // differ from frame to frame — so there is no defined picture to hand back, and the width is
    // refused by name before a packet is ever read.
    Assert.Throws<NotSupportedException>(() => Wnv1VideoDecoder.Create(_StreamOf("WNV1", 33, 17)));
    Assert.Throws<NotSupportedException>(() => Wnv1VideoDecoder.Create(_StreamOf("WNV1", 1, 1)));
  }

  [Test]
  [Category("Unit")]
  public void AStreamWithNoPixelsIsRefusedAtCreateByName() {
    Assert.Throws<InvalidDataException>(() => Wnv1VideoDecoder.Create(_StreamOf("WNV1", 0, 0)));
  }

  [Test]
  [Category("Unit")]
  public void ASoundStreamIsRefusedAtCreateByName() {
    Assert.Throws<NotSupportedException>(() => Wnv1VideoDecoder.Create(_AudioStream(8, 8)));
  }

  [Test]
  [Category("Unit")]
  public void APacketShorterThanTheFloorIsRefused() {
    // The floor is the eight header bytes and a byte and a bit for every eight macropixels — a
    // 160x120 picture, the FATE film's own geometry, needs 1208 bytes — the same floor the reference
    // checks against before it reads a single bit.
    var decoder = Wnv1VideoDecoder.Create(_Stream(160, 120));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, new byte[1207]), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("at least 1208"));
  }

  [Test]
  [Category("Unit")]
  public void APacketThatRunsOutOfBitsIsRefused() {
    // A 4x2 picture needs sixteen samples; this bitstream carries eight one-bit codes and then
    // nothing. The window the decoder peeks never runs out — it reads zeroes past the end, the way
    // the reference's reader does — but the code the ninth sample asks for is not there, and the
    // decoder refuses by name where the reference would paper over it with zeroes.
    var decoder = Wnv1VideoDecoder.Create(_Stream(4, 2));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, new byte[1])), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("runs out of bits"));
  }

  [Test]
  [Category("Unit")]
  public void AnEscapeWhosePayloadIsTruncatedIsRefused() {
    // Five one-bit codes, then the escape as the packet's last whole code, and only three of the
    // six bits of its value behind it — the packet ends inside the escape's payload. The decoder
    // refuses by name rather than reading past the end of the packet.
    var decoder = Wnv1VideoDecoder.Create(_Stream(4, 2));
    var bitstream = _Bitstream(
      Enumerable.Repeat(_Code("0"), 5).Concat([_Escape(1, 3)]).ToArray());
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Packet(4, 2, bitstream)), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("6-bit value behind an escape code"));
  }

  // ============================================================================================

  /// <summary>A one-symbol entry with no payload: a plain code.</summary>
  private static (string Code, int Payload, int PayloadBits) _Code(string code) => (code, 0, 0);

  /// <summary>A one-symbol entry carrying an escape's value: the all-ones code and the payload behind it.</summary>
  private static (string Code, int Payload, int PayloadBits) _Escape(int value, int payloadBits) => ("11111111", value, payloadBits);

  /// <summary>
  /// The picture's bitstream from the symbols the test means it to carry: each code's bits in the
  /// order they appear in the code, then — for an escape — the payload's bits least-significant-first,
  /// the way the reference reads them in, and the whole packed least-significant-first into bytes.
  /// </summary>
  private static byte[] _Bitstream(params (string Code, int Payload, int PayloadBits)[] symbols) {
    var bits = new List<byte>(symbols.Sum(static s => s.Code.Length + s.PayloadBits));
    foreach (var (code, payload, payloadBits) in symbols) {
      foreach (var c in code)
        bits.Add((byte)(c == '1' ? 1 : 0));
      for (var i = 0; i < payloadBits; ++i)
        bits.Add((byte)((payload >> i) & 1));
    }

    var data = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      if (bits[i] != 0)
        data[i >> 3] |= (byte)(1 << (i & 7));
    return data;
  }

  /// <summary>An eight-byte header — the shift in the third byte's high nibble, the picture's own
  /// size restated at bytes four through seven — and then the picture's bitstream.</summary>
  private static byte[] _Packet(int width, int height, byte[] bitstream, byte headerByte = 0x60) {
    var data = new byte[8 + bitstream.Length];
    data[2] = headerByte;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4, 2), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6, 2), (ushort)height);
    bitstream.CopyTo(data, 8);
    return data;
  }

  private static MediaStreamInfo _Stream(int width, int height) => _StreamOf("WNV1", width, height);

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
    Codec = CodecTag.FromCharacters("WNV1"),
    Handler = CodecTag.FromCharacters("WNV1"),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };
}