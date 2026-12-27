using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Hus;

/// <summary>In-memory representation of a Husqvarna Viking HUS embroidery file.</summary>
/// <remarks>
/// A 42-byte little-endian header, one 16-bit index into the 29-thread Husqvarna chart per colour,
/// then three separately compressed streams of attribute, X and Y bytes (see
/// <see cref="HusStitchStreams"/> and <see cref="HusCompression"/>). The design is held in the DST
/// stitch model, read the way pyembroidery reads it, and drawn and digitized the way DST is.
/// See <c>SPEC.md</c> beside this file.
/// </remarks>
[FormatDetectionPriority(180)]
[FormatMagicBytes([0x5D, 0xFC, 0xC8, 0x00])]
[FormatMimeType("application/x-hus")]
[VerifiedBy(ConformanceOracle.PyEmbroidery)]
public sealed class HusFile :
  IImageFormatReader<HusFile>, IImageToRawImage<HusFile>,
  IImageFromRawImage<HusFile>, IImageFormatWriter<HusFile>, IImageInfoReader<HusFile> {

  /// <summary>The four bytes every HUS starts with: 0x00C8FC5D, little-endian.</summary>
  public const uint Magic = 0x00C8FC5D;

  /// <summary>The header in front of the colour indices.</summary>
  public const int HeaderSize = 0x2A;

  static string IImageFormatMetadata<HusFile>.PrimaryExtension => ".hus";
  static string[] IImageFormatMetadata<HusFile>.FileExtensions => [".hus"];
  static HusFile IImageFormatReader<HusFile>.FromSpan(ReadOnlySpan<byte> data) => HusReader.FromSpan(data);

  /// <summary>The needle path, as pyembroidery reads it: Y pointing down, an end entry last.</summary>
  public IReadOnlyList<DstStitch> Stitches { get; init; } = [];

  /// <summary>One thread per colour block, from the Husqvarna chart.</summary>
  public IReadOnlyList<DstThread> Threads { get; init; } = [];

  /// <summary>The record count the header states; informational, the writer counts what it writes.</summary>
  public int StatedRecordCount { get; init; }

  /// <summary>The header's extents: right, up, left and down from the origin, Y pointing up.</summary>
  public (short PositiveX, short PositiveY, short NegativeX, short NegativeY) StatedExtents { get; init; }

  /// <summary>The eight bytes after the stream offsets, zero in every file seen; kept as read.</summary>
  public byte[] Reserved { get; init; } = new byte[8];

  /// <summary>The 16-bit field before the colour indices; kept as read.</summary>
  public ushort Unknown { get; init; }

  /// <summary>Reads the canvas size from the header's extents, which every writer seen keeps exact.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
      return null;

    var (width, height) = HusStitchStreams.FrameOf(
      BinaryPrimitives.ReadInt16LittleEndian(header[12..]), BinaryPrimitives.ReadInt16LittleEndian(header[14..]),
      BinaryPrimitives.ReadInt16LittleEndian(header[16..]), BinaryPrimitives.ReadInt16LittleEndian(header[18..]));
    return StitchPicture.Info(width, height);
  }

  public static RawImage ToRawImage(HusFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StitchPicture.ToRawImage(file.Stitches, file.Threads, "HUS");
  }

  /// <summary>Digitizes a picture as DST does, then names each thread by its nearest chart entry.</summary>
  public static HusFile FromRawImage(RawImage image) {
    var (stitches, threads) = StitchPicture.Digitize(image);
    var charted = new DstThread[threads.Count];
    for (var i = 0; i < threads.Count; ++i)
      charted[i] = HusThreadChart.Threads[StitchPicture.Nearest(threads[i].Color, HusThreadChart.Colors)];

    return new HusFile { Stitches = stitches, Threads = charted };
  }

  public static byte[] ToBytes(HusFile file) => HusWriter.ToBytes(file);
}
