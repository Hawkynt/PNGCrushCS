using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Fpx;
using FileFormat.Jpeg;

namespace FileFormat.WilcomEmb;

/// <summary>Reads the previews out of a Wilcom EMB design.</summary>
/// <remarks>
/// The stream names and the length-and-zlib packing of the previews were found by inspecting the
/// public samples (EmbroidePy's, MIT, and Embroidermodder's <c>Star.EMB</c>, zlib licence) across
/// Wilcom versions e1 to e2006; the BMP and JPEG inside are decoded by this package's own readers.
/// </remarks>
public static class WilcomEmbReader {

  internal static ReadOnlySpan<byte> CompoundFileSignature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

  /// <summary>The largest preview this reader inflates; the samples' are under 12 KiB.</summary>
  private const int _MaximumPreviewBytes = 16 << 20;

  /// <summary>Whether the data is a whole compound file holding a <c>DesignDocument</c> and a Wilcom stream beside it.</summary>
  internal static bool HasWilcomStreams(ReadOnlySpan<byte> data) {
    if (data.Length < 1024 || !data[..8].SequenceEqual(CompoundFileSignature))
      return false;

    try {
      bool design = false, wilcom = false;
      foreach (var (name, _) in new CompoundFile(data).Streams()) {
        design |= name == "/DesignDocument";
        wilcom |= name is "/DESIGN_ICON" or "/TRUEVIEW_ICON" or "/\u0005WilcomDesignInformationDDD";
      }

      return design && wilcom;
    } catch (Exception exception) when (exception is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      return false;
    }
  }

  public static WilcomEmbFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Wilcom EMB file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static WilcomEmbFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static WilcomEmbFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static WilcomEmbFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !data[..8].SequenceEqual(CompoundFileSignature))
      throw new InvalidDataException("Not a Wilcom EMB: the file is not an OLE compound file.");

    var container = new CompoundFile(data);
    var names = new List<string>();
    byte[]? trueView = null, designIcon = null;
    var isWilcom = false;
    foreach (var (name, entry) in container.Streams()) {
      if (entry.Type != CompoundFile.EntryStream)
        continue;

      names.Add(name);
      switch (name) {
        case "/TRUEVIEW_ICON":
          trueView = container.Read(entry);
          break;
        case "/DESIGN_ICON":
          designIcon = container.Read(entry);
          break;
        case "/DesignDocument" or "/\u0005WilcomDesignInformationDDD":
          isWilcom = true;
          break;
      }
    }

    if (!isWilcom && trueView == null && designIcon == null)
      throw new InvalidDataException("Not a Wilcom EMB: the compound file has neither a DesignDocument nor a Wilcom preview stream.");

    var trueViewJpeg = _Inflate(trueView);
    var designIconBmp = _Inflate(designIcon);
    var file = new WilcomEmbFile {
      TrueViewJpeg = trueViewJpeg,
      DesignIconBmp = designIconBmp,
      TrueView = _Decode(trueViewJpeg, static bytes => JpegFile.ToRawImage(JpegReader.FromSpan(bytes))),
      DesignIcon = _Decode(designIconBmp, static bytes => BmpFile.ToRawImage(BmpReader.FromSpan(bytes))),
      StreamNames = names,
    };

    if (file.TrueView == null && file.DesignIcon == null)
      throw new InvalidDataException("Wilcom EMB carries no preview that decodes; its encrypted design is not read.");

    return file;
  }

  /// <summary>Inflates a preview stream, a 32-bit length then zlib; null where that fails.</summary>
  private static byte[]? _Inflate(byte[]? stream) {
    if (stream == null || stream.Length < 6)
      return null;

    var length = BinaryPrimitives.ReadUInt32LittleEndian(stream);
    if (length is 0 or > _MaximumPreviewBytes)
      return null;

    try {
      var inflated = new byte[length];
      using var zlib = new ZLibStream(new MemoryStream(stream, 4, stream.Length - 4), CompressionMode.Decompress);
      zlib.ReadExactly(inflated);
      return inflated;
    } catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException) {
      return null;
    }
  }

  /// <summary>Decodes an inflated preview; null where its decoder refuses it.</summary>
  private static RawImage? _Decode(byte[]? picture, Func<byte[], RawImage> decode) {
    if (picture == null)
      return null;

    try {
      return decode(picture);
    } catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or ArgumentException or NotSupportedException or IndexOutOfRangeException) {
      return null;
    }
  }
}
