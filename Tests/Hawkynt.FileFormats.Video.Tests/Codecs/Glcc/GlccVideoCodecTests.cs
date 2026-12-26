using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Giga Link Video Codec: the stream format, the reference record, the catalog files, resolving
/// references through them, and the refusals.
/// </summary>
/// <remarks>
/// The referenced video in these tests is Microsoft RLE, because it is lossless: every picture the
/// references resolve to must equal its source picture. No test here has been checked against the
/// vendor's driver; SPEC.md says why and what a vendor run would need.
/// </remarks>
[TestFixture]
public sealed class GlccVideoCodecTests {

  /// <summary>
  /// MD5 of the four source pictures of <see cref="_Clip"/> laid out the way a VfW driver hands out
  /// RGB24 (blue first, bottom row first, rows padded to four bytes). Computed from the source
  /// pictures, not captured from the vendor's driver: it is the value a run of GLVCodec.dll on the
  /// files <see cref="WriteTheVendorOracleInputs"/> writes has to print to agree with this decoder.
  /// </summary>
  private const string _SourceDigest = "c56d8a752527c9050303af3f7b3e35e7";

  private static readonly Guid _Media = new("6A1F5C2E-93B0-4D7A-8E21-0C5B7D9A1E34");

  [Test]
  [Category("Unit")]
  public void GlccIsRegisteredUnderItsTagWhateverItsCase() {
    var (stream, _, _) = _Clip();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<GlccVideoDecoder>());
      Assert.That(GlccVideoDecoder.Accepts(_Copy(stream, codec: CodecTag.FromCharacters("GLCC"))), Is.True);
      Assert.That(GlccVideoDecoder.Accepts(_Copy(stream, codec: CodecTag.FromCharacters("GLC0"))), Is.False);
      Assert.That(GlccVideoDecoder.Accepts(_Copy(stream, kind: MediaStreamKind.Audio)), Is.False);
      Assert.That(GlccVideoDecoder.CodecName, Does.Contain("GLCC"));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheStreamFormatCarriesTheReferencedMediaType() {
    var (stream, _, _) = _Clip();
    var format = stream.CodecPrivateData.ToArray();
    var parsed = GlccStreamFormat.Parse(format);

    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(16)), Is.EqualTo(0x63636C67u), "biCompression 'glcc'");
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(4)), Is.EqualTo(16), "the referenced width");
      Assert.That(parsed.Subtype, Is.EqualTo(new Guid("00000001-0000-0010-8000-00AA00389B71")));
      Assert.That(parsed.TemporalCompression, Is.True, "the RLE deltas depend on earlier frames");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(64)), Is.EqualTo(format.Length - 68));
      Assert.That(BinaryPrimitives.ReadInt64LittleEndian(parsed.FormatBlock.Span[40..]), Is.EqualTo(400_000), "AvgTimePerFrame at 25 fps");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(parsed.InnerFormat.Span[16..]), Is.EqualTo(1u), "BI_RLE8 behind the VIDEOINFOHEADER");
    });
  }

  [Test]
  [Category("Unit")]
  public void AReferenceIsTwentyEightLittleEndianBytes() {
    var reference = new GlccReference(_Media, 0x0102030405060708, 0x0A0B0C0D);
    var bytes = reference.ToArray();

    Assert.Multiple(() => {
      Assert.That(bytes, Has.Length.EqualTo(28));
      Assert.That(bytes[..16], Is.EqualTo(_Media.ToByteArray()));
      Assert.That(bytes[16], Is.EqualTo(0x08));
      Assert.That(bytes[24], Is.EqualTo(0x0D));
      Assert.That(GlccReference.Parse(bytes), Is.EqualTo(reference));
      Assert.Throws<InvalidDataException>(() => GlccReference.Parse(bytes.AsSpan(0, 27)));
    });
  }

  [Test]
  [Category("Unit")]
  public void CatalogLinesParseTheWayTheVendorWritesThem() {
    var line = GlccMediaLibrary.FormatCatalogLine(_Media, "capture00.glm", @"D:\Capture", @"\\pc\Capture", 2047, "first tape");
    Assert.That(line, Is.EqualTo("{6A1F5C2E-93B0-4D7A-8E21-0C5B7D9A1E34},\"capture00.glm\",\"D:\\Capture\",\"\\\\pc\\Capture\",2047 MB,first tape"));

    var entries = GlccMediaLibrary.ParseCatalog("; a comment\r\n\r\n" + line + "\r\nnot a guid,\"x\",\"y\",\"z\",1 MB,\r\n");
    Assert.That(entries, Has.Count.EqualTo(1));
    Assert.Multiple(() => {
      Assert.That(entries[0].MediaFile, Is.EqualTo(_Media));
      Assert.That(entries[0].FileName, Is.EqualTo("capture00.glm"));
      Assert.That(entries[0].LocalFolder, Is.EqualTo(@"D:\Capture"));
      Assert.That(entries[0].UncFolder, Is.EqualTo(@"\\pc\Capture"));
      Assert.That(entries[0].Size, Is.EqualTo("2047 MB"));
      Assert.That(entries[0].Comment, Is.EqualTo("first tape"));
    });
  }

  /// <summary>Written, muxed into AVI, read back and resolved through a directory file and its catalog, every picture is the inner codec's.</summary>
  [Test]
  [Category("Unit")]
  public void ReferencesResolveThroughTheCatalogsToTheInnerCodecsPictures() {
    var (stream, references, media) = _Clip();
    var directory = Directory.CreateTempSubdirectory("glcc");
    try {
      File.WriteAllBytes(Path.Combine(directory.FullName, "capture00.glm"), media);
      File.WriteAllText(Path.Combine(directory.FullName, "GLCapture.cat"),
        GlccMediaLibrary.FormatCatalogLine(_Media, "capture00.glm", @"C:\gone", @"\\gone\share", 0, "") + "\r\n");
      File.WriteAllText(Path.Combine(directory.FullName, "GLinkAVCC.dir"), @"C:\elsewhere\GLCapture.cat" + "\r\n");

      var file = VideoIO.Mux<AviWriter>([stream], references);
      var read = VideoFormatRegistry.ReadStreams(file).Single();
      var packets = VideoFormatRegistry.ReadPackets(file).ToList();

      var library = GlccMediaLibrary.FromDirectoryFile(new FileInfo(Path.Combine(directory.FullName, "GLinkAVCC.dir")));
      Assert.That(library.Count, Is.EqualTo(1));
      var decoder = GlccVideoDecoder.Create(read, library);
      var expected = _InnerPictures();
      for (var i = 0; i < packets.Count; ++i) {
        Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
        Assert.That(frame.PixelData, Is.EqualTo(expected[i].PixelData), $"picture {i}");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Our decode of the written clip, laid out as a VfW driver hands out RGB24, is the source pictures in that layout, whose digest is pinned for a vendor run.</summary>
  [Test]
  [Category("Unit")]
  public void OurPicturesInTheDriverLayoutAreTheSourcePictures() {
    var (stream, references, media) = _Clip();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    try {
      File.WriteAllBytes(path, media);
      var library = new GlccMediaLibrary();
      library.Add(_Media, path);
      var decoder = GlccVideoDecoder.Create(stream, library);

      using var ours = new MemoryStream();
      foreach (var reference in references) {
        Assert.That(decoder.TryDecode(reference, out var frame), Is.True);
        ours.Write(_VendorLayout(frame));
      }

      using var source = new MemoryStream();
      foreach (var picture in _Indexed())
        source.Write(_VendorLayout(picture));

      Assert.That(ours.ToArray(), Is.EqualTo(source.ToArray()));
      Assert.That(Convert.ToHexStringLower(MD5.HashData(source.ToArray())), Is.EqualTo(_SourceDigest));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>
  /// Writes the clip, its media file, a catalog, a directory file and the stream format to
  /// <c>GLCC_ORACLE_OUT</c>, as input for a run of the vendor driver; such a run should print
  /// <see cref="_SourceDigest"/>. The driver also needs its directory-file path and the VfW decoder
  /// path selected in its registry key (SPEC.md), which this test does not set.
  /// <c>GLCC_ORACLE_WINDIR</c> is that directory as the Windows side sees it (for example <c>Z:\tmp\glcc</c>).
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void WriteTheVendorOracleInputs() {
    var output = Environment.GetEnvironmentVariable("GLCC_ORACLE_OUT");
    var windows = Environment.GetEnvironmentVariable("GLCC_ORACLE_WINDIR");
    if (string.IsNullOrEmpty(output) || string.IsNullOrEmpty(windows))
      Assert.Inconclusive("Set GLCC_ORACLE_OUT and GLCC_ORACLE_WINDIR.");

    var (stream, references, media) = _Clip();
    Directory.CreateDirectory(output!);
    File.WriteAllBytes(Path.Combine(output!, "capture00.glm"), media);
    File.WriteAllText(Path.Combine(output!, "GLCapture.cat"),
      GlccMediaLibrary.FormatCatalogLine(_Media, "capture00.glm", windows!, windows!, 0, "oracle") + "\r\n");
    File.WriteAllText(Path.Combine(output!, "GLinkAVCC.dir"), windows + "\\GLCapture.cat\r\n");
    File.WriteAllBytes(Path.Combine(output!, "glcc.fmt"), stream.CodecPrivateData.ToArray());
    using var packets = File.Create(Path.Combine(output!, "glcc.pkt"));
    Span<byte> head = stackalloc byte[8];
    foreach (var reference in references) {
      BinaryPrimitives.WriteInt32LittleEndian(head, reference.Data.Length);
      BinaryPrimitives.WriteInt32LittleEndian(head[4..], reference.IsKeyFrame ? 0x10 : 0);
      packets.Write(head);
      packets.Write(reference.Data.Span);
    }
  }

  [Test]
  [Category("Unit")]
  public void WithoutMediaFilesEveryPacketIsRefusedByName() {
    var (stream, references, _) = _Clip();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var refusal = Assert.Throws<NotSupportedException>(() => decoder.TryDecode(references[0], out _))!;
    Assert.That(refusal.Message, Does.Contain("GLCC").And.Contain("external media"));
    Assert.That(decoder.TryDecode(references[0] with { Data = Array.Empty<byte>() }, out _), Is.False, "an empty packet is a dropped frame");
  }

  [Test]
  [Category("Unit")]
  public void UnknownMediaOutOfRangeReferencesAndBrokenFormatsAreRefused() {
    var (stream, references, media) = _Clip();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    try {
      File.WriteAllBytes(path, media);
      var library = new GlccMediaLibrary();
      library.Add(_Media, path);
      var decoder = GlccVideoDecoder.Create(stream, library);

      Assert.Throws<FileNotFoundException>(() => decoder.TryDecode(references[0] with {
        Data = new GlccReference(Guid.Empty, 0, 4).ToArray(),
      }, out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(references[0] with {
        Data = new GlccReference(_Media, (ulong)media.Length - 2, 4).ToArray(),
      }, out _));
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(references[0] with {
        Data = new GlccReference(_Media, 0, uint.MaxValue).ToArray(),
      }, out _), "an absurd length is refused before anything is allocated");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(references[0] with { Data = new byte[27] }, out _));
    } finally {
      File.Delete(path);
    }

    var format = stream.CodecPrivateData.ToArray();
    Assert.Throws<InvalidDataException>(() => GlccStreamFormat.Parse(format.AsSpan(0, 67)));
    var absurd = (byte[])format.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(absurd.AsSpan(64), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => GlccStreamFormat.Parse(absurd));
    var badInner = (byte[])format.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(badInner.AsSpan(68 + 48), 4000);
    Assert.Throws<InvalidDataException>(() => GlccStreamFormat.Parse(badInner));

    var unknownInner = (byte[])format.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(unknownInner.AsSpan(68 + 48 + 16), 0x5A5A5A5A);
    Assert.Throws<NotSupportedException>(() => GlccVideoDecoder.Create(_Copy(stream, format: unknownInner)));
  }

  // ==========================================================================================

  /// <summary>Four 16x8 palette pictures coded as Microsoft RLE and moved behind GLCC references.</summary>
  internal static (MediaStreamInfo Stream, IReadOnlyList<CodedPacket> References, byte[] Media) _Clip() {
    var encoder = MicrosoftRleEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MRLE"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var pictures = _Indexed();
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var written = GlccReferenceWriter.Write(encoder.DescribeStream(), packets, _Media);
    return (written.Stream, written.References, written.MediaFile);
  }

  private static List<RawImage> _InnerPictures() {
    var encoder = MicrosoftRleEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MRLE"),
      Width = 16, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = _Indexed().Select((p, i) => { encoder.TryEncode(p, i, out var packet); return packet; }).ToList();
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    return packets.Select(p => { decoder.TryDecode(p, out var f); return f; }).ToList();
  }

  private static List<RawImage> _Indexed() {
    var palette = new byte[16 * 3];
    for (var i = 0; i < 16; ++i) {
      palette[3 * i] = (byte)(i * 16);
      palette[3 * i + 1] = (byte)(255 - i * 16);
      palette[3 * i + 2] = (byte)(i * 7);
    }

    var list = new List<RawImage>();
    for (var n = 0; n < 4; ++n) {
      var pixels = new byte[16 * 8];
      for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 16; ++x)
        pixels[y * 16 + x] = (byte)(n == 2 ? (x + y) % 16 : (x / 4 + y / 2 + (y == 3 && x < n * 4 ? 5 : 0)) % 16);
      list.Add(new RawImage { Width = 16, Height = 8, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 16 });
    }

    return list;
  }

  private static MediaStreamInfo _Copy(MediaStreamInfo s, CodecTag? codec = null, MediaStreamKind? kind = null, byte[]? format = null) => new() {
    Index = s.Index, Kind = kind ?? s.Kind, Codec = codec ?? s.Codec, Handler = s.Handler, Width = s.Width, Height = s.Height,
    BitsPerPixel = s.BitsPerPixel, TimeBase = s.TimeBase, FrameRate = s.FrameRate,
    CodecPrivateData = format ?? s.CodecPrivateData,
  };

  /// <summary>A picture as a VfW decoder hands out RGB24: blue first, bottom row first, rows padded to four bytes.</summary>
  private static byte[] _VendorLayout(RawImage frame) {
    var bgr = FastRawImageConverter.Convert(frame, PixelFormat.Bgr24);
    var stride = (frame.Width * 3 + 3) & ~3;
    var output = new byte[stride * frame.Height];
    for (var y = 0; y < frame.Height; ++y)
      bgr.PixelData.AsSpan((frame.Height - 1 - y) * frame.Width * 3, frame.Width * 3).CopyTo(output.AsSpan(y * stride));
    return output;
  }
}
