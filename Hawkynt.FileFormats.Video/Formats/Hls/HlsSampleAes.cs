using System;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Hls;

/// <summary>
/// Undoes HLS SAMPLE-AES (Apple, <i>MPEG-2 Stream Encryption Format for HTTP Live Streaming</i>):
/// encryption applied inside the elementary streams of an MPEG-TS or packed audio segment rather
/// than over the whole segment.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's LGPL-2.1-or-later <c>libavformat/hls_sample_encryption.c</c>, and
/// deliberately byte-for-byte its result, which is what a file decrypted elsewhere is compared to:
/// <list type="bullet">
///   <item>H.264 (stream type <c>0xDB</c>): in every coded slice NAL unit (types 1 and 5) longer
///     than 48 bytes, the emulation-prevention bytes are removed, the first 32 bytes are left clear,
///     and from there one 16-byte block in every ten is AES-128-CBC encrypted, the chain carried
///     across the encrypted blocks of the NAL unit and restarted from the IV for each one. A final
///     block of 16 bytes or fewer is clear. The NAL unit is handed on without its emulation-prevention
///     bytes, as FFmpeg hands it on.</item>
///   <item>AAC in ADTS (<c>0xCF</c>), AC-3 (<c>0xC1</c>) and E-AC-3 (<c>0xC2</c>): in every frame
///     whose payload exceeds 31 bytes, everything after the header and a further 16 clear bytes is
///     encrypted in whole blocks, the trailing partial block clear, the chain carried from frame to
///     frame within a packet.</item>
/// </list>
/// The IV is the segment's, restarted for every packet.
/// </remarks>
internal static class HlsSampleAes {

  private const byte _ENCRYPTED_H264 = 0xDB;
  private const byte _ENCRYPTED_AAC = 0xCF;
  private const byte _ENCRYPTED_AC3 = 0xC1;
  private const byte _ENCRYPTED_EAC3 = 0xC2;

  /// <summary>The description of a stream once decrypted: the clear stream type and codec in place of the encrypted ones.</summary>
  internal static MediaStreamInfo ClearStream(MediaStreamInfo stream) {
    (uint Type, CodecTag Codec, MediaStreamKind Kind)? clear = stream.Handler.Value switch {
      _ENCRYPTED_H264 => (0x1B, CodecTag.FromCharacters("H264"), MediaStreamKind.Video),
      _ENCRYPTED_AAC => (0x0F, CodecTag.FromCharacters("mp4a"), MediaStreamKind.Audio),
      _ENCRYPTED_AC3 => (0x81, CodecTag.FromCharacters("ac-3"), MediaStreamKind.Audio),
      _ENCRYPTED_EAC3 => (0x87, CodecTag.FromCharacters("ec-3"), MediaStreamKind.Audio),
      _ => null,
    };
    if (clear is not var (type, codec, kind))
      return stream;

    var copy = StreamingMedia.Reindex(stream, stream.Index);
    return new() {
      Index = copy.Index,
      Kind = kind,
      Codec = codec,
      Handler = new(type),
      CodecId = copy.CodecId,
      TimeBase = copy.TimeBase,
      FrameRate = copy.FrameRate,
      Width = copy.Width,
      Height = copy.Height,
      SampleRate = copy.SampleRate,
      Channels = copy.Channels,
      CodecPrivateData = copy.CodecPrivateData,
      Language = copy.Language,
      Name = copy.Name,
    };
  }

  /// <summary>Decrypts one packet of a stream, or hands it back unchanged where the stream is not one SAMPLE-AES covers.</summary>
  internal static ReadOnlyMemory<byte> Decrypt(MediaStreamInfo stream, ReadOnlySpan<byte> packet, byte[] key, byte[] iv) {
    var type = stream.Handler.Value;
    var codec = stream.Codec;
    if (type is _ENCRYPTED_H264 or 0x1B || codec.EqualsIgnoringCase(CodecTag.FromCharacters("H264")))
      return _DecryptVideo(packet, key, iv);
    if (type is _ENCRYPTED_AAC or 0x0F || codec.EqualsIgnoringCase(CodecTag.FromCharacters("mp4a")))
      return _DecryptAudio(packet, key, iv, adts: true);
    if (type is _ENCRYPTED_AC3 or _ENCRYPTED_EAC3 or 0x81 or 0x87 || codec.EqualsIgnoringCase(CodecTag.FromCharacters("ac-3")) || codec.EqualsIgnoringCase(CodecTag.FromCharacters("ec-3")))
      return _DecryptAudio(packet, key, iv, adts: false);

    return packet.ToArray();
  }

