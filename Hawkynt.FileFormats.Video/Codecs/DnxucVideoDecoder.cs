using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes DNxUncompressed (<c>dnxuc</c>): Avid's uncompressed essence for the DNx workflows,
/// described as SMPTE RDD 50, in the eight component layouts this package reads.
/// </summary>
/// <remarks>
/// DNxUncompressed codes no prediction and no transform: a picture is its samples, boxed. Every
/// frame arrives as one <c>pack</c> box — a four-byte little-endian size, the tag <c>pack</c>, the
/// size of the inner <c>sinf</c> box, the picture's width and height, a four-byte component tag
/// naming the layout, an interlace flag, the size of everything left in the box, the tag
/// <c>sdat</c>, and then the rows. Because nothing is predicted, every packet decodes on its own
/// and nothing is ever kept between them; a decoder here is stateless by construction.
/// <para/>
/// <b>The eight layouts.</b> <c>rg08</c> is RGB at eight bits a sample, interleaved R-G-B and
/// copied out whole. <c>rg10</c> and <c>rg12</c> store every sample twice over: a row opens with
/// the top eight bits of each sample in RGB order, then a lower-bits plane holding the two (or
/// four) bits the upper plane did not take, packed least-significant-sample-first — sample
/// <c>s</c> lives in bits <c>2s</c> and <c>2s+1</c> of byte <c>s/4</c> (or in bits <c>4s'</c> and
/// the four above of byte <c>s/2</c>, <c>s'</c> being <c>s</c> halved) — and the picture is the
/// two recombined. <c>' rgh</c> and <c>' rgf</c> are RGB at half and full float, interleaved
/// little-endian and copied out whole, negatives, infinities and NaNs included. <c>y208</c> is
/// YUV 4:2:2 at eight bits, interleaved U-Y0-V-Y1 for every pair of pixels and de-interleaved
/// into planes here. <c>y210</c> and <c>y212</c> do the same at ten and twelve bits with the
/// upper-plane/lower-bits split of the RGB deep variants, the split plane following the
/// interleaved upper bytes in the same U-Y-V order the bytes are stored in.
/// <para/>
/// <b>Where the layout came from.</b> The SMPTE RDD 50 text is behind a paywall and was not
/// consulted. The box and every component arrangement here were read from the FATE suite's own
/// DNxUncompressed files — the format's encoded output, which is the ground truth any
/// implementation must agree with — and the reading was then checked against two outside
/// sources: FFmpeg's LGPL-2.1-or-later essence parser, which states the packet framing (the size
/// field in front of the <c>pack</c> tag), and the independent GPL-3.0-or-later decoder in
/// librempeg by Martin Schitter, whose author checked it against RDD 50; that decoder was run as
/// an oracle over every FATE sample and over synthetic pictures, and its row formulas, bit
/// positions and U-Y-V order are the ones implemented here. No code is carried across from
/// either — the rungs above supplied material, and the C# is this package's own.
/// <para/>
/// <b>What it refuses by name.</b> A packet shorter than the 37-byte header every <c>pack</c> box
/// opens with; a box whose size field claims more than the packet holds, whose tags are not
/// <c>pack</c>, <c>sinf</c> and <c>sdat</c> in order, whose picture size is not positive, whose
/// stated remaining size does not cover the pixels it carries, or whose pixels run out before the
/// picture they describe is done; a YUV 4:2:2 layout at an odd width, which the layout cannot
/// express; and a component tag this package does not read — <c>y410</c>/<c>y412</c> (4:4:4),
/// <c>rg16</c> (RGB at sixteen bits) and the grey/alpha-only <c>' y08</c>/<c>' a08</c>/<c>' y16</c>/<c>' a16</c>
/// exist in the wild and are named in the refusal rather than decoded as noise. A frame's
/// interlace flag is read and accepted; the picture decodes the same either way, because the rows
/// are the rows, and <see cref="RawImage"/> carries no interlace state to put it in.
/// </remarks>
public sealed class DnxucVideoDecoder : IVideoCodecDecoder<DnxucVideoDecoder> {

