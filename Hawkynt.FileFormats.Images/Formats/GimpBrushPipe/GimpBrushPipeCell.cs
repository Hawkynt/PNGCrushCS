using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.GimpBrushPipe;

/// <summary>One brush of a pipe.</summary>
public sealed record GimpBrushPipeCell {

  /// <summary>The largest width and height GIMP takes.</summary>
  public const int MaximumSize = 10000;

  /// <summary>The spacing of a brush of version 1, which states none.</summary>
  public const int VersionOneSpacing = 25;

  /// <summary>Width in pixels.</summary>
  public required int Width { get; init; }

  /// <summary>Height in pixels.</summary>
  public required int Height { get; init; }

  /// <summary>How the samples are kept.</summary>
  public GimpBrushPipeCellKind Kind { get; init; }

  /// <summary>The version of the brush's header: 1, 2, or CinePaint's 3.</summary>
  public int Version { get; init; } = 2;

  /// <summary>The distance between dabs in percent of the brush's width.</summary>
  public int Spacing { get; init; } = GimpBrushPipeFile.DefaultSpacing;

  /// <summary>The brush's name, or null where its header has no room for one.</summary>
  public string? Name { get; init; }

  /// <summary>The samples as stored, row by row from the top: the mask, or colours and mask.</summary>
  public required byte[] PixelData { get; init; }

  /// <summary>The colours of <see cref="GimpBrushPipeCellKind.MaskAndPattern"/>, three bytes a pixel.</summary>
  public byte[]? PatternData { get; init; }

  /// <summary>The name of the pattern that has the colours.</summary>
  public string? PatternName { get; init; }

  /// <summary>How many bytes the mask, or colours and mask, take a pixel.</summary>
  public int BytesPerPixel => BytesPerPixelOf(this.Kind);

  internal static int BytesPerPixelOf(GimpBrushPipeCellKind kind) => kind switch {
    GimpBrushPipeCellKind.Color => 4,
    GimpBrushPipeCellKind.FloatMask => 2,
    _ => 1,
  };

  /// <summary>
  /// The brush as GIMP opens it: a mask as black paint on white paper, colours with the mask as their opacity.
  /// </summary>
  internal RawImage Draw(ImageMetadata metadata) => new() {
    Width = this.Width,
    Height = this.Height,
    Format = this.Kind is GimpBrushPipeCellKind.Mask or GimpBrushPipeCellKind.FloatMask ? PixelFormat.Gray8 : PixelFormat.Rgba32,
    PixelData = this.Kind switch {
      GimpBrushPipeCellKind.Mask => Invert(this.PixelData),
      GimpBrushPipeCellKind.FloatMask => Invert(_FromFloats(this.PixelData)),
      GimpBrushPipeCellKind.MaskAndPattern => _Merge(this.PixelData, this.PatternData ?? []),
      _ => this.PixelData[..],
    },
    Metadata = metadata,
  };

  /// <summary>Turns paint into darkness and back.</summary>
  internal static byte[] Invert(ReadOnlySpan<byte> samples) {
    var result = new byte[samples.Length];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (byte)~samples[i];

    return result;
  }

  private static byte[] _FromFloats(ReadOnlySpan<byte> samples) {
    var result = new byte[samples.Length / 2];
    for (var i = 0; i < result.Length; ++i) {
      var value = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadUInt16BigEndian(samples[(i * 2)..]) << 16);

      // Beyond 0 to 1 GIMP's conversion is undefined, so that is cut off; not-a-number is no paint.
      result[i] = float.IsNaN(value) ? (byte)0 : (byte)Math.Clamp(value * 255f + 0.5f, 0f, 255f);
    }

    return result;
  }

  private static byte[] _Merge(ReadOnlySpan<byte> mask, ReadOnlySpan<byte> colors) {
    var result = new byte[mask.Length * 4];
    for (var i = 0; i < mask.Length; ++i) {
      colors.Slice(i * 3, 3).CopyTo(result.AsSpan(i * 4));
      result[i * 4 + 3] = mask[i];
    }

    return result;
  }
}
