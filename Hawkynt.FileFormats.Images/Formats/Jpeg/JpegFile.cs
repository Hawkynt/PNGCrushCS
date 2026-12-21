using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Jpeg;

/// <summary>In-memory representation of a JPEG image.</summary>
[FormatMimeType("image/jpeg", "image/jpg", "image/pjpeg")]
[VerifiedBy(ConformanceOracle.ImageMagick, ConformanceOracle.XnView, ConformanceOracle.IrfanView, ConformanceOracle.FFmpeg)]
public readonly record struct JpegFile :
  IImageFormatReader<JpegFile>, IImageToRawImage<JpegFile>, IImageFromRawImage<JpegFile>, IImageFormatWriter<JpegFile>,
  IFormatChunkLayout<JpegFile>, IFormatChunkRewriter<JpegFile>, IFormatChunkPlanRewriter<JpegFile> {

  static string IImageFormatMetadata<JpegFile>.PrimaryExtension => ".jpg";
  /// <summary>Every name a JPEG is saved under, including the two shortest.</summary>
  /// <remarks>
  /// <c>.fsy</c> is what Photodex CompuPic wrote its JPEGs under; the bytes are a plain JFIF.
  /// <c>.mph</c> is MonkeyPhoto's name for the same thing, and is likewise a plain JFIF.
  /// <para/>
  /// <c>.ncy</c> is a FlashCam frame. XnView reads it with the same function it reads a JPEG with —
  /// one entry in its format table names the other's loader — and its converter, told to read a
  /// plain JFIF as a FlashCam frame, returns the picture. So the extension is the camera's and the
  /// bytes are a JPEG.
  /// </remarks>
  static string[] IImageFormatMetadata<JpegFile>.FileExtensions => [".jpg", ".jpeg", ".jpe", ".jfif", ".jps", ".thm", ".j", ".jif", ".fsy", ".mph", ".ncy", ".frm"];
  // .frm is XnView's "PhotoFrame", whose reader is this same JPEG reader — the two names share one
  // function in its binary. The name is also claimed there by "Album", which is its PNG reader, so
  // a .frm is a JPEG or a PNG and the signature decides which.
  static JpegFile IImageFormatReader<JpegFile>.FromSpan(ReadOnlySpan<byte> data) => JpegReader.FromSpan(data);
  static FormatCapability IImageFormatMetadata<JpegFile>.Capabilities => FormatCapability.HasDedicatedOptimizer;

  static bool? IImageFormatMetadata<JpegFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF
      ? true : null;

  static byte[] IImageFormatWriter<JpegFile>.ToBytes(JpegFile file) => JpegWriter.ToBytes(file);

  static IEnumerable<ChunkSpan> IFormatChunkLayout<JpegFile>.EnumerateChunks(ReadOnlySpan<byte> data)
    => JpegChunkLayout.Enumerate(data);

  static byte[] IFormatChunkRewriter<JpegFile>.Rewrite(ReadOnlySpan<byte> data, IReadOnlyList<ChunkRewriteRule> rules)
    => JpegChunkLayout.Rewrite(data, rules);

  static ChunkRewriteResult IFormatChunkPlanRewriter<JpegFile>.ApplyPlan(ReadOnlySpan<byte> data, ChunkRewritePlan plan)
    => JpegChunkLayout.ApplyPlan(data, plan);
  public int Width { get; init; }
  public int Height { get; init; }
  public bool IsGrayscale { get; init; }
  public byte[]? RgbPixelData { get; init; }
  public byte[]? RawJpegBytes { get; init; }

  /// <summary>How the file is coded. The reader says how the file it read was; the writer codes the same way.</summary>
  public JpegCodingProcess Process { get; init; }

  /// <summary>
  /// The samples of a lossless picture at their own precision, channel-interleaved — one channel
  /// for grey, three for RGB — each below 2^<see cref="SamplePrecision"/>. <c>null</c> for a DCT
  /// picture, whose samples are <see cref="RgbPixelData"/>.
  /// </summary>
  /// <remarks>
  /// <see cref="RgbPixelData"/> always holds the picture too, scaled to eight bits; this keeps the
  /// precision a lossless file has, which can be anything from 2 to 16 bits.
  /// </remarks>
  public ushort[]? Samples { get; init; }

  /// <summary>Bits a sample in <see cref="Samples"/>, 2 to 16; 0 where there are none.</summary>
  public int SamplePrecision { get; init; }

  /// <summary>For <see cref="JpegCodingProcess.Lossless"/>: the predictor, 1 to 7 (ITU-T T.81 Table H.1); 0 means 1.</summary>
  public int LosslessPredictor { get; init; }

  /// <summary>For <see cref="JpegCodingProcess.Lossless"/>: low bits dropped before coding, 0 to keep every bit.</summary>
  public int LosslessPointTransform { get; init; }

  /// <summary>Explicit metadata for the writer to embed. <c>null</c> means "use whatever
  /// <see cref="RawJpegBytes"/> already carries, unchanged" — see <see cref="JpegWriter"/> remarks for
  /// why this isn't auto-populated by <see cref="JpegReader"/>.</summary>
  public ImageMetadata? Metadata { get; init; }

  public static RawImage ToRawImage(JpegFile file) {
    if (file.RgbPixelData == null)
      throw new ArgumentException("RgbPixelData must not be null. Ensure the JPEG was decoded before conversion.", nameof(file));

    // Metadata is computed on demand from RawJpegBytes rather than eagerly stashed on JpegFile by the
    // reader: that keeps a plain decode -> ToBytes round trip byte-identical (see JpegWriter remarks)
    // while still exposing everything the source file carried to whoever reads RawImage.Metadata.
    var metadata = file.Metadata ?? (file.RawJpegBytes != null ? JpegMetadataCodec.Read(file.RawJpegBytes) : null);

    // A lossless picture of more than eight bits keeps them: sixteen-bit grey or RGB, scaled up.
    if (file.Samples != null && file.SamplePrecision > 8)
      return _ToSixteenBit(file, metadata);

    // The decoder spreads a grey picture to three equal channels, so the data is RGB whatever the
    // picture was. Declaring it Gray8 while handing over triplets made every grey JPEG come out
    // stretched three times across and cut to its left third — the values were right, so nothing
    // that looked only at pixel zero could see it.
    if (!file.IsGrayscale)
      return new() {
        Width = file.Width,
        Height = file.Height,
        Format = PixelFormat.Rgb24,
        PixelData = file.RgbPixelData[..],
        Metadata = metadata,
      };

    var gray = new byte[file.Width * file.Height];
    for (var i = 0; i < gray.Length && i * 3 < file.RgbPixelData.Length; ++i)
      gray[i] = file.RgbPixelData[i * 3];

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Gray8,
      PixelData = gray,
      Metadata = metadata,
    };
  }

  /// <summary>A picture of more than eight bits as sixteen-bit grey or RGB, big-endian, each sample scaled to the full range.</summary>
  private static RawImage _ToSixteenBit(JpegFile file, ImageMetadata? metadata) {
    var samples = file.Samples!;
    var maximum = (1 << file.SamplePrecision) - 1;
    var pixels = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i) {
      var value = (ushort)((samples[i] * 65535L + maximum / 2) / maximum);
      pixels[i * 2] = (byte)(value >> 8);
      pixels[i * 2 + 1] = (byte)value;
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = file.IsGrayscale ? PixelFormat.Gray16 : PixelFormat.Rgb48,
      PixelData = pixels,
      Metadata = metadata,
    };
  }

  /// <summary>A picture to be written as lossless JPEG (SOF3), keeping sixteen-bit samples where the picture has them.</summary>
  /// <param name="image">The picture. Gray16, Rgb48 and Rgba64 are kept at sixteen bits; anything else is taken at eight.</param>
  /// <param name="predictor">The predictor, 1 to 7 (ITU-T T.81 Table H.1).</param>
  /// <param name="pointTransform">Low bits to drop before coding; 0, the default, keeps every bit.</param>
  public static JpegFile FromRawImageLossless(RawImage image, int predictor = 1, int pointTransform = 0) {
    ArgumentNullException.ThrowIfNull(image);
    if (predictor is < 1 or > 7)
      throw new ArgumentOutOfRangeException(nameof(predictor), predictor, "Lossless JPEG predictors are 1 to 7.");

    var wide = image.Format is PixelFormat.Gray16 or PixelFormat.Rgb48 or PixelFormat.Rgba64;
    var file = FromRawImage(image);
    ushort[] samples;
    if (wide) {
      var grey = image.Format == PixelFormat.Gray16;
      var source = grey ? image : image.EnsureFormat(PixelFormat.Rgb48);
      var data = source.PixelData;
      samples = new ushort[data.Length / 2];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = (ushort)(data[i * 2] << 8 | data[i * 2 + 1]);

      file = file with { IsGrayscale = grey };
    } else {
      // A grey picture's RgbPixelData is one byte a pixel here; a decoded one's is three.
      var rgb = file.RgbPixelData!;
      var stride = rgb.Length == file.Width * file.Height ? 1 : 3;
      samples = new ushort[file.Width * file.Height * (file.IsGrayscale ? 1 : 3)];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = rgb[file.IsGrayscale ? i * stride : i];
    }

    return file with {
      Samples = samples,
      SamplePrecision = wide ? 16 : 8,
      Process = JpegCodingProcess.Lossless,
      LosslessPredictor = predictor,
      LosslessPointTransform = pointTransform,
    };
  }

  public static JpegFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    image = image.EnsureAnyFormat(PixelFormat.Rgb24, PixelFormat.Gray8);
    var isGrayscale = image.Format == PixelFormat.Gray8;

    return new() {
      Width = image.Width,
      Height = image.Height,
      IsGrayscale = isGrayscale,
      RgbPixelData = image.PixelData[..],
      Metadata = image.Metadata,
    };
  }
}