  private static byte[] _DecryptVideo(ReadOnlySpan<byte> packet, byte[] key, byte[] iv) {
    using var aes = Aes.Create();
    aes.Key = key;
    var output = new byte[packet.Length];
    var written = 0;
    var at = 0;
    while (at < packet.Length) {
      var startCode = _StartCodeAt(packet, at);
      if (startCode == 0)
        break; // No start code where a NAL unit should begin: FFmpeg stops here too.

      var body = at + startCode;
      var end = body;
      while (end < packet.Length && _StartCodeAt(packet, end) == 0)
        ++end;

      packet.Slice(at, startCode).CopyTo(output.AsSpan(written));
      written += startCode;

      var nal = packet[body..end];
      var type = nal.Length > 0 ? nal[0] & 0x1F : -1;
      if (type is 1 or 5 && nal.Length > 48) {
        var unescaped = _RemoveEmulationPrevention(nal);
        _DecryptPattern(aes, unescaped, iv);
        unescaped.CopyTo(output.AsSpan(written));
        written += unescaped.Length;
      } else {
        nal.CopyTo(output.AsSpan(written));
        written += nal.Length;
      }

      at = end;
    }

    return output.AsSpan(0, written).ToArray();
  }

  /// <summary>One block in ten from byte 32 on, chained, the last block clear if it is not more than 16 bytes from the end.</summary>
  private static void _DecryptPattern(Aes aes, Span<byte> nal, byte[] iv) {
    Span<byte> chain = stackalloc byte[16];
    Span<byte> cipher = stackalloc byte[16];
    iv.CopyTo(chain);

    var at = 32;
    var remaining = nal.Length - 32;
    while (remaining > 0) {
      if (remaining > 16) {
        var block = nal.Slice(at, 16);
        block.CopyTo(cipher);
        aes.DecryptCbc(cipher, chain, block, PaddingMode.None);
        cipher.CopyTo(chain);
        at += 16;
        remaining -= 16;
      }

      var skip = Math.Min(144, remaining);
      at += skip;
      remaining -= skip;
    }
  }

  private static byte[] _DecryptAudio(ReadOnlySpan<byte> packet, byte[] key, byte[] iv, bool adts) {
    using var aes = Aes.Create();
    aes.Key = key;
    var output = packet.ToArray();
    var chain = (byte[])iv.Clone();

    var at = 0;
    while (at < output.Length - 1) {
      // Resynchronise on the next frame sync, as FFmpeg does.
      if (adts ? !(output[at] == 0xFF && (output[at + 1] & 0xF0) == 0xF0) : !(output[at] == 0x0B && output[at + 1] == 0x77)) {
        ++at;
        continue;
      }

      int header, length;
      if (adts) {
        if (at + 7 > output.Length)
          break;
        header = (output[at + 1] & 1) != 0 ? 7 : 9;
        length = (output[at + 3] & 3) << 11 | output[at + 4] << 3 | output[at + 5] >> 5;
      } else {
        header = 0;
        length = _Ac3FrameLength(output.AsSpan(at));
      }

      if (length < header || length <= 0 || length > output.Length - at)
        throw new System.IO.InvalidDataException($"SAMPLE-AES audio frame at offset {at} states {length} bytes, more than the packet holds.");

      if (length - header > 31) {
        var start = at + header + 16;
        var blocks = (length - header - 16) / 16;
        if (blocks > 0) {
          var span = output.AsSpan(start, blocks * 16);
          var nextChain = span[^16..].ToArray();
          aes.DecryptCbc(span, chain, span, PaddingMode.None);
          chain = nextChain;
        }
      }

      at += length;
    }

    return output;
  }

