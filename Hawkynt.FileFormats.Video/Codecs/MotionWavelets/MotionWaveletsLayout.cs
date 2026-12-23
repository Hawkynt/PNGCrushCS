using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.MotionWavelets;

/// <summary>How the coded pictures of a stream map onto the lines of the output picture.</summary>
internal enum MotionWaveletsFieldMode {

  /// <summary>One picture of the full height per packet.</summary>
  Progressive,

  /// <summary>One field per packet, shown on the odd lines (counted from zero at the top).</summary>
  SingleField,

  /// <summary>Both fields per packet, the second introduced by an AB header.</summary>
  TwoFields,
}

/// <summary>The stream configuration and the band geometry derived from it, shared by the decoder and the writer.</summary>
/// <remarks>See SPEC.md, "Configuration" and "Geometry", for the fields and the limits enforced here.</remarks>
internal sealed class MotionWaveletsLayout {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MWV1");

  /// <summary>Size of the configuration block the codec appends to the bitmap header.</summary>
  internal const int ConfigurationSize = 64;

  /// <summary>Largest side read; the vendor's encoder writes at most 2048.</summary>
  internal const int MaximumSide = 4096;

  internal const int FlagInterlaced = 0x2;
  internal const int FlagOneField = 0x4;
  internal const int FlagInterpolate = 0x10;
  internal const int FlagBothFields = 0x40;
  internal const int FlagGray = 0x100;

  internal readonly record struct Size(int Width, int Height);

  /// <summary>
  /// One coded band: its plane, its rectangle in that plane, its detail level (0 for the coarsest, rising
  /// towards the finest, and 0 for the low band too) and whether it is the low band.
  /// </summary>
  internal readonly record struct Band(int Plane, int X, int Y, int Width, int Height, int Detail, bool IsLowBand);

  /// <summary>A plane's size, its number of transform levels and the size at each level (index 0 = full size).</summary>
  internal sealed record PlaneLayout(int Width, int Height, int Levels, Size[] Sizes);

  internal int Version { get; }
  internal int Width { get; }
  internal int Height { get; }
  internal int Flags { get; }
  internal int Levels { get; }
  internal bool IsGray => (this.Flags & FlagGray) != 0;
  internal MotionWaveletsFieldMode FieldMode { get; }
  internal bool Interpolates => this.FieldMode == MotionWaveletsFieldMode.SingleField && (this.Flags & FlagInterpolate) != 0;

  /// <summary>Height of one coded picture: the full height, or one field's.</summary>
  internal int CodedHeight { get; }

  internal PlaneLayout[] Planes { get; }
  internal Band[] Bands { get; }

  internal static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  internal static MotionWaveletsLayout Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream does not identify MWV1 video.");

    var extra = stream.CodecPrivateData.Span;
    // AVI supplies the complete BITMAPINFOHEADER before the codec's own configuration block.
    if (extra.Length >= 40 + ConfigurationSize && BinaryPrimitives.ReadUInt32LittleEndian(extra) >= 40
      && BinaryPrimitives.ReadUInt32LittleEndian(extra) <= (uint)extra.Length
      && extra.Slice(16, 4).SequenceEqual("MWV1"u8))
      extra = extra[40..];

