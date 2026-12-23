using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>
/// Pure-managed JPEG decoder. Orchestrates marker parsing, entropy decoding,
/// inverse DCT, block assembly, chroma upsampling, and color conversion to
/// produce an RGB pixel buffer — no third-party library required.
/// </summary>
internal static class JpegManagedDecoder {

  /// <summary>One component's samples, one byte a pixel, at the picture's own size.</summary>
  /// <remarks>
  /// Handed out so a container that stores its own colour model can have the planes without this
  /// deciding what they mean. FlashPix keeps four of them — luma, two chromas and an opacity — with
  /// nothing in the stream to say so, and a decoder that assumes four planes are ink turns a
  /// photograph into a colour negative.
  /// </remarks>
  internal readonly record struct ComponentPlanes(int Width, int Height, byte[][] Planes);

  /// <summary>Decodes JPEG data into a <see cref="JpegFile"/> with RGB pixel data.</summary>
  public static JpegFile Decode(ReadOnlySpan<byte> data) => Decode(data, 1);

  /// <summary>
  /// Decodes JPEG data at 1/<paramref name="scaleDenominator"/> of its size — 1, 2, 4 or 8.
  /// </summary>
  /// <remarks>
  /// <para>
  /// The reduction happens in the inverse DCT (see <see cref="JpegScaledDct"/>), so the planes,
  /// the chroma upsampling and the colour conversion all run at the reduced size: a twenty-four
  /// megapixel photograph decoded at an eighth is a 750 by 500 picture that never existed at full
  /// size. The output is rounded up, so a 13-pixel-wide picture at a quarter is 4 pixels wide.
  /// </para>
  /// <para>
  /// A component subsampled by two both ways — the chroma of an ordinary 4:2:0 photograph — is
  /// reduced half as much as the others, which brings it to the picture's size without upsampling.
  /// </para>
  /// <para>
  /// At an eighth a full-resolution component's blocks contribute only their DC coefficient. A
  /// progressive file stores AC coefficients in scans of one component each, so those scans are
  /// skipped altogether rather than decoded and thrown away; a baseline file interleaves DC and AC
  /// and has to be read through.
  /// </para>
  /// </remarks>
  public static JpegFile Decode(ReadOnlySpan<byte> data, int scaleDenominator, bool swapChroma = false) {
    if (scaleDenominator is not (1 or 2 or 4 or 8))
      throw new ArgumentOutOfRangeException(nameof(scaleDenominator), scaleDenominator, "A JPEG decodes at 1/1, 1/2, 1/4 or 1/8 of its size.");

    if (data.Length < 2)
      throw new InvalidDataException("Data too small for a valid JPEG file.");

    if (data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("Invalid JPEG signature.");

    var dataArray = data.ToArray();

    // 1. Parse all non-SOS markers to get frame info, quant tables, Huffman tables.
    var image = JpegMarkerParser.ParseAllMarkers(dataArray);
    var frame = image.Frame;

    if (swapChroma && frame.Components.Length is not (1 or 3))
      throw new NotSupportedException("Swapped-chroma JPEG requires one or three components.");
    if (frame.Width == 0 || frame.Height == 0)
      throw new InvalidDataException("JPEG frame has zero dimensions.");
    _RefuseUnsupportedProcess(frame);
    if (frame.IsLossless)
      return _DecodeLossless(dataArray, image, scaleDenominator);

    _RefuseSizeTheDataCannotHold(frame, data.Length);

    // 2. Determine sampling factors.
    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    // 3. How large each component's blocks come out. A subsampled component is scaled less where
    //    that brings it to the picture's own size. A component whose blocks come out as one sample
    //    uses nothing but the DC coefficient, and keeps nothing else.
    var blockSize = 8 / scaleDenominator;
    var blockSizes = new int[frame.Components.Length];
    var dcOnly = new bool[frame.Components.Length];
    for (var ci = 0; ci < blockSizes.Length; ++ci) {
      blockSizes[ci] = _ComponentBlockSize(frame.Components[ci], maxH, maxV, blockSize);
      dcOnly[ci] = blockSizes[ci] == 1;
    }

    // 4. Allocate coefficient storage for each component.
    var componentData = new JpegComponentData[frame.Components.Length];
    for (var ci = 0; ci < frame.Components.Length; ++ci) {
      var comp = frame.Components[ci];
      var widthInBlocks = ((frame.Width * comp.HSamplingFactor + maxH - 1) / maxH + 7) / 8;
      var heightInBlocks = ((frame.Height * comp.VSamplingFactor + maxV - 1) / maxV + 7) / 8;

      // For interleaved scans the MCU grid may require extra blocks.
      var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
      var mcuW = mcuCols * comp.HSamplingFactor;
      var mcuH = mcuRows * comp.VSamplingFactor;
      if (mcuW > widthInBlocks) widthInBlocks = mcuW;
      if (mcuH > heightInBlocks) heightInBlocks = mcuH;

      componentData[ci] = JpegComponentData.Allocate(widthInBlocks, heightInBlocks, dcOnly[ci]);
    }

    image.ComponentData = componentData;

    // 5. Walk through the data a second time to find SOS markers and decode entropy data.
    _DecodeScanData(dataArray, frame, image, componentData, dcOnly);

    // 6. IDCT: dequantize and transform each 8x8 block to spatial domain, at the requested scale.
    var planes = _InverseDctAllComponents(frame, image.QuantTables, componentData, blockSizes);

    // 7. Assemble, upsample chroma, color convert. Every size below is the scaled one; a sample
    //    count rounds up the way the frame's own does.
    var isGrayscale = frame.Components.Length == 1;
    var width = _Scaled(frame.Width, scaleDenominator);
    var height = _Scaled(frame.Height, scaleDenominator);

    // One component's samples and the part of them the picture covers, padding blocks left in place.
    JpegPlaneAssembler.Plane Plane(int ci) {
      var comp = frame.Components[ci];
      var size = blockSizes[ci];
      var actualW = ((frame.Width * comp.HSamplingFactor + maxH - 1) / maxH * size + 7) / 8;
      var actualH = ((frame.Height * comp.VSamplingFactor + maxV - 1) / maxV * size + 7) / 8;
      return new(planes[ci], componentData[ci].WidthInBlocks * size, actualW, actualH);
    }

    // Four planes are ink, not colour. Taking the first three as luma and chroma and dropping the
    // fourth — which is what happened before — throws the black plate away.
    var rgbPixelData = frame.Components.Length == 4
      ? JpegPlaneAssembler.ToRgb([Plane(0), Plane(1), Plane(2), Plane(3)], JpegPlaneAssembler.Model.Ink, _AdobeTransform(image), width, height)
      : isGrayscale
        ? JpegPlaneAssembler.ToRgb([Plane(0)], JpegPlaneAssembler.Model.Grey, 0, width, height)
        : JpegPlaneAssembler.ToRgb([Plane(0), Plane(swapChroma ? 2 : 1), Plane(swapChroma ? 1 : 2)], JpegPlaneAssembler.Model.YCbCr, 0, width, height);

    return new JpegFile {
      Width = width,
      Height = height,
      IsGrayscale = isGrayscale,
      RgbPixelData = rgbPixelData,
      Process = frame.SofMarker switch {
        JpegMarker.SOF9 => JpegCodingProcess.ArithmeticSequential,
        JpegMarker.SOF10 => JpegCodingProcess.ArithmeticProgressive,
        _ => JpegCodingProcess.Huffman
      },

      // A reduced decode is a different picture from the stream it came from, and a writer handed
      // both would transcode the stream back to full size; only a full decode keeps it.
      RawJpegBytes = scaleDenominator == 1 ? dataArray : null
    };
  }

  /// <summary>Refuses, by name, the coding processes this decoder does not implement.</summary>
  /// <exception cref="NotSupportedException">The frame is hierarchical (SOF5-SOF7, SOF13-SOF15) or lossless arithmetic (SOF11).</exception>
  private static void _RefuseUnsupportedProcess(JpegFrameHeader frame) {
    if (frame.IsHierarchical)
      throw new NotSupportedException($"Hierarchical JPEG (SOF{frame.SofMarker - JpegMarker.SOF0}, differential frames) is not supported.");
    if (frame.IsLossless && frame.IsArithmetic)
      throw new NotSupportedException("Lossless JPEG with arithmetic coding (SOF11) is not supported: no encoder or decoder to check it against exists.");
  }

  /// <summary>Decodes a lossless frame to its picture.</summary>
  private static JpegFile _DecodeLossless(byte[] data, JpegImage image, int scaleDenominator) {
    var frame = image.Frame;
    var planes = JpegLosslessDecoder.Decode(data, frame);
    return JpegLosslessPicture.ToFile(planes, frame, image.MarkerSegments, scaleDenominator, data);
  }

  /// <summary>
  /// What an Adobe segment says was done to the four planes before they were stored.
  /// </summary>
  /// <remarks>
  /// The byte sits last in an APP14 segment beginning with the word Adobe. A file without one is
  /// taken as untransformed, which is what the specification's own fallback is.
  /// </remarks>
  private static int _AdobeTransform(JpegImage image) {
    foreach (var segment in image.MarkerSegments) {
      if (segment.Marker != JpegMarker.APP14 || segment.Data.Length < 12)
        continue;

      if (segment.Data[0] == 'A' && segment.Data[1] == 'd' && segment.Data[2] == 'o'
          && segment.Data[3] == 'b' && segment.Data[4] == 'e')
        return segment.Data[^1];
    }

    return JpegColorConverter.AdobeTransformNone;
  }

  /// <summary>Refuses a frame stating more blocks than its data has bits.</summary>
  /// <remarks>
  /// Every 8 x 8 block costs at least two bits of entropy-coded data, a DC difference and an end of
  /// block, so a whole file holds at most half as many blocks as it has bits. A file stating more has
  /// lost nearly all of its scan or never had one; believing it, a size field set to 65535 in a
  /// camera's 5 KB thumbnail had more than a gigabyte allocated for grey.
  /// <para>
  /// An arithmetic coder spends far less on a flat block — its two decisions are nearly certain — so
  /// there a block is allowed a quarter of a bit. That still keeps a few kilobytes from asking for
  /// gigabytes.
  /// </para>
  /// </remarks>
  private static void _RefuseSizeTheDataCannotHold(JpegFrameHeader frame, long dataLength) {
    var blocks = (long)((frame.Width + 7) / 8) * ((frame.Height + 7) / 8);
    if (blocks > Math.Max(dataLength * (frame.IsArithmetic ? 32 : 8), 1L << 16))
      throw new InvalidDataException($"A JPEG frame of {frame.Width} x {frame.Height} pixels does not fit in {dataLength} bytes.");
  }

  /// <summary>Decodes component samples with no colour model applied; optionally retains the native sampling grid.</summary>
  internal static ComponentPlanes DecodeToPlanes(ReadOnlySpan<byte> data, bool upsample = true) {
    if (data.Length < 2)
      throw new InvalidDataException("Data too small for a valid JPEG file.");

    if (data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("Invalid JPEG signature.");

    var dataArray = data.ToArray();
    var image = JpegMarkerParser.ParseAllMarkers(dataArray);
    var frame = image.Frame;

    if (frame.Width == 0 || frame.Height == 0)
      throw new InvalidDataException("JPEG frame has zero dimensions.");
    _RefuseUnsupportedProcess(frame);
    if (frame.IsLossless) {
      var lossless = JpegLosslessDecoder.Decode(dataArray, frame);
      return new(frame.Width, frame.Height, JpegLosslessPicture.ToBytePlanes(lossless, frame, upsample));
    }

    _RefuseSizeTheDataCannotHold(frame, data.Length);

    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    var componentData = new JpegComponentData[frame.Components.Length];
    for (var ci = 0; ci < frame.Components.Length; ++ci) {
      var comp = frame.Components[ci];
      var widthInBlocks = ((frame.Width * comp.HSamplingFactor + maxH - 1) / maxH + 7) / 8;
      var heightInBlocks = ((frame.Height * comp.VSamplingFactor + maxV - 1) / maxV + 7) / 8;

      var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
      var mcuW = mcuCols * comp.HSamplingFactor;
      var mcuH = mcuRows * comp.VSamplingFactor;
      if (mcuW > widthInBlocks) widthInBlocks = mcuW;
      if (mcuH > heightInBlocks) heightInBlocks = mcuH;

      componentData[ci] = JpegComponentData.Allocate(widthInBlocks, heightInBlocks);
    }

    image.ComponentData = componentData;
    _DecodeScanData(dataArray, frame, image, componentData, dcOnly: null);

    var planes = _InverseDctAllComponents(frame, image.QuantTables, componentData, Array.ConvertAll(frame.Components, _ => 8));
    var width = frame.Width;
    var height = frame.Height;
    var full = new byte[frame.Components.Length][];

    for (var i = 0; i < full.Length; ++i) {
      var compW = componentData[i].WidthInBlocks * 8;
      var compH = componentData[i].HeightInBlocks * 8;
      var actualW = (width * frame.Components[i].HSamplingFactor + maxH - 1) / maxH;
      var actualH = (height * frame.Components[i].VSamplingFactor + maxV - 1) / maxV;
      var plane = _CropPlane(planes[i], compW, compH, actualW, actualH);
      full[i] = !upsample || (actualW == width && actualH == height)
        ? plane
        : JpegColorConverter.Upsample(plane, actualW, actualH, width, height);
    }

    return new(width, height, full);
  }

  /// <summary>Decodes a JPEG to the coefficient level (no IDCT / color conversion).
  /// Used by lossless transcode to read coefficients and re-emit them.</summary>
  internal static JpegImage DecodeToCoefficients(byte[] data) {
    var image = JpegMarkerParser.ParseAllMarkers(data);
    var frame = image.Frame;

    if (frame.Width == 0 || frame.Height == 0)
      throw new InvalidDataException("JPEG frame has zero dimensions.");
    _RefuseUnsupportedProcess(frame);
    if (frame.IsLossless)
      throw new NotSupportedException("A lossless JPEG (SOF3) has samples, not DCT coefficients, and cannot be transcoded.");

    _RefuseSizeTheDataCannotHold(frame, data.Length);

    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      if (comp.HSamplingFactor > maxH) maxH = comp.HSamplingFactor;
      if (comp.VSamplingFactor > maxV) maxV = comp.VSamplingFactor;
    }

    var componentData = new JpegComponentData[frame.Components.Length];
    for (var ci = 0; ci < frame.Components.Length; ++ci) {
      var comp = frame.Components[ci];
      var mcuCols = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      var mcuRows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
      var widthInBlocks = mcuCols * comp.HSamplingFactor;
      var heightInBlocks = mcuRows * comp.VSamplingFactor;
      componentData[ci] = JpegComponentData.Allocate(widthInBlocks, heightInBlocks);
    }

    image.ComponentData = componentData;
    _DecodeScanData(data, frame, image, componentData, dcOnly: null);
    return image;
  }

  /// <summary>Walks through the raw JPEG data finding SOS markers and dispatching to
  /// the appropriate entropy decoder (baseline or progressive).</summary>
  /// <param name="dcOnly">
  /// Per component, whether only its DC coefficients will be used. A progressive file's AC scans of
  /// such components are then skipped instead of decoded; a baseline file carries DC and AC
  /// interleaved and is read through regardless.
  /// </param>
  private static void _DecodeScanData(
    byte[] data,
    JpegFrameHeader frame,
    JpegImage image,
    JpegComponentData[] componentData,
    bool[]? dcOnly
  ) {
    var pos = 2; // Skip SOI

    // The restart interval in force for the next scan. A DRI segment may come before any scan, and
    // libjpeg writes one before every scan when the interval is given in MCU rows, because a
    // non-interleaved scan has a different number of MCUs per row; taking one interval for the whole
    // file desynchronised every such scan at its first restart marker.
    var restartInterval = 0;

    // A progressive file's scans are gathered and decoded at the end, side by side where they can be.
    // An arithmetic-coded file's are decoded as they come: each is one adaptive coder run from start
    // to end, with nothing to gain from being gathered.
    var scans = frame.IsProgressive && !frame.IsArithmetic ? new List<JpegProgressiveScans.Scan>() : null;
    var conditioning = frame.IsArithmetic ? new JpegArithmeticConditioning() : null;

    while (pos < data.Length - 1) {
      if (data[pos] != 0xFF) {
        ++pos;
        continue;
      }

      // Skip fill bytes
      while (pos < data.Length - 1 && data[pos + 1] == 0xFF)
        ++pos;

      if (pos >= data.Length - 1)
        break;

      var marker = data[pos + 1];
      pos += 2;

      if (marker == JpegMarker.EOI)
        break;

      if (marker == JpegMarker.SOI || JpegMarker.IsRst(marker) || marker == 0x00)
        continue;

      if (pos + 1 >= data.Length)
        break;

      var segLen = (data[pos] << 8) | data[pos + 1];
      var segData = pos + 2;

      if (marker == JpegMarker.SOS) {
        // Parse the SOS header
        var scanHeader = JpegMarkerParser.ParseSos(data, segData);

        // Find the start of entropy data (right after the SOS segment)
        var entropyStart = JpegMarkerParser.FindSosData(data, pos);

        // Decode entropy data
        if (frame.IsProgressive && scanHeader.SpectralStart > 0 && _OnlyDcWanted(frame, scanHeader, dcOnly)) {
          // An AC scan contributes nothing to a DC-only picture.
        } else if (conditioning != null)
          JpegArithmeticDecoder.DecodeScan(data, entropyStart, frame, scanHeader, componentData, restartInterval, conditioning);
        else if (scans != null)
          scans.Add(new(entropyStart, scanHeader, (JpegHuffmanTable[])image.DcHuffmanTables.Clone(), (JpegHuffmanTable[])image.AcHuffmanTables.Clone(), restartInterval));
        else if (!JpegParallelBaseline.TryDecode(
                   data, entropyStart, frame, scanHeader,
                   image.DcHuffmanTables, image.AcHuffmanTables,
                   componentData, restartInterval))
          JpegBaselineDecoder.Decode(
            data, entropyStart, frame, scanHeader,
            image.DcHuffmanTables, image.AcHuffmanTables,
            componentData, restartInterval);

        // Skip past the entropy data to find the next marker
        var entropyEnd = JpegMarkerParser.FindEntropyEnd(data, entropyStart);
        pos = entropyEnd;
        continue;
      }

      // Handle DHT markers that may appear between SOS segments (progressive JPEGs
      // often interleave DHT markers between scans)
      if (marker == JpegMarker.DHT) {
        JpegMarkerParser._ParseDhtDirect(data, segData, segLen - 2, image.DcHuffmanTables, image.AcHuffmanTables);
      }

      if (marker == JpegMarker.DAC && conditioning != null)
        conditioning.Read(data, segData, segLen - 2);

      if (marker == JpegMarker.DRI && segLen >= 4 && segData + 1 < data.Length)
        restartInterval = (data[segData] << 8) | data[segData + 1];

      pos += segLen;
    }

    if (scans != null)
      JpegProgressiveScans.Decode(data, frame, scans, componentData);
  }

  /// <summary>Whether every component a scan carries is one whose AC coefficients go unused.</summary>
  private static bool _OnlyDcWanted(JpegFrameHeader frame, JpegScanHeader scan, bool[]? dcOnly) {
    if (dcOnly == null)
      return false;

    foreach (var (componentId, _, _) in scan.Components) {
      var index = Array.FindIndex(frame.Components, c => c.Id == componentId);
      if (index < 0 || !dcOnly[index])
        return false;
    }

    return true;
  }

  /// <summary>Runs inverse DCT on every block of every component, producing one spatial byte plane per component.</summary>
  /// <param name="blockSizes">Samples each component's blocks produce along an edge: 8 for full size, 4, 2 or 1 for a reduction.</param>
  /// <remarks>
  /// Block rows are independent of one another, so a large plane's are transformed in parallel. On
  /// a twenty-megapixel picture this is the larger half of the work after the entropy decoding,
  /// which has to stay sequential.
  /// </remarks>
  private static byte[][] _InverseDctAllComponents(
    JpegFrameHeader frame,
    JpegQuantTable[] quantTables,
    JpegComponentData[] componentData,
    int[] blockSizes
  ) {
    var planes = new byte[frame.Components.Length][];

    for (var ci = 0; ci < frame.Components.Length; ++ci) {
      var comp = frame.Components[ci];
      var compData = componentData[ci];
      var blockSize = blockSizes[ci];
      var qt = quantTables[comp.QuantTableId];
      if (qt == null)
        throw new InvalidDataException($"Missing quantization table {comp.QuantTableId} for component {comp.Id}.");

      var planeWidth = compData.WidthInBlocks * blockSize;
      var planeHeight = compData.HeightInBlocks * blockSize;
      var plane = new byte[planeWidth * planeHeight];
      var quant = qt.Values;

      var coefficients = compData.Coefficients;
      var blocksPerRow = compData.WidthInBlocks;
      var perBlock = compData.CoefficientsPerBlock;
      void TransformRow(int by) {
        for (var bx = 0; bx < blocksPerRow; ++bx) {
          var offset = by * blockSize * planeWidth + bx * blockSize;
          var block = coefficients.AsSpan((by * blocksPerRow + bx) * perBlock, perBlock);
          if (blockSize == 8)
            JpegDct.InverseDct(block, quant, plane, offset, planeWidth);
          else
            JpegScaledDct.InverseDct(blockSize, block, quant, plane, offset, planeWidth);
        }
      }

      // A reduced plane is too little work to be worth handing out: at an eighth a photograph's
      // blocks transform in a few milliseconds, less than waking the pool's threads costs, and a
      // caller decoding thumbnails already keeps every core busy with pictures of its own.
      if (!JpegParallel.Spread(plane.Length))
        for (var by = 0; by < compData.HeightInBlocks; ++by)
          TransformRow(by);
      else
        System.Threading.Tasks.Parallel.For(0, compData.HeightInBlocks, TransformRow);

      planes[ci] = plane;
    }

    return planes;
  }

  /// <summary>
  /// The edge of the square each of a component's blocks becomes, given the edge a full-resolution
  /// component's blocks become.
  /// </summary>
  /// <remarks>
  /// A component sampled at half the rate in both directions is decoded at twice the block edge of
  /// the others — 2 at an eighth, where luma gets 1 — so it arrives at the picture's own size and
  /// needs no upsampling. That is what libjpeg does too, and it matters: stretching a 7-sample chroma
  /// row to 13 by interpolation put colour fringes of fifteen levels along every edge of a thumbnail,
  /// where the reduced DCT gives the same colours as the full decode box-filtered. A component
  /// subsampled unevenly (4:2:2, 4:4:0) or beyond what a block can make up keeps the common edge and
  /// is upsampled as before.
  /// </remarks>
  private static int _ComponentBlockSize(JpegComponentInfo component, int maxH, int maxV, int blockSize) {
    if (component.HSamplingFactor <= 0 || component.VSamplingFactor <= 0
        || maxH % component.HSamplingFactor != 0 || maxV % component.VSamplingFactor != 0)
      return blockSize;

    var factor = maxH / component.HSamplingFactor;
    if (factor != maxV / component.VSamplingFactor || blockSize * factor > 8)
      return blockSize;

    return blockSize * factor;
  }

  /// <summary>A sample count divided by the scale, rounded up.</summary>
  private static int _Scaled(int samples, int scaleDenominator) => (samples + scaleDenominator - 1) / scaleDenominator;

  /// <summary>Crops a plane to the specified target dimensions (removes MCU-edge padding).</summary>
  private static byte[] _CropPlane(byte[] plane, int planeWidth, int planeHeight, int targetWidth, int targetHeight) {
    if (planeWidth == targetWidth && planeHeight == targetHeight)
      return plane;

    var cropped = new byte[targetWidth * targetHeight];
    var copyWidth = Math.Min(planeWidth, targetWidth);
    var copyHeight = Math.Min(planeHeight, targetHeight);

    for (var y = 0; y < copyHeight; ++y)
      Array.Copy(plane, y * planeWidth, cropped, y * targetWidth, copyWidth);

    return cropped;
  }
}
