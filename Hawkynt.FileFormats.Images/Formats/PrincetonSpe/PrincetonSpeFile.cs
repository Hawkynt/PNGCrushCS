using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Samples;
using FileFormat.Core;

namespace FileFormat.PrincetonSpe;

/// <summary>A region of interest of every frame: its pixels, then what is kept with it, <paramref name="Stride"/> bytes in all.</summary>
public sealed record PrincetonSpeRegion(int Width, int Height, int Stride);

/// <summary>A Princeton Instruments / Teledyne SPE file of WinView, WinSpec or LightField: frames of regions of measurements.</summary>
/// <remarks>
/// Laid out after the SPE 3.0 File Format Specification (Issue 4) and its Appendix A for SPE 2.x; see <c>SPEC.md</c>.
/// Every region of every frame is a page, frame after frame. The numbers are counts, not brightnesses: whole numbers from
/// 0 to 255 or 65535 are shown as they are, anything else spread over sixteen bits between the lowest and highest number
/// of the whole file. <see cref="Data"/> always holds the numbers themselves, with whatever metadata follows each frame.
/// </remarks>
public sealed class PrincetonSpeFile
  : IImageFormatReader<PrincetonSpeFile>, IImageToRawImage<PrincetonSpeFile>, IImageFromRawImage<PrincetonSpeFile>,
    IImageFormatWriter<PrincetonSpeFile>, IImageInfoReader<PrincetonSpeFile>, IMultiImageFileFormat<PrincetonSpeFile> {

  /// <summary>What the text entries a picture of an SPE file carries start with.</summary>
  internal const string KeywordPrefix = "SPE.";

  private MeasuredSamples.Scale? _scale;

  static string IImageFormatMetadata<PrincetonSpeFile>.PrimaryExtension => ".spe";
  static string[] IImageFormatMetadata<PrincetonSpeFile>.FileExtensions => [".spe"];
  static PrincetonSpeFile IImageFormatReader<PrincetonSpeFile>.FromSpan(ReadOnlySpan<byte> data) => PrincetonSpeReader.FromSpan(data);
  static byte[] IImageFormatWriter<PrincetonSpeFile>.ToBytes(PrincetonSpeFile file) => PrincetonSpeWriter.ToBytes(file);

  /// <summary>Whether these bytes open an SPE file: the header has no signature, but its legacy fields or its footer give it away.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => PrincetonSpeReader.LooksLikeSpe(header) ? true : null;

  /// <summary>The header version, <c>file_header_ver</c>: 3 and above have an XML footer.</summary>
  public float Version { get; init; } = 3f;

  /// <summary>What the numbers are.</summary>
  public PrincetonSpeDataType DataType { get; init; } = PrincetonSpeDataType.UInt16;

  /// <summary>The regions of interest of every frame, in their order; SPE 2.x has one.</summary>
  public IReadOnlyList<PrincetonSpeRegion> Regions { get; init; } = [];

  /// <summary>How many frames there are.</summary>
  public int Frames { get; init; } = 1;

  /// <summary>Bytes from the start of one frame to the next: its regions and the metadata after them.</summary>
  public int FrameStride { get; init; }

  /// <summary>The frames as the file has them, little-endian, metadata included: <see cref="Frames"/> times <see cref="FrameStride"/> bytes.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The 4100-byte header the file came with; <c>null</c> for a new file.</summary>
  public byte[]? Header { get; init; }

  /// <summary>The XML footer of SPE 3.0, as the file has it; empty for SPE 2.x and for a new file.</summary>
  public byte[] Footer { get; init; } = [];

  /// <summary>Bytes after the last whole frame that belong to none: up to the footer, or to the end of an SPE 2.x file.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>Width of the first region, the frame of SPE 2.x.</summary>
  public int Width => this.Regions.Count > 0 ? this.Regions[0].Width : 0;

  /// <summary>Height of the first region.</summary>
  public int Height => this.Regions.Count > 0 ? this.Regions[0].Height : 0;

  /// <summary>Whether there is an XML footer to write.</summary>
  public bool HasFooter => this.Version >= 3f;

  /// <summary>The XML footer as text.</summary>
  public string FooterXml => System.Text.Encoding.UTF8.GetString(this.Footer);

  /// <summary>The date and local time of the experiment in the header, as WinSpec writes them ("27Dec2026", "120000").</summary>
  public (string Date, string LocalTime) Experiment => this.Header is { } h
    ? (PrincetonSpeHeader.Text(h, PrincetonSpeHeader.Date, PrincetonSpeHeader.DateLength), PrincetonSpeHeader.Text(h, PrincetonSpeHeader.TimeLocal, PrincetonSpeHeader.TimeLength))
    : ("", "");

  /// <summary>The five comment lines of the header.</summary>
  public IReadOnlyList<string> Comments => this.Header is { } h
    ? Enumerable.Range(0, PrincetonSpeHeader.CommentCount).Select(i => PrincetonSpeHeader.Text(h, PrincetonSpeHeader.Comments + i * PrincetonSpeHeader.CommentLength, PrincetonSpeHeader.CommentLength)).ToArray()
    : [];

  internal MeasuredSampleType SampleType => PrincetonSpeDataTypes.SampleType(this.DataType);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!PrincetonSpeReader.TryReadLayout(header, out var type, out var regions, out var frames))
      return null;

    return new ImageInfo(regions[0].Width, regions[0].Height, type == PrincetonSpeDataType.Byte ? 8 : 16, "Grayscale", "None", checked(frames * regions.Count));
  }

  /// <summary>How many regions there are in all frames together.</summary>
  public static int ImageCount(PrincetonSpeFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return checked(file.Frames * file.Regions.Count);
  }

  /// <summary>Draws the first region of the first frame.</summary>
  public static RawImage ToRawImage(PrincetonSpeFile file) => ToRawImage(file, 0);

  /// <summary>Draws a region of a frame, the regions of the first frame first.</summary>
  public static RawImage ToRawImage(PrincetonSpeFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var region = file.Regions[index % file.Regions.Count];
    file._scale ??= MeasuredSamples.Measure(file._Planes().ToArray(), file.SampleType, false);
    return MeasuredSamples.Picture(file._Plane(index / file.Regions.Count, index % file.Regions.Count), region.Width, region.Height,
      file.SampleType, false, file._scale, KeywordPrefix);
  }

  /// <summary>The pixels of a region of a frame.</summary>
  private ReadOnlySpan<byte> _Plane(int frame, int region) {
    var at = (long)frame * this.FrameStride;
    for (var r = 0; r < region; ++r)
      at += this.Regions[r].Stride;

    var r0 = this.Regions[region];
    return this.Data.AsSpan(checked((int)at), checked(r0.Width * r0.Height * PrincetonSpeDataTypes.SizeOf(this.DataType)));
  }

  private IEnumerable<byte[]> _Planes() {
    for (var f = 0; f < this.Frames; ++f)
      for (var r = 0; r < this.Regions.Count; ++r)
        yield return this._Plane(f, r).ToArray();
  }

  /// <summary>Makes a file of one frame from a picture's grey samples.</summary>
  /// <remarks>
  /// Pictures become 16-bit counts, an 8-bit one widened to the same brightness, since SPE 3.0 has no bytes; floating-point
  /// pictures become 32-bit floats; both SPE 3.0 with the fields SPE 2.x readers need. A picture that came from an SPE file
  /// gets its numbers and type back from what it carries, which may make it SPE 2.x.
  /// </remarks>
  public static PrincetonSpeFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var carriesType = image.Metadata?.TextEntries?.Any(static e => e.Keyword.Equals(KeywordPrefix + "DataType", StringComparison.OrdinalIgnoreCase)) ?? false;
    if (!carriesType && !image.IsFloatingPoint && RawPixelFormats.Get(image.Format).ComponentBitDepth <= 8)
      image = image.EnsureFormat(PixelFormat.Gray16);

    var (sampleType, data) = MeasuredSamples.FromPicture(image, KeywordPrefix, static t => PrincetonSpeDataTypes.Of(t) != null,
      MeasuredSampleType.UInt16, MeasuredSampleType.UInt16, MeasuredSampleType.Float32, false);
    var type = PrincetonSpeDataTypes.Of(sampleType)!.Value;
    return new() {
      Version = PrincetonSpeDataTypes.IsVersion3(type) ? 3f : 2.5f,
      DataType = type,
      Regions = [new(image.Width, image.Height, data.Length)],
      FrameStride = data.Length,
      Data = data,
    };
  }

  /// <summary>Checks that the model can be written as it stands.</summary>
  internal void Validate() {
    if (!PrincetonSpeDataTypes.IsKnown(this.DataType))
      throw new InvalidDataException($"Datatype {(short)this.DataType} is not an SPE datatype.");
    if (this.Regions.Count == 0)
      throw new InvalidDataException("An SPE file needs at least one region.");
    if (this.Frames < 1)
      throw new InvalidDataException($"An SPE file needs at least one frame, not {this.Frames}.");
    if (!float.IsFinite(this.Version) || this.Version < 0)
      throw new InvalidDataException($"{this.Version} is not an SPE version.");

    var item = PrincetonSpeDataTypes.SizeOf(this.DataType);
    long strides = 0;
    foreach (var region in this.Regions) {
      if (region.Width < 1 || region.Height < 1)
        throw new InvalidDataException($"A region needs at least one column and row, not {region.Width} x {region.Height}.");
      if (region.Stride < (long)region.Width * region.Height * item)
        throw new InvalidDataException($"A region of {region.Width} x {region.Height} takes more than its stride of {region.Stride} bytes.");
      strides += region.Stride;
    }

    if (strides > this.FrameStride)
      throw new InvalidDataException($"The regions take {strides} bytes, more than the frame stride of {this.FrameStride}.");
    if (this.Data.Length != (long)this.Frames * this.FrameStride)
      throw new InvalidDataException($"{this.Frames} frames of {this.FrameStride} bytes take {(long)this.Frames * this.FrameStride} bytes, not {this.Data.Length}.");
    if (this.Header is { Length: not PrincetonSpeHeader.Size })
      throw new InvalidDataException($"An SPE header has {PrincetonSpeHeader.Size} bytes, not {this.Header.Length}.");

    if (this.HasFooter) {
      if (!PrincetonSpeDataTypes.IsVersion3(this.DataType))
        throw new InvalidDataException($"SPE 3.0 has no datatype {this.DataType}; write it as SPE 2.x.");
      return;
    }

    if (this.Regions.Count != 1 || this.Regions[0].Stride != this.FrameStride || this.FrameStride != this.Width * this.Height * item)
      throw new InvalidDataException("SPE 2.x has one region per frame and nothing after it; write it as SPE 3.0.");
    if (this.Width > ushort.MaxValue || this.Height > ushort.MaxValue)
      throw new InvalidDataException($"SPE 2.x frames are at most 65535 pixels wide and high, not {this.Width} x {this.Height}.");
  }
}
