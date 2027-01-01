using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Mp4;

namespace FileFormat.Mj2;

/// <summary>Motion JPEG 2000 (ISO/IEC 15444-3, ITU-T T.802): JPEG 2000 codestreams in an ISO base media file.</summary>
/// <remarks>
/// An MJ2 file is an ISO base media file that opens with the twelve-byte JPEG 2000 signature box
/// (<c>jP&#160;&#160;</c> holding <c>0D 0A 87 0A</c>) instead of a file type box, which follows it and names
/// <c>mjp2</c> — or <c>mj2s</c>, the simple profile — among its brands; the major brand alone is not enough,
/// since real files lead with <c>jpm&#160;</c>. Each sample of a video track is one JPEG 2000 codestream, or
/// two for field-coded material (the sample entry's <c>fiel</c> box says so), and the <c>mjp2</c> sample entry
/// carries a JP2 header box (<c>jp2h</c>: <c>ihdr</c>, <c>colr</c>, optionally <c>bpcc</c> and <c>pclr</c>)
/// describing the pictures.
/// <para/>
/// The box structure and sample tables are those of every ISO base media file, so they are read by the MP4
/// demuxer; this container adds the signature and brand check that tells an MJ2 film from a still JP2 image
/// and from an ordinary MP4, and reads the JP2 header of each track.
/// </remarks>
[FormatMagicBytes([0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A])]
[FormatMimeType("video/mj2", "video/x-mj2")]
public sealed class Mj2Container : IVideoContainerReader<Mj2Container> {

  /// <summary>The JPEG 2000 signature box: length 12, type <c>jP&#160;&#160;</c>, content <c>0D 0A 87 0A</c>.</summary>
  internal static ReadOnlySpan<byte> SignatureBox => [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

  /// <summary>The bytes of a visual sample entry (ISO/IEC 14496-12) before its boxes.</summary>
  private const int _VISUAL_SAMPLE_ENTRY_SIZE = 86;

  public required Mp4Container Movie { get; init; }
  public required string MajorBrand { get; init; }
  public required IReadOnlyList<string> CompatibleBrands { get; init; }

  /// <summary>Whether the file claims the simple profile (brand <c>mj2s</c>).</summary>
  public bool IsSimpleProfile => this.MajorBrand == "mj2s" || ((IList<string>)this.CompatibleBrands).Contains("mj2s");

  public static string PrimaryExtension => ".mj2";
  public static string[] FileExtensions => [".mj2", ".mjp2"];

  /// <summary>True for the signature box followed by an MJ2 file type; false for a still JP2 or JPX image.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => _Brands(header) is not null;

  public static Mj2Container FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static Mj2Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (_Brands(data) is not var (major, compatible))
      throw new NotSupportedException("The file does not open with a JPEG 2000 signature box and an ftyp naming the mjp2 or mj2s brand.");

    return new() { Movie = Mp4Reader.FromBytes(data), MajorBrand = major, CompatibleBrands = compatible };
  }

