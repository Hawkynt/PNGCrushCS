using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using FileFormat.Codecs;
using FileFormat.Codecs.Jpeg2000;
using FileFormat.Core;
using FileFormat.Jpeg2000;
using FileFormat.Mj2;
using FileFormat.Mxf;

namespace FileFormat.Imf;

/// <summary>Writes the image track file of ST 2067-21: progressive JPEG 2000 pictures in an IMF profile, frame-wrapped (ST 422).</summary>
/// <remarks>
/// Pictures whose codestreams all name an IMF or a broadcast contribution profile are stored as they are. Others are
/// decoded and coded again without loss in the reversible IMF profile of their size (T.800 Table A.52). Opacity has no
/// place in the application: a fourth component that is opaque everywhere is left out, any other is refused.
/// </remarks>
internal static class ImfPicture {

  internal const string APPLICATION_2E = "http://www.smpte-ra.org/ns/2067-21/2021";

  private const int _MAXIMUM_LEVEL = 11;

  /// <summary>ST 422: JPEG 2000, progressive, one picture in a KLV triplet.</summary>
  private static readonly byte[] _ProgressiveContainer = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x0D, 0x0D, 0x01, 0x03, 0x01, 0x02, 0x0C, 0x06, 0x00];

  /// <summary>T.800 Table A.53: million samples a second up to which each mainlevel from 1 on goes.</summary>
  private static readonly int[] _LevelRates = [65, 130, 195, 260, 520, 1200, 2400, 4800, 9600, 19200, 38400];

  /// <summary>Last byte of the picture coding label for sublevel 0 of each mainlevel from 0 on; the sublevels follow it.</summary>
  private static readonly byte[] _LevelLabels = [0x01, 0x02, 0x04, 0x06, 0x08, 0x0B, 0x0F, 0x14, 0x1A, 0x21, 0x29, 0x32];

  /// <summary>What every codestream of the track agrees on.</summary>
  private sealed record Format(int Width, int Height, int Depth, bool IsLumaChroma, bool IsHalfChroma, bool IsFullRange, bool HasOpacity, ImfColour Colour) {
    internal int SamplesPerPixel => this.IsHalfChroma ? 2 : 3;
  }

  /// <summary>Writes the pictures and says whether they make the composition one of Application 2E.</summary>
  internal static (byte[] File, bool IsApplication2E) Write(MediaStreamInfo stream, IReadOnlyList<CodedPacket> packets, Rational rate, VideoMetadata metadata) {
    var samples = packets.Select(static p => Jpeg2000Sample.Parse(p.Data)).ToArray();
    var format = _FormatOf(stream, samples);
    var profile = _ReversibleProfile(format, rate);
    var codestreams = new byte[samples.Length][];
    // One descriptor states one profile, so pictures of several are coded again.
    var stated = _Rsiz(samples[0].Codestreams[0].Span);
    var isKept = !format.HasOpacity && _IsContributionProfile(stated) && samples.All(s => _Rsiz(s.Codestreams[0].Span) == stated);
    var headerOfFirst = samples[0].Codestreams[0][..(42 + 3 * 3)];
    try {
      Parallel.For(0, samples.Length, i => {
        var codestream = samples[i].Codestreams[0];
        if (samples[i].Codestreams.Count != 1)
          throw new NotSupportedException("IMF pictures are written progressive; field-coded JPEG 2000 is refused.");
        // From the image size on, SIZ has to say the same for every picture: there is one descriptor.
        if (codestream.Length < headerOfFirst.Length || !codestream.Span[8..headerOfFirst.Length].SequenceEqual(headerOfFirst.Span[8..]))
          throw new NotSupportedException($"Picture {i} of the IMF image track has another size, depth or sampling than the first.");

        codestreams[i] = isKept ? codestream.ToArray() : _Recode(codestream.Span, format, profile);
      });
    } catch (AggregateException e) {
      System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
    }

    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var codestream in codestreams)
      hash.AppendData(codestream);
    hash.AppendData(Encoding.UTF8.GetBytes($"{format} {rate} {metadata.Title} {metadata.CreationTime:O}"));
    var file = new MxfTrackFile(hash.GetHashAndReset(), metadata)
      .WritePictures(codestreams, rate, _ProgressiveContainer, f => _Describe(f, codestreams, format, rate));
    return (file, format.Colour.IsApplication2E(format.Width, format.Height, rate, format.IsLumaChroma, format.IsHalfChroma, format.Depth));
  }

  private static byte[] _Recode(ReadOnlySpan<byte> codestream, Format format, ushort profile) {
    var length = Jpeg2000VideoDecoder.CheckedLength(codestream, Math.Max((long)format.Width * format.Height, Jpeg2000VideoDecoder.MAXIMUM_UNSTATED_PIXELS));
    var planes = Jpeg2000Planes.FromCodestream(codestream[..length]);
    if (format.HasOpacity) {
      var opacity = planes.Planes[3];
      if (opacity.Samples.AsSpan().IndexOfAnyExcept((1 << opacity.Precision) - 1) >= 0)
        throw new NotSupportedException("IMF Application 2E pictures cannot be transparent, and one of these is; flatten it on a background first.");
      planes = planes with { Planes = planes.Planes[..3] };
    }

    // Table A.52 grants a fifth decomposition level from 2048 columns on, and a sixth from 4096; four do below.
    var levels = format.Width >= 4096 ? 6 : format.Width >= 2048 ? 5 : 4;
    return planes.ToCodestream(levels, colourTransform: !format.IsLumaChroma, profile);
  }

  private static ushort _Rsiz(ReadOnlySpan<byte> codestream) => BinaryPrimitives.ReadUInt16BigEndian(codestream[6..]);

  /// <summary>T.800 Table A.10: 0x01 is single-tile and 0x03 reversible broadcast contribution, 0x04 to 0x09 are the IMF profiles.</summary>
  private static bool _IsContributionProfile(ushort rsiz) => rsiz >> 8 is >= 1 and <= 9 && _CodingLabel(rsiz) != null;

  private static Format _FormatOf(MediaStreamInfo stream, Jpeg2000Sample[] samples) {
    if (samples[0].Codestreams.Count != 1)
      throw new NotSupportedException("IMF pictures are written progressive; field-coded JPEG 2000 is refused.");

    var siz = Mj2Writer.Siz.Read(samples[0].Codestreams[0].Span);
    var box = samples[0].Header ?? Mj2Container.SampleEntryBox(stream.CodecPrivateData.Span, "jp2h");
    var header = box == null ? null : Jpeg2000PictureHeader.Parse(box);
    var hasOpacity = siz.Depths.Length == 4 && (header?.AlphaChannel ?? 3) == 3;
    if (siz.Depths.Length != 3 && !hasOpacity)
      throw new NotSupportedException($"IMF Application 2E pictures have three components, RGB or YCbCr; {siz.Depths.Length} were supplied.");

    var data = samples[0].Codestreams[0].Span;
    int Vertical(int c, ReadOnlySpan<byte> bytes) => bytes[44 + 3 * c];
    var isHalfChroma = siz.HorizontalSubsampling is [1, 2, 2, ..];
    if (!isHalfChroma && siz.HorizontalSubsampling is not [1, 1, 1, ..] || Vertical(0, data) != 1 || Vertical(1, data) != 1 || Vertical(2, data) != 1)
      throw new NotSupportedException("IMF Application 2E pictures are sampled 4:4:4 or 4:2:2; convert the chroma first.");
    if (siz.Depths[0] is < 7 or > 15 || siz.Depths[1] != siz.Depths[0] || siz.Depths[2] != siz.Depths[0])
      throw new NotSupportedException("IMF pictures have 8 to 16 unsigned bits, the same in every component.");
    if (siz.Width < (isHalfChroma ? 4 : 2) || siz.Height < 2)
      throw new NotSupportedException($"A picture of {siz.Width}x{siz.Height} is too small for the one wavelet decomposition an IMF profile asks for.");

    var isLumaChroma = isHalfChroma || header?.IsLumaChroma == true;
    var stated = header?.ColorInfo;
    if (isLumaChroma && stated?.Range == RawColorRange.Full)
      throw new NotSupportedException("IMF Application 2E stores YCbCr in the limited range only; this picture is stated as full range. Convert it, or store RGB.");

    var colour = ImfColour.Of(stated, isLumaChroma, siz.Width, siz.Height)
      ?? throw new NotSupportedException($"IMF Application 2E has no colorimetry for {stated!.Primaries} primaries, {stated.Transfer} transfer and {stated.Matrix} matrix.");
    return new(siz.Width, siz.Height, siz.Depths[0] + 1, isLumaChroma, isHalfChroma, !isLumaChroma && stated?.Range != RawColorRange.Limited, hasOpacity, colour);
  }

  /// <summary>The Rsiz value of the reversible profile for a size and rate: 2k, 4k or 8k, the mainlevel, and sublevel 0 as Application 2E wants.</summary>
  private static ushort _ReversibleProfile(Format format, Rational rate) {
    var profile = format switch {
      { Width: <= 2048, Height: <= 1556 } => 7,
      { Width: <= 4096, Height: <= 3112 } => 8,
      { Width: <= 8192, Height: <= 6224 } => 9,
      _ => throw new NotSupportedException($"The IMF profiles of JPEG 2000 end at 8192x6224; the picture has {format.Width}x{format.Height}."),
    };
    var speed = (double)format.Width * format.Height * format.SamplesPerPixel * rate.Numerator / rate.Denominator / 1e6;
    var level = Array.FindIndex(_LevelRates, limit => speed <= limit) + 1;
    return level is > 0 and <= _MAXIMUM_LEVEL
      ? (ushort)(profile << 8 | level)
      : throw new NotSupportedException($"{speed:F0} million samples a second are more than the highest IMF mainlevel allows.");
  }

  /// <summary>Bytes 13 to 16 of the picture coding label for a profile, or null where the SMPTE register has none.</summary>
  private static byte[]? _CodingLabel(ushort rsiz) {
    var (profile, level, sublevel) = (rsiz >> 8, rsiz & 0x0F, rsiz >> 4 & 0x0F);
    if (profile is >= 1 and <= 3)
      return sublevel == 0 && (profile == 3 ? level is 6 or 7 : profile == 1 && level is >= 1 and <= 5) ? [0x03, 0x01, 0x01, (byte)(0x10 + level)] : null;
    if (profile is < 4 or > 9 || level > _MAXIMUM_LEVEL)
      return null;

    // Table A.53: mainlevels 1 to 3 go up to sublevel 1, and each one above that goes one further.
    var highest = level == 0 ? 0 : Math.Max(1, level - 2);
    return sublevel <= highest ? [0x03, 0x01, (byte)(profile - 2), (byte)(_LevelLabels[level] + sublevel)] : null;
  }

  // ------------------------------------------------------------------------------------------------
  // Descriptors
  // ------------------------------------------------------------------------------------------------

  private static byte[] _Describe(MxfTrackFile file, byte[][] codestreams, Format format, Rational rate) {
    var first = codestreams[0];
    var descriptor = file.NewDescriptor(format.IsLumaChroma ? MxfLabels.SetCdciDescriptor : MxfLabels.SetRgbaDescriptor, rate, codestreams.Length, _ProgressiveContainer, out var uid);
    descriptor.UInt8(0x320C, 0); // full frame
    descriptor.UInt32(0x3203, (uint)format.Width);
    descriptor.UInt32(0x3202, (uint)format.Height);
    // ST 377-1 G.2.12: the interface line a full frame starts at, then zero. ST 274 and ST 296 name it for their sizes.
    descriptor.Bytes(0x320D, [0, 0, 0, 2, 0, 0, 0, 4, 0, 0, 0, (byte)(format.Height switch { 1080 => 42, 720 => 26, _ => 1 }), 0, 0, 0, 0]);
    var divisor = (uint)System.Numerics.BigInteger.GreatestCommonDivisor(format.Width, format.Height);
    descriptor.Rational(0x320E, new(format.Width / divisor, format.Height / divisor));
    descriptor.Bytes(0x3210, format.Colour.TransferLabel);
    if (format.IsLumaChroma)
      descriptor.Bytes(0x321A, format.Colour.EquationsLabel);
    descriptor.Bytes(0x3219, format.Colour.PrimariesLabel);
    descriptor.Bytes(0x3201, [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x0D, 0x04, 0x01, 0x02, 0x02, .. _CodingLabel(_Rsiz(first))!]);

    var unit = 1u << format.Depth - 8;
    if (format.IsLumaChroma) {
      descriptor.UInt32(0x3301, (uint)format.Depth);
      descriptor.UInt32(0x3302, format.IsHalfChroma ? 2u : 1u);
      descriptor.UInt32(0x3308, 1);
      descriptor.UInt8(0x3303, 0); // co-sited
      descriptor.UInt32(0x3304, 16 * unit);
      descriptor.UInt32(0x3305, 235 * unit);
      descriptor.UInt32(0x3306, 224 * unit + 1);
    } else {
      descriptor.UInt32(0x3406, format.IsFullRange ? (1u << format.Depth) - 1 : 235 * unit);
      descriptor.UInt32(0x3407, format.IsFullRange ? 0 : 16 * unit);
      descriptor.UInt8(0x3405, 0); // left to right, top to bottom
      descriptor.Bytes(0x3401, _Layout(format));
    }

    var picture = file.NewSet(MxfLabels.SetJpeg2000SubDescriptor, out var pictureUid);
    descriptor.Batch(MxfWriter.SUB_DESCRIPTORS, [pictureUid]);

    var siz = first.AsSpan(6);
    picture.UInt16(MxfWriter.J2K_RSIZ, BinaryPrimitives.ReadUInt16BigEndian(siz));
    ReadOnlySpan<int> grid = [
      MxfWriter.J2K_XSIZ, MxfWriter.J2K_YSIZ, MxfWriter.J2K_XOSIZ, MxfWriter.J2K_YOSIZ,
      MxfWriter.J2K_XTSIZ, MxfWriter.J2K_YTSIZ, MxfWriter.J2K_XTOSIZ, MxfWriter.J2K_YTOSIZ,
    ];
    for (var i = 0; i < grid.Length; ++i)
      picture.UInt32(grid[i], BinaryPrimitives.ReadUInt32BigEndian(siz[(2 + 4 * i)..]));
    picture.UInt16(MxfWriter.J2K_CSIZ, 3);
    picture.Bytes(MxfWriter.J2K_COMPONENT_SIZING, [0, 0, 0, 3, 0, 0, 0, 3, .. siz.Slice(36, 9)]);
    picture.Bytes(MxfWriter.J2K_CODING_STYLE, _Segment(first, 0x52));
    picture.Bytes(MxfWriter.J2K_QUANTIZATION, _Segment(first, 0x5C));
    picture.Bytes(MxfWriter.J2K_LAYOUT, _Layout(format));
    return uid;
  }

  /// <summary>ST 377-1 G.2.40: a letter and a depth for each component, filled up to eight pairs.</summary>
  private static byte[] _Layout(Format format) {
    var layout = new byte[16];
    for (var c = 0; c < 3; ++c) {
      layout[2 * c] = (byte)(format.IsLumaChroma ? "YUV" : "RGB")[c];
      layout[2 * c + 1] = (byte)format.Depth;
    }

    return layout;
  }

  /// <summary>The parameters of a marker segment of the main header, without its length.</summary>
  private static byte[] _Segment(byte[] codestream, byte marker) {
    for (var at = 2; at + 4 <= codestream.Length && codestream[at] == 0xFF && codestream[at + 1] != 0x90;) {
      var length = BinaryPrimitives.ReadUInt16BigEndian(codestream.AsSpan(at + 2));
      if (codestream[at + 1] == marker && length > 2 && at + 2 + length <= codestream.Length)
        return codestream[(at + 4)..(at + 2 + length)];
      at += 2 + length;
    }

    throw new InvalidDataException($"The first JPEG 2000 codestream has no marker segment FF{marker:X2} in its main header.");
  }
}