  /// <summary>The name this codec carries when a stream describes it by name rather than by code.</summary>
  /// <remarks>
  /// DNxUncompressed has no four-character code: FFmpeg spells it <c>dnxuc</c> as its codec name, and
  /// an MXF file identifies it by its RDD 50 essence container and coding labels, not by any tag. The
  /// MXF reader therefore resolves such a stream to <see cref="CodecTag.None"/> with the coding label's
  /// URN in <see cref="MediaStreamInfo.CodecId"/>, exactly as it does for the other label-only codecs
  /// this package reads. A stream that names the codec by text instead carries that name here.
  /// <para/>
  /// Because the registry tells code-less codecs apart by their <see cref="MediaStreamInfo.CodecId"/>
  /// and nothing else, <see cref="Accepts"/> matches a code-less video stream only when its CodecId is
  /// one of the names above — the marker, the RDD 50 URN, or the FATE URN — and never a bare
  /// <see cref="CodecTag.None"/>. A raw VFW stream, a v210x stream and an unknown Matroska codec all
  /// carry <see cref="CodecTag.None"/> too, and each belongs to the codec that claims it; whether a
  /// matched stream's essence is really a DNxUC pack box is for <see cref="TryDecode"/> to read off the
  /// frames, refusing a stream whose essence is not a DNxUC pack box by name rather than decoding it as
  /// noise.
  /// </remarks>
  internal const string CodecId = "dnxuc";

  /// <summary>The component tag of each layout this decoder reads, as the four bytes sit in the box.</summary>
  private static readonly uint _Rg08 = CodecTag.FromCharacters("rg08").Value;
  private static readonly uint _Rg10 = CodecTag.FromCharacters("rg10").Value;
  private static readonly uint _Rg12 = CodecTag.FromCharacters("rg12").Value;
  private static readonly uint _RgHalf = CodecTag.FromCharacters(" rgh").Value;
  private static readonly uint _RgFloat = CodecTag.FromCharacters(" rgf").Value;
  private static readonly uint _Y208 = CodecTag.FromCharacters("y208").Value;
  private static readonly uint _Y210 = CodecTag.FromCharacters("y210").Value;
  private static readonly uint _Y212 = CodecTag.FromCharacters("y212").Value;

  public static string CodecName => "DNxUncompressed (SMPTE RDD 50)";

  // The things a DNxUncompressed stream can be named by, since it carries no four-character code and
  // the registry tells code-less codecs apart by their CodecId alone:
  //
  //   - the marker below, which a stream that names the codec by text carries;
  //   - the codec's own registered name, which a stream built against the encoder carries;
  //   - the RDD 50 coding label's URN, which is what the MXF reader resolves a real RDD 50 DNxUC
  //     film to — the label FFmpeg's own MXF table maps to AV_CODEC_ID_DNXUC;
  //   - the URN of the label the FATE suite authors its DNxUC vectors under. That label is in no
  //     codec table — FFmpeg and librempeg both identify the FATE films by parsing the pack box
  //     rather than by it — so this package, which has no parser fallback in its registry, has to
  //     recognise the label to route the vectors at all. It is not the generic uncompressed-picture
  //     label, which is a different URN and stays with the raw decoder.
  //
  // A code-less video stream that names none of these — a raw VFW stream, a v210x stream, an
  // unknown Matroska codec — belongs to whichever codec does claim it, and is left alone here.
  private const string _MxfRdd50Urn = "urn:smpte:ul:060e2b34.0401010d.04010202.03070100";
  private const string _MxfFateUrn = "urn:smpte:ul:060e2b34.04010103.0e044101.01010000";

  /// <summary>Whether a code-less video stream is named as DNxUncompressed by any of its names.</summary>
  internal static bool IsDnxuc(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video || stream.Codec != CodecTag.None)
      return false;

