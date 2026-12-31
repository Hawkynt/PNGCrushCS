using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Jpeg2000;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mj2;

/// <summary>Writes Motion JPEG 2000: a JPEG 2000 signature box, an <c>mjp2</c> file type and ISO base media tracks.</summary>
/// <remarks>
/// The sample tables, the movie and track boxes and the media data are written by the MP4 muxer, one chunk per
/// sample; this writer supplies what MJ2 adds. The file opens with the JPEG 2000 signature box and a file type
/// box whose major brand is <c>mjp2</c> with <c>mjp2</c> and <c>mj2s</c> compatible, and every JPEG 2000 track
/// gets an <c>mjp2</c> visual sample entry holding a JP2 header box. Where the stream does not bring its own
/// sample entry, the header is built from the first codestream's SIZ marker: width, height, component count,
/// bit depth (a <c>bpcc</c> box when the components differ) and an enumerated colour space — greyscale for one
/// or two components, sYCC when the chroma components are subsampled, sRGB otherwise. A packet that is a whole JP2
/// file gives its own JP2 header instead, and only its codestreams are stored. The <c>fiel</c> box states one
/// codestream per sample, or two fields, the one with the top row first, where the first sample holds two.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Mj2Writer : IVideoContainerWriter<Mj2Writer> {

  internal static readonly CodecTag SampleEntryCode = CodecTag.FromCharacters("mjp2");

  private readonly MediaStreamInfo[] _streams;
  private readonly VideoMetadata _metadata;
  private readonly List<CodedPacket> _packets = [];
  private readonly byte[]?[] _headers;
  private bool _finished;

  private Mj2Writer(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("A Motion JPEG 2000 file needs at least one track.");

    this._streams = [.. streams];
    this._headers = new byte[]?[this._streams.Length];
    this._metadata = metadata;
    var video = false;
    foreach (var stream in streams)
      if (stream.Kind == MediaStreamKind.Video) {
        if (!IsJpeg2000(stream))
          throw new NotSupportedException($"Motion JPEG 2000 video tracks carry JPEG 2000 codestreams; stream {stream.Index} is {stream.Codec} ({stream.CodecId}).");
        video = true;
      }

    if (!video)
      throw new NotSupportedException("A Motion JPEG 2000 file needs a JPEG 2000 video track.");
  }

  public static string PrimaryExtension => ".mj2";
  public static string[] FileExtensions => [".mj2", ".mjp2"];

  public static Mj2Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  internal static bool IsJpeg2000(MediaStreamInfo stream)
    => stream.Codec.EqualsIgnoringCase(SampleEntryCode) || stream.Codec.EqualsIgnoringCase(_Ipj2) || stream.CodecId is "jpeg2000" or "V_JPEG2000";

  /// <summary>The tag this package's JPEG 2000 video encoder gives its bare codestreams.</summary>
  private static readonly CodecTag _Ipj2 = CodecTag.FromCharacters("IPJ2");

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Motion JPEG 2000 writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new InvalidDataException($"The file has no stream {packet.StreamIndex}.");
    if (this._streams[packet.StreamIndex].Kind == MediaStreamKind.Video) {
      var sample = Jpeg2000Sample.Parse(packet.Data);
      this._headers[packet.StreamIndex] ??= sample.Header;
      packet = packet with { Data = _Sample(packet.Data, sample) };
    }

    this._packets.Add(packet with { IsKeyFrame = true });
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Motion JPEG 2000 writer has already been finished.");

    this._finished = true;
    var streams = new MediaStreamInfo[this._streams.Length];
    for (var i = 0; i < streams.Length; ++i) {
      var stream = this._streams[i];
      if (stream.Kind != MediaStreamKind.Video || _IsWholeMjp2Entry(stream.CodecPrivateData.Span)) {
        streams[i] = stream;
        continue;
      }

      var first = this._packets.Find(p => p.StreamIndex == i);
      if (first.Data.IsEmpty)
        throw new InvalidDataException($"Motion JPEG 2000 track {i} has no codestream to take its JP2 header from.");

      var sample = Jpeg2000Sample.Parse(first.Data);
      var siz = Siz.Read(sample.Codestreams[0].Span);
      var fields = sample.Codestreams.Count;
      var height = fields == 1 ? siz.Height : siz.Height + Siz.Read(sample.Codestreams[1].Span).Height;
      streams[i] = new() {
        Index = stream.Index,
        Kind = stream.Kind,
        Codec = SampleEntryCode,
        CodecId = "jpeg2000",
        TimeBase = stream.TimeBase,
        FrameRate = stream.FrameRate,
        Width = siz.Width,
        Height = height,
        BitsPerPixel = 24,
        CodecPrivateData = SampleEntry(siz, height, fields, this._headers[i]),
        Language = stream.Language,
        Name = stream.Name,
      };
    }

    var writer = Mp4Writer.CreateWithPrologue(streams, this._metadata, static output => {
      output.Write(Mj2Container.SignatureBox);
      ContainerWriterTools.WriteBox(output, "ftyp", body => {
        ContainerWriterTools.WriteAscii(body, "mjp2");
        ContainerWriterTools.WriteUInt32BigEndian(body, 0);
        ContainerWriterTools.WriteAscii(body, "mjp2");
        ContainerWriterTools.WriteAscii(body, "mj2s");
      });
    });
    foreach (var packet in this._packets)
      writer.WritePacket(packet);

    return writer.Finish();
  }

  /// <summary>
  /// A video sample as ISO/IEC 15444-3 stores it: contiguous codestream (<c>jp2c</c>) boxes. A sample that
  /// opens with one is kept byte for byte; a bare codestream, or each one of a JP2 file, is put in a box of its own.
  /// </summary>
  private static ReadOnlyMemory<byte> _Sample(ReadOnlyMemory<byte> data, Jpeg2000Sample sample) {
    if (data.Span.Slice(4, 4).SequenceEqual("jp2c"u8))
      return data;

    return ContainerWriterTools.Build(output => {
      foreach (var codestream in sample.Codestreams)
        ContainerWriterTools.WriteBox(output, "jp2c", body => body.Write(codestream.Span));
    });
  }

  private static bool _IsWholeMjp2Entry(ReadOnlySpan<byte> entry)
    => entry.Length >= 86 && BinaryPrimitives.ReadUInt32BigEndian(entry) == entry.Length && entry.Slice(4, 4).SequenceEqual("mjp2"u8);

  /// <summary>What the SIZ marker segment (ISO/IEC 15444-1 A.5.1) says about the picture.</summary>
  internal readonly record struct Siz(int Width, int Height, byte[] Depths, int[] HorizontalSubsampling) {

    internal static Siz Read(ReadOnlySpan<byte> codestream) {
      if (codestream.Length < 42 || codestream[0] != 0xFF || codestream[1] != 0x4F || codestream[2] != 0xFF || codestream[3] != 0x51)
        throw new InvalidDataException("A JPEG 2000 codestream starts with SOC and SIZ.");

      var length = BinaryPrimitives.ReadUInt16BigEndian(codestream[4..]);
      var components = BinaryPrimitives.ReadUInt16BigEndian(codestream[40..]);
      if (components is 0 or > 16384 || length != 38 + 3 * components || codestream.Length < 4 + length)
        throw new InvalidDataException("The JPEG 2000 SIZ marker segment is malformed.");

      var width = BinaryPrimitives.ReadUInt32BigEndian(codestream[8..]) - BinaryPrimitives.ReadUInt32BigEndian(codestream[16..]);
      var height = BinaryPrimitives.ReadUInt32BigEndian(codestream[12..]) - BinaryPrimitives.ReadUInt32BigEndian(codestream[20..]);
      if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
        throw new InvalidDataException("The JPEG 2000 SIZ marker segment describes an empty or inverted image area.");

      var depths = new byte[components];
      var subsampling = new int[components];
      for (var c = 0; c < components; ++c) {
        depths[c] = codestream[42 + 3 * c];
        subsampling[c] = codestream[43 + 3 * c];
      }

      return new((int)width, (int)height, depths, subsampling);
    }
  }

  /// <summary>The <c>mjp2</c> visual sample entry: JP2 header box, given or built from the first codestream, and <c>fiel</c>.</summary>
  internal static byte[] SampleEntry(Siz siz, int height, int fields, byte[]? jp2h) {
    var uniform = Array.TrueForAll(siz.Depths, d => d == siz.Depths[0]);
    var children = ContainerWriterTools.Build(body => {
      ContainerWriterTools.WriteBox(body, "jp2h", header => {
        if (jp2h != null) {
          header.Write(jp2h);
          return;
        }

        ContainerWriterTools.WriteBox(header, "ihdr", ihdr => {
          ContainerWriterTools.WriteUInt32BigEndian(ihdr, (uint)siz.Height);
          ContainerWriterTools.WriteUInt32BigEndian(ihdr, (uint)siz.Width);
          ContainerWriterTools.WriteUInt16BigEndian(ihdr, (ushort)siz.Depths.Length);
          ihdr.WriteByte(uniform ? siz.Depths[0] : (byte)0xFF);
          ihdr.WriteByte(7);
          ihdr.WriteByte(0);
          ihdr.WriteByte(0);
        });
        if (!uniform)
          ContainerWriterTools.WriteBox(header, "bpcc", bpcc => bpcc.Write(siz.Depths));
        ContainerWriterTools.WriteBox(header, "colr", colr => {
          colr.WriteByte(1);
          colr.WriteByte(0);
          colr.WriteByte(0);
          var space = siz.Depths.Length < 3 ? 17u
            : siz.HorizontalSubsampling.Length >= 3 && (siz.HorizontalSubsampling[1] > 1 || siz.HorizontalSubsampling[2] > 1) ? 18u
            : 16u;
          ContainerWriterTools.WriteUInt32BigEndian(colr, space);
        });
      });
      ContainerWriterTools.WriteBox(body, "fiel", fiel => {
        fiel.WriteByte((byte)fields);
        fiel.WriteByte((byte)(fields == 2 ? 1 : 0));
      });
    });

    return ContainerWriterTools.Build(entry => {
      ContainerWriterTools.WriteUInt32BigEndian(entry, (uint)(86 + children.Length));
      ContainerWriterTools.WriteAscii(entry, "mjp2");
      entry.Write(new byte[6]);
      ContainerWriterTools.WriteUInt16BigEndian(entry, 1);
      entry.Write(new byte[16]);
      ContainerWriterTools.WriteUInt16BigEndian(entry, checked((ushort)siz.Width));
      ContainerWriterTools.WriteUInt16BigEndian(entry, checked((ushort)height));
      ContainerWriterTools.WriteUInt32BigEndian(entry, 0x00480000);
      ContainerWriterTools.WriteUInt32BigEndian(entry, 0x00480000);
      ContainerWriterTools.WriteUInt32BigEndian(entry, 0);
      ContainerWriterTools.WriteUInt16BigEndian(entry, 1);
      entry.Write(new byte[32]);
      ContainerWriterTools.WriteUInt16BigEndian(entry, 24);
      ContainerWriterTools.WriteUInt16BigEndian(entry, 0xFFFF);
      entry.Write(children);
    });
  }
}