  private static int _Ac3FrameLength(ReadOnlySpan<byte> h) {
    if (h.Length < 7)
      return 0;

    var bsid = h[5] >> 3;
    if (bsid > 10)
      return (((h[2] & 7) << 8) | h[3]) * 2 + 2;

    int[,] words = {
      { 64, 69, 96 }, { 80, 87, 120 }, { 96, 104, 144 }, { 112, 121, 168 }, { 128, 139, 192 }, { 160, 174, 240 },
      { 192, 208, 288 }, { 224, 243, 336 }, { 256, 278, 384 }, { 320, 348, 480 }, { 384, 417, 576 }, { 448, 487, 672 },
      { 512, 557, 768 }, { 640, 696, 960 }, { 768, 835, 1152 }, { 896, 975, 1344 }, { 1024, 1114, 1536 }, { 1152, 1253, 1728 },
      { 1280, 1393, 1920 },
    };
    var rate = h[4] >> 6;
    var size = h[4] & 0x3F;
    if (rate == 3 || size >= 38)
      return 0;

    var count = words[size >> 1, rate] + (rate == 1 && (size & 1) != 0 ? 1 : 0);
    return count * 2;
  }

  private static int _StartCodeAt(ReadOnlySpan<byte> data, int at) {
    if (at + 4 <= data.Length && data[at] == 0 && data[at + 1] == 0 && data[at + 2] == 0 && data[at + 3] == 1)
      return 4;
    if (at + 3 <= data.Length && data[at] == 0 && data[at + 1] == 0 && data[at + 2] == 1)
      return 3;
    return 0;
  }

  /// <summary>Removes each <c>0x03</c> of an <c>00 00 03</c> sequence, as FFmpeg's <c>remove_scep_3_bytes</c> does.</summary>
  private static byte[] _RemoveEmulationPrevention(ReadOnlySpan<byte> nal) {
    var result = new byte[nal.Length];
    int i = 0, j = 0;
    while (i < nal.Length)
      if (nal.Length - i > 3 && nal[i] == 0 && nal[i + 1] == 0 && nal[i + 2] == 3) {
        result[j++] = nal[i++];
        result[j++] = nal[i++];
        ++i;
      } else
        result[j++] = nal[i++];

    return result.AsSpan(0, j).ToArray();
  }

  /// <summary>
  /// The inverse of <see cref="Decrypt"/> for H.264, used to build SAMPLE-AES segments: pattern-encrypts
  /// each long slice NAL unit, then puts emulation prevention back so the start codes stay unique.
  /// </summary>
  internal static byte[] EncryptVideo(ReadOnlySpan<byte> packet, byte[] key, byte[] iv) {
    using var aes = Aes.Create();
    aes.Key = key;
    using var output = new System.IO.MemoryStream();
    var at = 0;
    while (at < packet.Length) {
      var startCode = _StartCodeAt(packet, at);
      if (startCode == 0)
        throw new System.IO.InvalidDataException("SAMPLE-AES encryption needs Annex B H.264 packets.");

      var body = at + startCode;
      var end = body;
      while (end < packet.Length && _StartCodeAt(packet, end) == 0)
        ++end;

      output.Write(packet.Slice(at, startCode));
      // The NAL unit is encrypted as it stands in the byte stream, emulation prevention and all, and
      // escaped once more afterwards; decrypting removes only that second escaping.
      var nal = packet[body..end];
      var clear = nal.ToArray();
      if (nal.Length > 0 && (nal[0] & 0x1F) is 1 or 5 && clear.Length > 48) {
        Span<byte> chain = stackalloc byte[16];
        iv.CopyTo(chain);
        var position = 32;
        var remaining = clear.Length - 32;
        while (remaining > 0) {
          if (remaining > 16) {
            var block = clear.AsSpan(position, 16);
            aes.EncryptCbc(block, chain, block, PaddingMode.None);
            block.CopyTo(chain);
            position += 16;
            remaining -= 16;
          }

          var skip = Math.Min(144, remaining);
          position += skip;
          remaining -= skip;
        }

        output.Write(_AddEmulationPrevention(clear));
      } else
        output.Write(nal);

      at = end;
    }

    return output.ToArray();
  }

  private static byte[] _AddEmulationPrevention(ReadOnlySpan<byte> data) {
    using var output = new System.IO.MemoryStream(data.Length + data.Length / 64 + 4);
    var zeros = 0;
    foreach (var b in data) {
      if (zeros >= 2 && b <= 3) {
        output.WriteByte(3);
        zeros = 0;
      }

      output.WriteByte(b);
      zeros = b == 0 ? zeros + 1 : 0;
    }

    return output.ToArray();
  }
}
