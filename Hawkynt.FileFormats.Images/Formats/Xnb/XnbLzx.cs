using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Xnb;

/// <summary>
/// Undoes XMemCompress, the LZX framing XNA uses for compressed XNB content.
/// </summary>
/// <remarks>
/// The packed data is a run of frames. A frame starting with 0xFF gives a big-endian 16-bit output
/// size and a 16-bit packed size; any other frame gives only the packed size (two big-endian bytes)
/// and produces 32 768 bytes. A zero size ends the run. The packed bytes of all frames form one LZX
/// stream with a 64 KiB window, its x86-call header read once and each frame starting on a 16-bit
/// boundary — the cabinet arrangement of LZX, which CompressionWorkbench's decoder implements.
/// Framing from Microsoft's XNB format document and xnbcli (LGPL-3.0).
/// </remarks>
internal static class XnbLzx {

  /// <summary>XNA compresses with a 64 KiB LZX window.</summary>
  internal const int WindowBits = 16;

  /// <summary>The output size of a frame whose header gives no size of its own.</summary>
  internal const int DefaultFrameSize = 0x8000;

  public static byte[] Decompress(ReadOnlySpan<byte> packed, int size) {
#if CW_SIBLING
    using var stream = new MemoryStream();
    var frames = new System.Collections.Generic.List<int>();
    var at = 0;
    var total = 0L;
    while (at < packed.Length && total < size) {
      int frameSize, blockSize;
      if (packed[at] == 0xFF) {
        if (at + 5 > packed.Length)
          throw new InvalidDataException("An XNB LZX frame header is truncated.");

        frameSize = BinaryPrimitives.ReadUInt16BigEndian(packed[(at + 1)..]);
        blockSize = BinaryPrimitives.ReadUInt16BigEndian(packed[(at + 3)..]);
        at += 5;
      } else {
        if (at + 2 > packed.Length)
          throw new InvalidDataException("An XNB LZX frame header is truncated.");

        blockSize = BinaryPrimitives.ReadUInt16BigEndian(packed[at..]);
        frameSize = DefaultFrameSize;
        at += 2;
      }

      if (blockSize == 0 || frameSize == 0)
        break;
      if (blockSize > packed.Length - at)
        throw new InvalidDataException($"An XNB LZX frame claims {blockSize} packed bytes but only {packed.Length - at} remain.");

      stream.Write(packed.Slice(at, blockSize));
      at += blockSize;
      frames.Add((int)Math.Min(frameSize, size - total));
      total += frameSize;
    }

    if (total < size)
      throw new InvalidDataException($"The XNB LZX frames produce {total} bytes where {size} were expected.");

    stream.Position = 0;
    var decoder = new Compression.Core.Dictionary.Lzx.LzxDecompressor(stream, WindowBits, false, Compression.Core.Dictionary.Lzx.LzxStreamFormat.Cab);
    var output = new byte[size];
    var written = 0;
    foreach (var frame in frames) {
      var part = decoder.Decompress(frame);
      part.CopyTo(output, written);
      written += part.Length;
    }

    return output;
#else
    throw new NotSupportedException("LZX-compressed XNB content needs the CompressionWorkbench sibling checkout at build time.");
#endif
  }
}
