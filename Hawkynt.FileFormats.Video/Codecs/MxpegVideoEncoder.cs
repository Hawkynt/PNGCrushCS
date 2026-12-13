using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Writes baseline 4:2:0 JPEG key frames and MXM-masked updates of changed quantised tiles.</summary>
/// <remarks>Lossy JPEG at quality 85. Independent FFmpeg verification is pending.</remarks>
public sealed class MxpegVideoEncoder : IVideoCodecEncoder<MxpegVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private JpegImage? _previous;
  private int _sinceKey;

  private MxpegVideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is <= 0 or > 65535 ||
      stream.Height is <= 0 or > 65535 || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("MxPEG requires a video stream with valid baseline JPEG dimensions.");
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "mxpeg",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 24, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => MxpegVideoDecoder.CodecName;
  public static CodecTag Codec => MxpegVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => MxpegVideoDecoder.Accepts(stream);
  public static MxpegVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MxPEG input does not match the encoder's dimensions or is truncated.");

    var current = JpegManagedEncoder.BuildImage(frame.ToRgb24(), frame.Width, frame.Height, 85,
      JpegMode.Baseline, JpegSubsampling.Chroma420, isGrayscale: false);
    var full = JpegCoefficientWriter.Write(current, JpegMode.Baseline, optimizeHuffman: false, stripMetadata: true);
    var key = this._previous == null || this._sinceKey >= 29;
    var bytes = full;
    if (!key) {
      var delta = _Delta(current, this._previous!);
      if (delta != null && delta.Length < full.Length)
        bytes = delta;
      else
        key = true;
    }

    this._previous = current;
    this._sinceKey = key ? 0 : this._sinceKey + 1;
    packet = new(this._stream.Index, bytes, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: key);
    return true;
  }

  private static byte[]? _Delta(JpegImage current, JpegImage previous) {
    var cols = (current.Frame.Width + 15) / 16;
    var rows = (current.Frame.Height + 15) / 16;
    var count = cols * rows;
    var maskLength = (count + 7) / 8;
    if (maskLength > ushort.MaxValue - 14)
      return null;

    var mxm = new byte[12 + maskLength];
    "MXM"u8.CopyTo(mxm);
    BinaryPrimitives.WriteUInt16LittleEndian(mxm.AsSpan(4), (ushort)cols);
    BinaryPrimitives.WriteUInt16LittleEndian(mxm.AsSpan(6), (ushort)rows);

    var changed = 0;
    for (var tile = 0; tile < count; ++tile) {
      if (!_Changed(current, previous, tile % cols, tile / cols))
        continue;
      mxm[12 + (tile >> 3)] |= (byte)(128 >> (tile & 7));
      ++changed;
    }
    if (changed == count)
      return null;

    using var output = new MemoryStream();
    JpegMarkerWriter.WriteSoi(output);
    JpegMarkerWriter.WriteMarkerSegment(output, new() { Marker = JpegMarker.COM, Data = mxm });
    var scan = new JpegScanHeader {
      Components = [(current.Frame.Components[0].Id, (byte)0, (byte)0),
        (current.Frame.Components[1].Id, (byte)1, (byte)1),
        (current.Frame.Components[2].Id, (byte)1, (byte)1)],
      SpectralStart = 0, SpectralEnd = 63,
    };
    JpegMarkerWriter.WriteSos(output, scan);
    var writer = new JpegBitWriter(output);
    var dc = new[] {
      _Table(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues),
      _Table(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues),
    };
    var ac = new[] {
      _Table(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues),
      _Table(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues),
    };
    var predictors = new int[3];
    for (var tile = 0; tile < count; ++tile) {
      if ((mxm[12 + (tile >> 3)] & (128 >> (tile & 7))) == 0)
        continue;
      for (var ci = 0; ci < 3; ++ci) {
        var factor = ci == 0 ? 2 : 1;
        var table = ci == 0 ? 0 : 1;
        for (var y = 0; y < factor; ++y)
          for (var x = 0; x < factor; ++x) {
            var coefficients = current.ComponentData[ci].Blocks[tile / cols * factor + y][tile % cols * factor + x].Coefficients;
            JpegHuffmanEncoder.EncodeDc(writer, dc[table], coefficients[0] - predictors[ci]);
            predictors[ci] = coefficients[0];
            JpegHuffmanEncoder.EncodeAcBlock(writer, ac[table], coefficients, 1, 63);
          }
      }
    }
    writer.FlushBits();
    JpegMarkerWriter.WriteEoi(output);
    return output.ToArray();
  }

  private static JpegHuffmanTable _Table(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = bits, Values = values };
    table.BuildTables();
    return table;
  }

  private static bool _Changed(JpegImage current, JpegImage previous, int tileX, int tileY) {
    for (var ci = 0; ci < 3; ++ci) {
      var factor = ci == 0 ? 2 : 1;
      for (var y = 0; y < factor; ++y)
        for (var x = 0; x < factor; ++x) {
          var bx = tileX * factor + x;
          var by = tileY * factor + y;
          if (!current.ComponentData[ci].Blocks[by][bx].Coefficients.AsSpan()
            .SequenceEqual(previous.ComponentData[ci].Blocks[by][bx].Coefficients))
            return true;
        }
    }
    return false;
  }
}