  public static Mj2Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Motion JPEG 2000 file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Mj2Container container) {
    ArgumentNullException.ThrowIfNull(container);

    var streams = Mp4Container.Streams(container.Movie);
    var result = new MediaStreamInfo[streams.Count];
    for (var i = 0; i < result.Length; ++i) {
      var stream = streams[i];
      if (stream.Kind != MediaStreamKind.Video || !stream.Codec.EqualsIgnoringCase(Mj2Writer.SampleEntryCode)) {
        result[i] = stream;
        continue;
      }

      var header = ReadJp2Header(stream.CodecPrivateData.Span);
      result[i] = new() {
        Index = stream.Index,
        Kind = stream.Kind,
        Codec = stream.Codec,
        Handler = stream.Handler,
        CodecId = "jpeg2000",
        TimeBase = stream.TimeBase,
        FrameRate = stream.FrameRate,
        DeclaredFrameCount = stream.DeclaredFrameCount,
        Width = stream.Width != 0 ? stream.Width : header?.Width ?? 0,
        Height = stream.Height != 0 ? stream.Height : header?.Height ?? 0,
        BitsPerPixel = header is { } h && h.BitsPerComponent != 0xFF ? ((h.BitsPerComponent & 0x7F) + 1) * h.Components : stream.BitsPerPixel,
        CodecPrivateData = stream.CodecPrivateData,
        ContainerPrivateData = stream.ContainerPrivateData,
        Language = stream.Language,
        Name = stream.Name,
      };
    }

    return result;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Mj2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return Mp4Container.ReadPackets(container.Movie);
  }

  public static IEnumerable<CodedPacket> ReadPackets(Mj2Container container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    return Mp4Container.ReadPackets(container.Movie, streamIndex);
  }

  public static VideoMetadata Metadata(Mj2Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return Mp4Container.Metadata(container.Movie);
  }

  /// <summary>The image header (<c>ihdr</c>) and field coding (<c>fiel</c>) of an <c>mjp2</c> sample entry.</summary>
  public readonly record struct Jp2Header(int Width, int Height, int Components, byte BitsPerComponent, uint ColourSpace, int FieldCount);

  /// <summary>Reads the JP2 header box and <c>fiel</c> box of a whole <c>mjp2</c> visual sample entry, or null.</summary>
  public static Jp2Header? ReadJp2Header(ReadOnlySpan<byte> sampleEntry) {
    if (sampleEntry.Length < _VISUAL_SAMPLE_ENTRY_SIZE)
      return null;

    Jp2Header? result = null;
    var fields = 1;
    foreach (var (type, body) in _Boxes(sampleEntry[_VISUAL_SAMPLE_ENTRY_SIZE..]))
      switch (type) {
        case "jp2h":
          foreach (var (inner, content) in _Boxes(body))
            if (inner == "ihdr" && content.Length >= 14)
              result = new(
                (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(content[4..]), int.MaxValue),
                (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(content), int.MaxValue),
                BinaryPrimitives.ReadUInt16BigEndian(content[8..]),
                content[10],
                (result ?? default).ColourSpace,
                1);
            else if (inner == "colr" && content.Length >= 7 && content[0] == 1)
              result = (result ?? default) with { ColourSpace = BinaryPrimitives.ReadUInt32BigEndian(content[3..]) };
          break;
        case "fiel" when body.Length >= 1:
          fields = body[0];
          break;
      }

    return result is { } found ? found with { FieldCount = fields } : null;
  }

  /// <summary>The body of the first box of a type inside a whole visual sample entry of a coding, or null.</summary>
  internal static byte[]? SampleEntryBox(ReadOnlySpan<byte> sampleEntry, string type, string coding = "mjp2") {
    if (sampleEntry.Length < _VISUAL_SAMPLE_ENTRY_SIZE
        || System.Text.Encoding.Latin1.GetString(sampleEntry.Slice(4, 4)) != coding)
      return null;

    foreach (var (found, body) in _Boxes(sampleEntry[_VISUAL_SAMPLE_ENTRY_SIZE..]))
      if (found == type)
        return body;

    return null;
  }

  private static List<(string Type, byte[] Body)> _Boxes(ReadOnlySpan<byte> data) {
    var result = new List<(string, byte[])>();
    for (var at = 0; at + 8 <= data.Length;) {
      var size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
      if (size < 8 || size > data.Length - at)
        break;

      result.Add((System.Text.Encoding.Latin1.GetString(data.Slice(at + 4, 4)), data.Slice(at + 8, (int)size - 8).ToArray()));
      at += (int)size;
    }

    return result;
  }

  /// <summary>The brands of a file that opens with the JPEG 2000 signature box and an MJ2 file type box, or null.</summary>
  private static (string Major, string[] Compatible)? _Brands(ReadOnlySpan<byte> data) {
    if (data.Length < 32 || !data[..12].SequenceEqual(SignatureBox))
      return null;

    var size = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    if (!data.Slice(16, 4).SequenceEqual("ftyp"u8) || size < 16 || size > data.Length - 12 || (size - 16) % 4 != 0)
      return null;

    var major = System.Text.Encoding.Latin1.GetString(data.Slice(20, 4));
    var compatible = new string[(size - 16) / 4];
    for (var i = 0; i < compatible.Length; ++i)
      compatible[i] = System.Text.Encoding.Latin1.GetString(data.Slice(28 + i * 4, 4));

    var motion = major is "mjp2" or "mj2s" || Array.Exists(compatible, static b => b is "mjp2" or "mj2s");
    return motion ? (major, compatible) : null;
  }
}