    var layout = Parse(extra);
    if (stream.Width != 0 && stream.Width != layout.Width || stream.Height != 0 && Math.Abs(stream.Height) != layout.Height)
      throw new InvalidDataException(
        $"The MWV1 configuration states {layout.Width}x{layout.Height}, the stream {stream.Width}x{stream.Height}.");
    return layout;
  }

  /// <summary>Reads and checks the 64-byte configuration block.</summary>
  internal static MotionWaveletsLayout Parse(ReadOnlySpan<byte> extra) {
    if (extra.Length < ConfigurationSize || _U32(extra) != (uint)extra.Length)
      throw new InvalidDataException("The MWV1 configuration is truncated or its length disagrees with the data.");
    if (_U32(extra[4..]) != 7)
      throw new NotSupportedException($"MWV1 configuration marker {_U32(extra[4..])} is not implemented; every known stream has 7.");

    var version = _U32(extra[8..]);
    if (version > 6)
      throw new InvalidDataException($"MWV1 version {version} does not exist; the vendor decoder refuses anything above 6.");
    if (version < 3)
      throw new NotSupportedException(
        $"MWV1 version {version} is not implemented: versions 1 and 2 use another band header and D2 chunks, and no stream to verify them exists.");

    var width = _U32(extra[12..]);
    var height = _U32(extra[16..]);
    if (width == 0 || height == 0 || width > MaximumSide || height > MaximumSide)
      throw new NotSupportedException($"An MWV1 picture of {width}x{height} is outside the 1 to {MaximumSide} pixels read here.");

    var flags = (int)_U32(extra[48..]);
    var mode = (flags & FlagInterlaced) == 0 ? MotionWaveletsFieldMode.Progressive
      : (flags & FlagOneField) != 0 ? MotionWaveletsFieldMode.SingleField
      : (flags & FlagBothFields) != 0 && version > 3 ? MotionWaveletsFieldMode.TwoFields
      : MotionWaveletsFieldMode.Progressive;

    var vertical = BinaryPrimitives.ReadUInt16BigEndian(extra[52..]);
    var horizontal = BinaryPrimitives.ReadUInt16BigEndian(extra[54..]);
    if (vertical != horizontal)
      throw new NotSupportedException(
        $"MWV1 asymmetric transform depths ({vertical} and {horizontal}) are not implemented; their extra one-dimensional levels are unverified.");
    if (vertical is 0 or > 4)
      throw new NotSupportedException(
        $"An MWV1 transform depth of {vertical} is not implemented; only 1 to 4 levels, the range the vendor encoder writes, are verified.");

    return new((int)version, (int)width, (int)height, flags, vertical, mode);
  }

  /// <summary>Builds the configuration block for a progressive colour stream.</summary>
  internal static byte[] Configuration(int width, int height, int levels) {
    var extra = new byte[ConfigurationSize];
    BinaryPrimitives.WriteUInt32BigEndian(extra, ConfigurationSize);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(4), 7);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(8), 6);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(12), (uint)width);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(16), (uint)height);
    BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(20), 1);
    BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(22), 24);
    BinaryPrimitives.WriteUInt32BigEndian(extra.AsSpan(28), (uint)(width * height * 3));
    BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(52), (ushort)levels);
    BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(54), (ushort)levels);
    for (var i = 56; i < ConfigurationSize; i += 2)
      BinaryPrimitives.WriteUInt16BigEndian(extra.AsSpan(i), (ushort)(levels - 1));
    return extra;
  }

  private MotionWaveletsLayout(int version, int width, int height, int flags, int levels, MotionWaveletsFieldMode mode) {
    this.Version = version;
    this.Width = width;
    this.Height = height;
    this.Flags = flags;
    this.Levels = levels;
    this.FieldMode = mode;
    this.CodedHeight = mode switch {
      MotionWaveletsFieldMode.SingleField => (height + 1) / 2,
      MotionWaveletsFieldMode.TwoFields => height / 2,
      _ => height,
    };

    // The vendor's colour converter works on groups of eight pixels and pairs of lines and writes
    // past the row for anything else, so only those sizes have a defined picture.
    if (width % 8 != 0 || this.CodedHeight % 2 != 0 || mode == MotionWaveletsFieldMode.TwoFields && height % 2 != 0)
      throw new NotSupportedException(
        $"An MWV1 picture of {width}x{height} ({mode}) is not implemented: the vendor decoder only produces a defined picture "
        + "when the width is a multiple of 8 and every coded picture has an even number of lines.");

    var planes = new List<PlaneLayout> { _Plane(width, this.CodedHeight, levels, "luma") };
    if (!this.IsGray) {
      var chroma = _Plane(width / 2, this.CodedHeight / 2, levels - 1, "chroma");
      planes.Add(chroma);
      planes.Add(chroma);
    }
    this.Planes = planes.ToArray();
    this.Bands = _BandsOf(this.Planes);
  }

  /// <summary>Level sizes of one plane, refusing geometry the vendor decoder faults on.</summary>
  private static PlaneLayout _Plane(int width, int height, int levels, string name) {
    var sizes = new Size[levels + 1];
    sizes[0] = new(width, height);
    for (var level = 1; level <= levels; ++level)
      sizes[level] = new((sizes[level - 1].Width + 1) / 2, (sizes[level - 1].Height + 1) / 2);

    if (levels > 0) {
      var coarsest = sizes[levels - 1];
      var low = sizes[levels];
      // Its column synthesis runs away on a level eight or fewer samples wide, and it faults while
      // clearing bands narrower than six coefficients (SPEC.md, "Geometry").
      if (coarsest.Width <= 8 || low.Width < 6 || coarsest.Width - low.Width < 6 || coarsest.Height < 2)
        throw new NotSupportedException(
          $"MWV1 {name} of {width}x{height} with {levels} level(s) is not implemented: the vendor decoder faults on a "
          + "coarsest level eight or fewer samples wide or on bands narrower than six.");
    }
    return new(width, height, levels, sizes);
  }

  /// <summary>The bands in stream order: every low band, then per detail level the HL, LH, HH bands of each plane.</summary>
  private static Band[] _BandsOf(PlaneLayout[] planes) {
    var bands = new List<Band>();
    for (var plane = 0; plane < planes.Length; ++plane) {
      var low = planes[plane].Sizes[^1];
      bands.Add(new(plane, 0, 0, low.Width, low.Height, 0, true));
    }

    var deepest = 0;
    foreach (var plane in planes)
      deepest = Math.Max(deepest, plane.Levels);
    for (var detail = 0; detail < deepest; ++detail)
      for (var orientation = 1; orientation <= 3; ++orientation)
        for (var plane = 0; plane < planes.Length; ++plane) {
          var level = planes[plane].Levels - 1 - detail;
          if (level < 0)
            continue;
          var full = planes[plane].Sizes[level];
          var low = planes[plane].Sizes[level + 1];
          var x = (orientation & 1) != 0 ? low.Width : 0;
          var y = (orientation & 2) != 0 ? low.Height : 0;
          bands.Add(new(plane, x, y, x == 0 ? low.Width : full.Width - low.Width,
            y == 0 ? low.Height : full.Height - low.Height, detail, false));
        }
    return bands.ToArray();
  }

  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);
}