    return string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase)
           || string.Equals(stream.CodecId, CodecName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(stream.CodecId, _MxfRdd50Urn, StringComparison.OrdinalIgnoreCase)
           || string.Equals(stream.CodecId, _MxfFateUrn, StringComparison.OrdinalIgnoreCase);
  }

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    // DNxUncompressed carries no four-character code, so a stream that names one is not it. What is
    // left is a code-less video stream that names the codec — by the text marker, or by one of the
    // two MXF labels it arrives under — and whether its essence is really a DNxUC pack box is for
    // TryDecode to read off the frames rather than for the container's description to promise.
    return IsDnxuc(stream);
  }

  /// <summary>
  /// Builds a decoder for one stream.
  /// </summary>
  /// <remarks>
  /// The stream's picture size is deliberately not taken here: a <c>pack</c> box states the width
  /// and height its own pixels are coded at, and that — not the container's description of the
  /// stream — is what the decoder works to, exactly as FFmpeg's decoder does with
  /// <c>ff_set_dimensions</c>. A stream that describes a picture and carries boxes disagreeing
  /// with it is decoded to what the boxes say, because the boxes are where the samples are.
  /// </remarks>
  public static DnxucVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new();
  }

  private DnxucVideoDecoder() { }

  /// <summary>Decodes one packet, which for this codec is one whole boxed frame.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < 37)
      throw new InvalidDataException(
        $"A DNxUncompressed packet is {data.Length} byte(s), too short to hold the 37-byte header every pack box opens with.");

    var statedSize = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (statedSize > (uint)data.Length)
      throw new InvalidDataException(
        $"A DNxUncompressed pack box states {statedSize} byte(s) but the packet holds {data.Length}.");
    if (statedSize < 37)
      throw new InvalidDataException(
        $"A DNxUncompressed pack box states {statedSize} byte(s), less than the 37-byte header every pack box opens with.");

    if (!data.Slice(4, 4).SequenceEqual("pack"u8))
      throw new InvalidDataException("A DNxUncompressed packet does not open with a 'pack' box tag.");

    if (!data.Slice(12, 4).SequenceEqual("sinf"u8))
      throw new InvalidDataException("A DNxUncompressed pack box holds no 'sinf' box where its picture description belongs.");

    var width = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(16, 4));
    var height = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4));
    if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
      throw new InvalidDataException(
        $"A DNxUncompressed sinf box states a picture of {width}x{height}, which has no pixels to decode.");

    var component = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24, 4));

    // The box states the size of everything from its own size field to the end of the essence:
    // the 'sdat' tag and the pixels. Less the four bytes of the size field itself, what is left
    // must be the tag and the pixels the packet actually holds — FFmpeg's decoder's own check.
    var statedRemainder = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(29, 4));
    if (statedRemainder - 4 > (uint)(data.Length - 33))
      throw new InvalidDataException(
        $"A DNxUncompressed box states {statedRemainder} byte(s) of essence where the packet holds {data.Length - 33}.");

    if (!data.Slice(33, 4).SequenceEqual("sdat"u8))
      throw new InvalidDataException("A DNxUncompressed sinf box is not followed by an 'sdat' box holding the pixels.");

    var essence = data.Slice(37);
    frame = component switch {
      var c when c == _Rg08 => _DecodePassThrough(essence, (int)width, (int)height, (long)width * 3, PixelFormat.Rgb24),
      var c when c == _Rg10 => _DecodeRgbDeep(essence, (int)width, (int)height, 10),
      var c when c == _Rg12 => _DecodeRgbDeep(essence, (int)width, (int)height, 12),
      var c when c == _RgHalf => _DecodePassThrough(essence, (int)width, (int)height, (long)width * 6, PixelFormat.RgbF16),
      var c when c == _RgFloat => _DecodePassThrough(essence, (int)width, (int)height, (long)width * 12, PixelFormat.RgbF32),
      var c when c == _Y208 => _DecodeYuvPassThrough(essence, (int)width, (int)height),
      var c when c == _Y210 => _DecodeYuvDeep(essence, (int)width, (int)height, 10),
      var c when c == _Y212 => _DecodeYuvDeep(essence, (int)width, (int)height, 12),
      _ => throw new NotSupportedException(
        $"DNxUncompressed component '{_Spell(component)}' is not implemented; this decoder reads the RGB layouts "
        + "rg08, rg10, rg12, ' rgh and ' rgf, and the YUV 4:2:2 layouts y208, y210 and y212. The 4:4:4 layouts "
        + "y410/y412, the sixteen-bit RGB layout rg16 and the grey-only layouts ' y08/' a08/' y16/' a16 exist in "
        + "the wild and are refused here rather than decoded as noise."),
    };
    return true;
  }

  // ============================================================================================
  // The layouts that are their own picture: rg08, ' rgh, ' rgf
  // ============================================================================================

  /// <summary>
  /// Copies the essence out whole for a layout whose rows are the picture: eight-bit RGB, half
  /// float RGB and full float RGB. A row is <paramref name="rowBytes"/> wide with no padding, so
  /// the whole picture is one run.
  /// </summary>
  private static RawImage _DecodePassThrough(ReadOnlySpan<byte> essence, int width, int height, long rowBytes, PixelFormat format) {
    var needed = rowBytes * height;
    if (essence.Length < needed)
      throw _Truncated(essence.Length, needed, width, height);

    var pixels = new byte[(int)needed];
    essence.Slice(0, (int)needed).CopyTo(pixels);
    return new() { Width = width, Height = height, Format = format, PixelData = pixels };
  }

  // ============================================================================================
  // The deep RGB layouts: rg10, rg12 — an upper plane and a lower-bits plane per row
  // ============================================================================================

  /// <summary>
  /// Recombines a ten- or twelve-bit RGB row. The row opens with the top bits of every sample in
  /// RGB order — one byte per sample, the eight most significant — and follows with the plane
  /// holding the bits the upper byte did not take, least-significant-sample-first: sample
  /// <c>s</c>'s two (or four) low bits sit in byte <c>s/4</c> (or <c>s/2</c>) at bit position
  /// <c>2s</c> (or <c>4s</c>). The picture comes out as Rgb30 at ten bits — the packed layout the
  /// package's other ten-bit RGB decoders hand out, the two spare bits set opaque as FFmpeg's own
  /// decoder leaves them — and as Rgb48 at twelve, every sample right-justified in its
  /// little-endian ushort, which is how the package stores deep RGB.
  /// </summary>
  private static RawImage _DecodeRgbDeep(ReadOnlySpan<byte> essence, int width, int height, int depth) {
    var upperBytes = (long)width * 3;
    var lowerBytes = depth == 10 ? (upperBytes + 3) / 4 : (upperBytes + 1) / 2;
    var rowBytes = upperBytes + lowerBytes;
    var needed = rowBytes * height;
    if (essence.Length < needed)
      throw _Truncated(essence.Length, needed, width, height);

    var bits = depth - 8;
    var pixels = depth == 10 ? new byte[checked(width * height * 4)] : new byte[checked(width * height * 6)];

    for (var row = 0; row < height; ++row) {
      var line = essence.Slice(row * (int)rowBytes, (int)rowBytes);
      var upper = line.Slice(0, (int)upperBytes);
      var lower = line.Slice((int)upperBytes, (int)lowerBytes);

      for (var x = 0; x < width; ++x) {
        var red = _Sample(upper, lower, x * 3, bits);
        var green = _Sample(upper, lower, x * 3 + 1, bits);
        var blue = _Sample(upper, lower, x * 3 + 2, bits);

        if (depth == 10) {
          // Rgb30's own layout: red in bits 0-9, green in 10-19, blue in 20-29, the two spare
          // bits set fully opaque, as the package's ten-bit RGB decoders set them.
          var packed = (uint)(red | (green << 10) | (blue << 20)) | 0xC000_0000u;
          BinaryPrimitives.WriteUInt32LittleEndian(pixels.AsSpan((row * width + x) * 4, 4), packed);
        } else {
          var at = (row * width + x) * 6;
          BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(at, 2), (ushort)red);
          BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(at + 2, 2), (ushort)green);
          BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(at + 4, 2), (ushort)blue);
        }
      }
    }

    return new() {
      Width = width,
      Height = height,
      Format = depth == 10 ? PixelFormat.Rgb30 : PixelFormat.Rgb48,
      PixelData = pixels,
    };
  }

  /// <summary>One sample of a deep row: the upper byte shifted up, the low bits taken from the
  /// lower plane least-significant-sample-first.</summary>
  private static int _Sample(ReadOnlySpan<byte> upper, ReadOnlySpan<byte> lower, int sample, int bits) {
    var value = upper[sample] << bits;
    if (bits == 2)
      value |= (lower[sample >> 2] >> ((sample & 3) * 2)) & 3;
    else
      value |= (lower[sample >> 1] >> ((sample & 1) * 4)) & 0xF;
    return value;
  }

  // ============================================================================================
  // The YUV 4:2:2 layouts: y208 passes through interleaved, y210/y212 recombine a deep split
  // ============================================================================================

  /// <summary>
  /// De-interleaves eight-bit YUV 4:2:2. The essence stores every pair of pixels as U, Y0, V, Y1
  /// — U first, which the checkerboard samples' own BT.601 values confirm — and the picture comes
  /// out in the package's planar form: Y, then U, then V, tightly packed.
  /// </summary>
  private static RawImage _DecodeYuvPassThrough(ReadOnlySpan<byte> essence, int width, int height) {
    if ((width & 1) != 0)
      throw _OddWidth(width);

    var rowBytes = (long)width * 2;
    var needed = rowBytes * height;
    if (essence.Length < needed)
      throw _Truncated(essence.Length, needed, width, height);

    var chromaWidth = width / 2;
    var pixels = new byte[checked(width * height + 2 * chromaWidth * height)];
    var uPlane = width * height;

    for (var row = 0; row < height; ++row) {
      var line = essence.Slice(row * (int)rowBytes, (int)rowBytes);
      var yRow = pixels.AsSpan(row * width, width);
      var uRow = pixels.AsSpan(uPlane + row * chromaWidth, chromaWidth);
      var vRow = pixels.AsSpan(uPlane + chromaWidth * height + row * chromaWidth, chromaWidth);

      for (var pair = 0; pair < chromaWidth; ++pair) {
        uRow[pair] = line[pair * 4];
        yRow[pair * 2] = line[pair * 4 + 1];
        vRow[pair] = line[pair * 4 + 2];
        yRow[pair * 2 + 1] = line[pair * 4 + 3];
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = pixels };
  }

  /// <summary>
  /// Recombines ten- or twelve-bit YUV 4:2:2. The split is the deep RGB layout's, over the
  /// interleaved U-Y-V sample order: the row opens with the upper bytes in U-Y0-V-Y1 order and
  /// follows with the lower-bits plane holding the two (or four) bits the upper bytes did not
  /// take, least-significant-sample-first in that same order. The picture comes out planar,
  /// every sample right-justified in its little-endian ushort — the package's form for deep YUV,
  /// and byte for byte what FFmpeg's YUV422P10LE/YUV422P12LE frames hold.
  /// </summary>
  private static RawImage _DecodeYuvDeep(ReadOnlySpan<byte> essence, int width, int height, int depth) {
    if ((width & 1) != 0)
      throw _OddWidth(width);

    var samples = (long)width * 2;
    var upperBytes = samples;
    var lowerBytes = depth == 10 ? (samples + 3) / 4 : samples / 2;
    var rowBytes = upperBytes + lowerBytes;
    var needed = rowBytes * height;
    if (essence.Length < needed)
      throw _Truncated(essence.Length, needed, width, height);

    var bits = depth - 8;
    var chromaWidth = width / 2;
    var yPlane = new byte[checked(width * height * 2)];
    var uPlane = new byte[checked(chromaWidth * height * 2)];
    var vPlane = new byte[checked(chromaWidth * height * 2)];

    for (var row = 0; row < height; ++row) {
      var line = essence.Slice(row * (int)rowBytes, (int)rowBytes);
      var upper = line.Slice(0, (int)upperBytes);
      var lower = line.Slice((int)upperBytes, (int)lowerBytes);
      var yRow = yPlane.AsSpan(row * width * 2, width * 2);
      var uRow = uPlane.AsSpan(row * chromaWidth * 2, chromaWidth * 2);
      var vRow = vPlane.AsSpan(row * chromaWidth * 2, chromaWidth * 2);

      for (var pair = 0; pair < chromaWidth; ++pair) {
        // The sample order in both planes is U, Y0, V, Y1 for every pair of pixels.
        var u = _Sample(upper, lower, pair * 4, bits);
        var y0 = _Sample(upper, lower, pair * 4 + 1, bits);
        var v = _Sample(upper, lower, pair * 4 + 2, bits);
        var y1 = _Sample(upper, lower, pair * 4 + 3, bits);

        BinaryPrimitives.WriteUInt16LittleEndian(uRow[(pair * 2)..], (ushort)u);
        BinaryPrimitives.WriteUInt16LittleEndian(yRow[(pair * 4)..], (ushort)y0);
        BinaryPrimitives.WriteUInt16LittleEndian(vRow[(pair * 2)..], (ushort)v);
        BinaryPrimitives.WriteUInt16LittleEndian(yRow[(pair * 4 + 2)..], (ushort)y1);
      }
    }

    var pixels = new byte[yPlane.Length + uPlane.Length + vPlane.Length];
    yPlane.CopyTo(pixels);
    uPlane.CopyTo(pixels.AsSpan(yPlane.Length));
    vPlane.CopyTo(pixels.AsSpan(yPlane.Length + uPlane.Length));

    return new() {
      Width = width,
      Height = height,
      Format = depth == 10 ? PixelFormat.Yuv422P10 : PixelFormat.Yuv422P12,
      PixelData = pixels,
    };
  }

  // ============================================================================================
  // Refusals, stated once
  // ============================================================================================

  private static InvalidDataException _Truncated(long held, long needed, int width, int height) => new(
    $"A DNxUncompressed frame holds {held} byte(s) of essence where its {width}x{height} picture at this layout "
    + $"needs {needed}.");

  private static InvalidDataException _OddWidth(int width) => new(
    $"A DNxUncompressed YUV 4:2:2 frame is {width} pixel(s) wide, and a 4:2:2 layout pairs pixels "
    + "horizontally: the width must be even.");

  /// <summary>A component tag in the form a person reads it, spaces and all.</summary>
  private static string _Spell(uint tag) {
    var chars = new string[4];
    for (var i = 0; i < 4; ++i) {
      var b = (byte)(tag >> (i * 8));
      chars[i] = b is >= 0x20 and <= 0x7E ? ((char)b).ToString() : $"\\x{b:x2}";
    }

    return string.Concat(chars);
  }
}