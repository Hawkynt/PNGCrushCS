using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Av1AnnexB;

/// <summary>Writes AV1 low-overhead OBU temporal-unit packets as an AV1 Annex B length-delimited bitstream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Av1AnnexBWriter : IVideoContainerWriter<Av1AnnexBWriter> {

  private static readonly byte[] _ANNEX_B_TEMPORAL_DELIMITER = [0x10];

  private readonly ElementaryStreamMuxer _muxer;

  private Av1AnnexBWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "AV1 Annex B bitstream",
      static stream => stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("av01"))
        || stream.CodecId is "av1" or "V_AV1");

  public static string PrimaryExtension => ".av1";
  public static string[] FileExtensions => [".av1", ".obu"];

  public static Av1AnnexBWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("An AV1 Annex B temporal-unit packet cannot be empty.");

    var annexBTemporalUnit = _FrameAsAnnexBTemporalUnit(packet.Data.Span);
    this._muxer.WritePacket(packet with { Data = annexBTemporalUnit });
  }

  public byte[] Finish() => this._muxer.Finish();

  private static byte[] _FrameAsAnnexBTemporalUnit(ReadOnlySpan<byte> lowOverhead) {
    var obus = new List<(int Type, byte[] RawObu)>();
    var pos = 0;
    var hasDelimiter = false;

    while (pos < lowOverhead.Length) {
      var hdr = lowOverhead[pos++];
      if ((hdr & 0x81) != 0)
        throw new InvalidDataException($"AV1 OBU at byte {pos - 1} has invalid forbidden/reserved bits.");

      var type = (hdr >> 3) & 0x0F;
      var hasExt = (hdr & 0x04) != 0;
      var hasSize = (hdr & 0x02) != 0;
      byte ext = 0;
      if (hasExt) {
        if (pos >= lowOverhead.Length)
          throw new InvalidDataException("AV1 OBU is truncated before its extension header.");
        ext = lowOverhead[pos++];
      }

      uint payloadSize;
      if (hasSize) {
        if (!Av1AnnexBReader.TryReadLeb128(lowOverhead, ref pos, out payloadSize))
          throw new InvalidDataException("AV1 OBU has a truncated or malformed LEB128 obu_size.");
      } else {
        payloadSize = (uint)(lowOverhead.Length - pos);
      }

      if (payloadSize > (uint)(lowOverhead.Length - pos))
        throw new InvalidDataException($"AV1 OBU payload size {payloadSize} exceeds remaining {lowOverhead.Length - pos} bytes.");

      if (type == Av1AnnexBReader.ObuTemporalDelimiter)
        hasDelimiter = true;

      var annexBHdr = (byte)(hdr & ~0x02);
      var rawObu = new byte[(hasExt ? 2 : 1) + (int)payloadSize];
      rawObu[0] = annexBHdr;
      if (hasExt)
        rawObu[1] = ext;
      if (payloadSize > 0)
        lowOverhead.Slice(pos, (int)payloadSize).CopyTo(rawObu.AsSpan(hasExt ? 2 : 1));

      obus.Add((type, rawObu));
      pos += (int)payloadSize;
    }

    if (obus.Count == 0)
      throw new InvalidDataException("An AV1 Annex B temporal-unit packet must contain at least one OBU.");

    // Pack all OBUs of the temporal unit into frame unit(s) prefixed by LEB128 lengths.
    using var tuBody = new MemoryStream(lowOverhead.Length + 16);
    using var fuBody = new MemoryStream(lowOverhead.Length + 16);
    Span<byte> leb = stackalloc byte[8];

    if (!hasDelimiter) {
      var dl = Av1AnnexBReader.WriteLeb128(leb, (uint)_ANNEX_B_TEMPORAL_DELIMITER.Length);
      fuBody.Write(leb[..dl]);
      fuBody.Write(_ANNEX_B_TEMPORAL_DELIMITER);
    }

    var sawFrameInUnit = false;
    foreach (var (type, rawObu) in obus) {
      // Per AV1 Annex B, a subsequent FRAME or FRAME_HEADER starts a new frame unit within the temporal unit.
      if (sawFrameInUnit && type is Av1AnnexBReader.ObuFrame or Av1AnnexBReader.ObuFrameHeader) {
        _FlushFrameUnit(tuBody, fuBody, leb);
        sawFrameInUnit = false;
      }

      var ol = Av1AnnexBReader.WriteLeb128(leb, (uint)rawObu.Length);
      fuBody.Write(leb[..ol]);
      fuBody.Write(rawObu);

      if (type is Av1AnnexBReader.ObuFrame or Av1AnnexBReader.ObuFrameHeader or Av1AnnexBReader.ObuTileGroup)
        sawFrameInUnit = true;
    }

    if (fuBody.Length > 0)
      _FlushFrameUnit(tuBody, fuBody, leb);

    tuBody.TryGetBuffer(out var tuSeg);
    var tuLenBytes = Av1AnnexBReader.WriteLeb128(leb, (uint)tuSeg.Count);
    var result = new byte[tuLenBytes + tuSeg.Count];
    leb[..tuLenBytes].CopyTo(result);
    tuSeg.AsSpan().CopyTo(result.AsSpan(tuLenBytes));
    return result;
  }

  private static void _FlushFrameUnit(MemoryStream tuBody, MemoryStream fuBody, Span<byte> leb) {
    fuBody.TryGetBuffer(out var fuSeg);
    var fl = Av1AnnexBReader.WriteLeb128(leb, (uint)fuSeg.Count);
    tuBody.Write(leb[..fl]);
    tuBody.Write(fuSeg.AsSpan());
    fuBody.SetLength(0);
  }
}
