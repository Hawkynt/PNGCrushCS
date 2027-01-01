using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avif.Codec;
using FileFormat.Core;
using FileFormat.Heif;

namespace FileFormat.Avif;

/// <summary>Reads AVIF files from bytes, streams, or file paths.</summary>
/// <remarks>
/// This reads the ISO base media container down to the bytes of the primary item and of the tracks and
/// hands them to the AV1 decoder under <c>Codec</c>. What the container says about a picture is applied
/// to it: colour description, alpha, cropping, rotation and mirroring.
/// </remarks>
public static partial class AvifReader {

  private const int _MIN_FILE_SIZE = 12;
  private const string _AVIF_BRAND = "avif";
  private const string _AVIS_BRAND = "avis";
  internal const string XmpContentType = "application/rdf+xml";

  public static AvifFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("AVIF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static AvifFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static AvifFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static AvifFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _MIN_FILE_SIZE)
      throw new InvalidDataException("Data too small for a valid AVIF file.");

    var bytes = data.ToArray();
    var boxes = IsoBmffBox.ReadBoxes(bytes, 0, bytes.Length);
    var ftyp = boxes.FirstOrDefault(b => b.Type == IsoBmffBox.Ftyp)
      ?? throw new InvalidDataException("Missing ftyp box.");

    var brand = _ReadBrand(ftyp.Data);
    if (brand != _AVIF_BRAND && brand != _AVIS_BRAND)
      throw new InvalidDataException($"Invalid AVIF brand: '{brand}'.");

    // A sequence file also carries a still primary item. When its track uses coding this decoder
    // lacks, the still is still shown and the reason the frames are missing is kept.
    var hasMeta = boxes.Any(b => b.Type == IsoBmffBox.Meta);
    var sequence = _Sequence.None;
    string? sequenceRefusal = null;
    try {
      sequence = _DecodeSequence(bytes);
    } catch (Exception error) when (error is NotSupportedException or InvalidDataException && hasMeta) {
      sequenceRefusal = error.Message;
    }

    var frames = sequence.Frames;
    if (frames.Count > 0 && !hasMeta)
      return new() {
        Width = frames[0].Width,
        Height = frames[0].Height,
        PixelData = frames[0].PixelData[..],
        HasAlpha = frames[0].HasAlpha,
        Brand = brand,
        RawImageData = [],
        Frames = frames,
        PlayCount = sequence.PlayCount,
        Exif = sequence.Exif,
        Xmp = sequence.Xmp,
        IccProfile = sequence.IccProfile,
      };

    var layout = AvifItemLayout.Parse(bytes);
    var primary = layout.PrimaryItemId;
    if (layout.ItemTypes.TryGetValue(primary, out var itemType) && itemType != "av01")
      throw new NotSupportedException(
        $"AVIF: the primary item is of type '{itemType}'. Only AV1-coded items ('av01') are supported.");

    var coded = _GatherCodedData(bytes, layout, primary);
    var colourBoxes = layout.GetProperties(primary, IsoBmffBox.Colr).ToArray();
    var picture = Av1FrameDecoder.DecodeToPlanes(coded, 0, coded.Length);
    var (width, height) = (picture.Picture.Width, picture.Picture.Height);
    var pixelData = Av1FrameDecoder.ConvertToRgb(picture, _StatedColour(colourBoxes));

    var alphaItem = layout.FindAlphaItem(primary);
    if (alphaItem is { } alphaId) {
      var alphaCoded = _GatherCodedData(bytes, layout, alphaId);
      var alpha = _AlphaPlane(Av1FrameDecoder.DecodeToPlanes(alphaCoded, 0, alphaCoded.Length), width, height);
      var premultiplied = layout.References.Exists(r => r.Type == IsoBmffBox.Prem && r.From == primary && r.To.Contains(alphaId));
      pixelData = _Interleave(pixelData, alpha, width, height, premultiplied);
    }

    (pixelData, width, height) = IsoBmffTransforms.Apply(
      pixelData, width, height, alphaItem == null ? 3 : 4,
      layout.GetProperty(primary, IsoBmffBox.Clap), layout.GetProperty(primary, IsoBmffBox.Irot), layout.GetProperty(primary, IsoBmffBox.Imir));

    return new() {
      Width = width,
      Height = height,
      PixelData = pixelData,
      HasAlpha = alphaItem != null,
      Brand = brand,
      RawImageData = coded,
      Frames = frames,
      SequenceRefusal = sequenceRefusal,
      PlayCount = sequence.PlayCount,
      Exif = _TiffOf(layout.FindMetadata(bytes, "Exif", null, primary)) ?? sequence.Exif,
      Xmp = layout.FindMetadata(bytes, "mime", XmpContentType, primary) ?? sequence.Xmp,
      IccProfile = _IccProfile(colourBoxes) ?? sequence.IccProfile,
    };
  }

