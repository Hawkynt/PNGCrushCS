using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.H264;

namespace FileFormat.Codecs;

/// <summary>Infinity IMM5's packet envelope and fixed AVC parameter sets.</summary>
/// <remarks>Adapted from FFmpeg imm5.c, copyright (c) 2019 Paul B Mahol, LGPL-2.1-or-later.</remarks>
internal static class Imm5Packet {

  private const int _HEADER_SIZE = 24;
  private static readonly byte[][] _SequenceSets = [
    Convert.FromHexString("000000016742801EF40B0F88"),
    Convert.FromHexString("000000016742801EF40583E2"),
    Convert.FromHexString("000000016742801EF40581E880"),
    Convert.FromHexString("000000016742801EF40B04A2"),
    Convert.FromHexString("000000016742801EF405812880"),
    Convert.FromHexString("000000016742801EF405809220"),
    Convert.FromHexString("000000016742001E9A740B0FC8"),
    Convert.FromHexString("000000016742001E9A740583F2"),
    Convert.FromHexString("000000016742001E9A740581EC80"),
    Convert.FromHexString("000000016742001E9A740B04B2"),
    Convert.FromHexString("000000016742001E9A7405812C80"),
    Convert.FromHexString("000000016742001E9A7405809320"),
  ];
  private static readonly byte[] _Type2PictureSet = Convert.FromHexString("0000000168DE3C80");
  private static readonly byte[] _OtherPictureSet = Convert.FromHexString("0000000168CE3228");

  internal static byte FixedIndex(int width, int height) => (width, height) switch {
    (352, 240) => 1,
    (704, 240) => 2,
    (704, 480) => 3,
    (352, 288) => 4,
    (704, 288) => 5,
    (704, 576) => 6,
    _ => 0,
  };

  internal static H264SequenceParameterSet Sequence(byte index)
    => H264SequenceParameterSet.Parse(_SequenceSets[index - 1].AsSpan(5));

  internal static H264PictureParameterSet Picture(byte type)
    => H264PictureParameterSet.Parse((type == 2 ? _Type2PictureSet : _OtherPictureSet).AsSpan(5));

  internal static ReadOnlyMemory<byte> Unwrap(ReadOnlyMemory<byte> packet, out bool hevc) {
    hevc = false;
    var data = packet.Span;
    if (data.IsEmpty || H264NalReader.LooksLikeAnnexB(data))
      return packet;
    if (data.Length <= _HEADER_SIZE || data[8] > 1)
      throw new InvalidDataException("Invalid or truncated IMM5 packet envelope.");

    var length = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (length == 0 || length > (uint)(data.Length - _HEADER_SIZE))
      throw new InvalidDataException("IMM5 payload length exceeds the packet or is empty.");

    var type = data[1];
    hevc = type == 10;
    var index = data[10];
    if (!hevc)
      index = index switch { 17 => 4, 18 => 5, _ => index };

    // FFmpeg uses the declared length only for the fixed-table branch. Its in-band path
    // passes the remaining packet through, including any Annex B trailing zero bytes.
    var fixedTable = !hevc && index is >= 1 and <= 12;
    var payload = fixedTable ? packet.Slice(_HEADER_SIZE, (int)length) : packet[_HEADER_SIZE..];
    if (!H264NalReader.LooksLikeAnnexB(payload.Span))
      throw new InvalidDataException($"IMM5 parameter-set index {index} has no Annex B payload.");
    if (!fixedTable)
      return payload;

    var sequence = _SequenceSets[index - 1];
    var picture = type == 2 ? _Type2PictureSet : _OtherPictureSet;
    var result = new byte[checked(sequence.Length + picture.Length + payload.Length)];
    sequence.CopyTo(result, 0);
    picture.CopyTo(result, sequence.Length);
    payload.Span.CopyTo(result.AsSpan(sequence.Length + picture.Length));
    return result;
  }

  internal static byte[] Wrap(ReadOnlySpan<byte> payload, byte type, byte index) {
    var packet = new byte[checked(_HEADER_SIZE + payload.Length)];
    packet[1] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)payload.Length);
    packet[10] = index;
    payload.CopyTo(packet.AsSpan(_HEADER_SIZE));
    return packet;
  }
}
