using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vc1Rcv;

/// <summary>Writes Simple/Main profile VC-1 frames as a SMPTE 421M Annex L (RCV v2) bitstream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Vc1RcvWriter : IVideoContainerWriter<Vc1RcvWriter> {

  private const int _BITMAP_INFO_HEADER_SIZE = 40;
  private const int _MAX_RCV_FRAME_SIZE = 0x00FFFFFF;

  private static readonly CodecTag[] _ACCEPTED_CODECS = [
    CodecTag.FromCharacters("WMV3"),
    CodecTag.FromCharacters("WMV9"),
  ];

  private readonly MediaStreamInfo _stream;
  private readonly byte[] _structC;
  private readonly MemoryStream _body = new();
  private int _frameCount;
  private bool _finished;

  private Vc1RcvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    if (streams.Count != 1)
      throw new NotSupportedException($"VC-1 RCV carries exactly one video stream; {streams.Count} were supplied.");

    var stream = streams[0];
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Index != 0)
      throw new ArgumentException($"VC-1 RCV's only stream must have index 0, not {stream.Index}.", nameof(streams));

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException($"VC-1 RCV carries video only; stream 0 is {stream.Kind}.");

    if (!_AcceptsStream(stream))
      throw new NotSupportedException($"VC-1 RCV carries Simple/Main profile VC-1 (WMV3), not '{stream.Codec}'.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"VC-1 RCV requires positive frame dimensions; received {stream.Width}x{stream.Height}.");

    var structC = _ExtractStructC(stream.CodecPrivateData.Span);
    if (structC.Length < 4)
      throw new NotSupportedException(
        "VC-1 RCV requires the 4-byte STRUCT_C sequence header in CodecPrivateData (either raw or trailing a 40-byte BITMAPINFOHEADER).");

    this._stream = stream;
    this._structC = structC.ToArray();
  }

  public static string PrimaryExtension => ".rcv";
  public static string[] FileExtensions => [".rcv"];

  public static Vc1RcvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("VC-1 RCV writer has already been finished.");

    if (packet.StreamIndex != 0)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "VC-1 RCV has only stream 0.");

    if (packet.Data.Length > _MAX_RCV_FRAME_SIZE)
      throw new InvalidDataException($"VC-1 RCV v2 frames cannot exceed {_MAX_RCV_FRAME_SIZE} bytes; received {packet.Data.Length}.");

    Span<byte> frameHeader = stackalloc byte[8];
    var sizeAndFlags = (uint)packet.Data.Length | (packet.IsKeyFrame ? 0x80000000u : 0u);
    var timestampMs = this._ToMilliseconds(packet.PresentationTimestamp, this._frameCount);
    BinaryPrimitives.WriteUInt32LittleEndian(frameHeader[..4], sizeAndFlags);
    BinaryPrimitives.WriteUInt32LittleEndian(frameHeader[4..8], timestampMs);

    this._body.Write(frameHeader);
    this._body.Write(packet.Data.Span);
    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("VC-1 RCV writer has already been finished.");

    this._finished = true;

    var headerLength = 8 + this._structC.Length + 8 + 4 + 12;
    var header = new byte[headerLength];
    var span = header.AsSpan();

    var frameCountField = Math.Min(this._frameCount, Vc1RcvReader.UnknownFrameCount);
    span[0] = (byte)(frameCountField & 0xFF);
    span[1] = (byte)((frameCountField >> 8) & 0xFF);
    span[2] = (byte)((frameCountField >> 16) & 0xFF);
    span[3] = Vc1RcvReader.MarkerV2;

    BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], (uint)this._structC.Length);
    this._structC.CopyTo(span[8..]);

    var structAOffset = 8 + this._structC.Length;
    BinaryPrimitives.WriteUInt32LittleEndian(span[structAOffset..], (uint)this._stream.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(structAOffset + 4)..], (uint)this._stream.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(structAOffset + 8)..], Vc1RcvReader.StructBSizeMarker);

    // STRUCT_B: level/CBR/HRD_BUFFER (0 = unspecified), HRD_RATE = 0xFFFFFFFF, FRAMERATE (fps or 0xFFFFFFFF).
    var structBOffset = structAOffset + 12;
    BinaryPrimitives.WriteUInt32LittleEndian(span[structBOffset..], 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(structBOffset + 4)..], 0xFFFFFFFFu);

    uint fps = 0xFFFFFFFFu;
    if (this._stream.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 } rate)
      fps = (uint)Math.Max(1, Math.Round((double)rate.Numerator / rate.Denominator));
    BinaryPrimitives.WriteUInt32LittleEndian(span[(structBOffset + 8)..], fps);

    var result = new byte[header.Length + this._body.Length];
    header.CopyTo(result, 0);
    this._body.TryGetBuffer(out var bodySegment);
    bodySegment.AsSpan().CopyTo(result.AsSpan(header.Length));
    return result;
  }

  private uint _ToMilliseconds(long? pts, int frameIndex) {
    if (pts.HasValue && this._stream.TimeBase is { IsKnown: true, Numerator: > 0, Denominator: > 0 } tb) {
      var ms = pts.Value * 1000L * tb.Numerator / tb.Denominator;
      return (uint)Math.Clamp(ms, 0L, uint.MaxValue);
    }

    if (pts.HasValue && pts.Value >= 0)
      return (uint)Math.Min(pts.Value, uint.MaxValue);

    if (this._stream.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 } rate) {
      var ms = (long)frameIndex * 1000L * rate.Denominator / rate.Numerator;
      return (uint)Math.Clamp(ms, 0L, uint.MaxValue);
    }

    return (uint)(frameIndex * 40);
  }

  private static ReadOnlySpan<byte> _ExtractStructC(ReadOnlySpan<byte> privateData) {
    if (privateData.Length < 4)
      return [];

    if (privateData.Length > _BITMAP_INFO_HEADER_SIZE) {
      var declared = BinaryPrimitives.ReadUInt32LittleEndian(privateData);
      if (declared is >= _BITMAP_INFO_HEADER_SIZE and <= 0xFFFFu)
        return privateData[_BITMAP_INFO_HEADER_SIZE..];
    }

    return privateData;
  }

  private static bool _AcceptsStream(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_CODECS)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "V_MS/VFW/FOURCC/WMV3" or "WMV3";
  }
}