  /// <summary>Reads size, alpha and frame count from the container without decoding a picture.</summary>
  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    try {
      var bytes = data.ToArray();
      var boxes = IsoBmffBox.ReadBoxes(bytes, 0, bytes.Length);
      if (boxes.FirstOrDefault(b => b.Type == IsoBmffBox.Ftyp) is not { } ftyp || _ReadBrand(ftyp.Data) is not (_AVIF_BRAND or _AVIS_BRAND))
        return null;

      var tracks = IsoBmffTracks.Read(bytes);
      var colour = _ColourTrack(tracks);
      var frameCount = Math.Max(1, colour?.Samples.Count ?? 0);

      int width, height;
      bool hasAlpha;
      if (boxes.FirstOrDefault(b => b.Type == IsoBmffBox.Meta) is { } meta) {
        var layout = AvifItemLayout.ParseMeta(meta.Data);
        if (!layout.ItemExtents.ContainsKey(layout.PrimaryItemId) || layout.ItemTypes.GetValueOrDefault(layout.PrimaryItemId, "av01") != "av01")
          return null;
        (width, height) = IsoBmffTransforms.Resize(
          layout.Width, layout.Height,
          layout.GetProperty(layout.PrimaryItemId, IsoBmffBox.Clap), layout.GetProperty(layout.PrimaryItemId, IsoBmffBox.Irot));
        hasAlpha = layout.FindAlphaItem(layout.PrimaryItemId) != null;
      } else if (colour != null) {
        (width, height) = IsoBmffTransforms.Resize(
          colour.Width, colour.Height, colour.SampleEntryChildren.GetValueOrDefault("clap"), colour.SampleEntryChildren.GetValueOrDefault("irot"));
        hasAlpha = _AlphaTrack(tracks, colour) != null;
      } else
        return null;

      return width > 0 && height > 0 ? new(width, height, hasAlpha ? 32 : 24, hasAlpha ? "Rgba32" : "Rgb24", "AV1", frameCount) : null;
    } catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      return null;
    }
  }

  /// <summary>The matrix and range of the first <c>colr</c> box that states code points (<c>nclx</c>).</summary>
  private static (Av1MatrixCoefficients Matrix, bool FullRange)? _StatedColour(IEnumerable<byte[]> colourBoxes) {
    foreach (var box in colourBoxes)
      if (box.Length >= 11 && box.AsSpan(0, 4).SequenceEqual("nclx"u8))
        return ((Av1MatrixCoefficients)BinaryPrimitives.ReadUInt16BigEndian(box.AsSpan(8)), (box[10] & 0x80) != 0);

    return null;
  }

  /// <summary>The ICC profile of the first <c>colr</c> box that holds one, restricted or not.</summary>
  private static byte[]? _IccProfile(IEnumerable<byte[]> colourBoxes) {
    foreach (var box in colourBoxes)
      if (box.Length > 4 && (box.AsSpan(0, 4).SequenceEqual("prof"u8) || box.AsSpan(0, 4).SequenceEqual("rICC"u8)))
        return box[4..];

    return null;
  }

  /// <summary>The TIFF stream of an <c>Exif</c> item, which begins with the distance to it (ISO/IEC 23008-12 A.2.1).</summary>
  private static byte[]? _TiffOf(byte[]? item) {
    if (item is not { Length: > 4 })
      return null;

    var offset = BinaryPrimitives.ReadUInt32BigEndian(item);
    return offset < item.Length - 4 ? item[(4 + (int)offset)..] : null;
  }

  /// <summary>
  /// Concatenates the configuration OBUs from <c>av1C</c> with the item's own bytes. Most encoders
  /// leave <c>configOBUs</c> empty and put the sequence header in the item, but the box is allowed
  /// to carry it, and a decoder that ignores it sees a frame with no sequence header.
  /// </summary>
  private static byte[] _GatherCodedData(byte[] file, AvifItemLayout layout, uint itemId) {
    var payload = layout.GetItemData(file, itemId);
    var av1C = layout.GetProperty(itemId, IsoBmffBox.Av1C);
    if (av1C is not { Length: > 4 })
      return payload;

    var configObus = av1C.AsSpan(4);
    if (configObus.IsEmpty)
      return payload;

    var result = new byte[configObus.Length + payload.Length];
    configObus.CopyTo(result);
    payload.CopyTo(result.AsSpan(configObus.Length));
    return result;
  }

  /// <summary>
  /// The 8-bit alpha plane of a decoded monochrome picture. AVIF asks for full range; a plane whose
  /// stream says otherwise, as FFmpeg and GPAC write it, is spread to full range like luma.
  /// </summary>
  private static byte[] _AlphaPlane(Av1DecodeResult result, int width, int height) {
    if (!result.Sequence.MonoChrome)
      throw new NotSupportedException("AVIF: the alpha auxiliary item is not monochrome.");

    var plane = result.Picture.Planes[0];
    var stride = result.Picture.Strides[0];
    var shift = result.Sequence.BitDepth - 8;
    var alpha = new byte[width * height];
    var (black, white) = result.Sequence.ColorRange ? (0, 255 << shift) : (16 << shift, 235 << shift);

    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var sample = y < result.Picture.Height && x < result.Picture.Width ? plane[y * stride + x] : white;
        alpha[y * width + x] = (byte)(result.Sequence.ColorRange
          ? Math.Clamp(sample >> shift, 0, 255)
          : Math.Clamp(((sample - black) * 255 + (white - black) / 2) / (white - black), 0, 255));
      }

    return alpha;
  }

  /// <summary>Joins colour and alpha; colours that were multiplied by their alpha are divided by it again.</summary>
  private static byte[] _Interleave(byte[] rgb, byte[] alpha, int width, int height, bool premultiplied) {
    var result = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i) {
      result[i * 4] = rgb[i * 3];
      result[i * 4 + 1] = rgb[i * 3 + 1];
      result[i * 4 + 2] = rgb[i * 3 + 2];
      result[i * 4 + 3] = alpha[i];
      if (premultiplied && alpha[i] != 255)
        for (var c = 0; c < 3; ++c)
          result[i * 4 + c] = alpha[i] == 0 ? (byte)0 : (byte)Math.Min(255, (rgb[i * 3 + c] * 255 + alpha[i] / 2) / alpha[i]);
    }
    return result;
  }

  private static string _ReadBrand(byte[] ftypData) {
    if (ftypData.Length < 4)
      throw new InvalidDataException("Invalid ftyp box data.");

    return new([(char)ftypData[0], (char)ftypData[1], (char)ftypData[2], (char)ftypData[3]]);
  }
}
