using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the MPEG-1 intra-picture subset identified by Xing's XMPG FourCC.</summary>
/// <remarks>
/// FFmpeg's RIFF mapping identifies XMPG as MPEG-1 video. Historical vendor-specific framing and
/// pixel conversion have not been verified. See Codecs/Mpeg/Xmpg.md for the supported subset.
/// </remarks>
public sealed class XmpgVideoDecoder : IVideoCodecDecoder<XmpgVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("XMPG");
  private readonly MpegVideoDecoder _decoder = new();
  private readonly byte[] _sequenceHeader;
  private bool _sequenceKnown;
  private RawImage? _lastFrame;

  private XmpgVideoDecoder(byte[] sequenceHeader) => this._sequenceHeader = sequenceHeader;

  public static string CodecName => "Xing MPEG I-frame video (XMPG)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static XmpgVideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException($"XMPG cannot decode stream '{stream.Codec}'.");

    // Xing's files carry no sequence header in their packets: it sits once in the AVI stream's
    // strd chunk, which FFmpeg reads as the stream's extradata and the AVI reader hands over as
    // the stream's container data. Without it no picture size or quantiser matrix is known.
    return new(_SequenceHeaderIn(stream.ContainerPrivateData.Span));
  }

  /// <summary>The sequence header, up to the next start code, from the stream-level bytes; empty if none.</summary>
  private static byte[] _SequenceHeaderIn(ReadOnlySpan<byte> data) {
    for (var i = 0; i <= data.Length - 4; ++i) {
      if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1 || data[i + 3] != MpegStartCode.SequenceHeader)
        continue;

      var end = i + 4;
      while (end <= data.Length - 3 && !(data[end] == 0 && data[end + 1] == 0 && data[end + 2] == 1))
        ++end;
      return end <= data.Length - 3 ? data[i..end].ToArray() : data[i..].ToArray();
    }

    return [];
  }

  /// <summary>Returns a complete intra picture immediately; empty packets repeat the previous picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = this._lastFrame!;
      return frame != null;
    }

    var carriesSequence = _ValidatePicture(packet.Data.Span);
    if (!carriesSequence && !this._sequenceKnown && this._sequenceHeader.Length != 0)
      this._decoder.DecodePacket(this._sequenceHeader);
    this._sequenceKnown |= carriesSequence || this._sequenceHeader.Length != 0;
    this._decoder.DecodePacket(packet.Data.Span);
    frame = this._decoder.Flush().SingleOrDefault()
      ?? throw new InvalidDataException("XMPG packet contains no complete MPEG-1 intra picture.");
    this._lastFrame = frame;
    return true;
  }

  /// <summary>Intra pictures have no presentation reorder delay.</summary>
  public IEnumerable<RawImage> Flush() => [];

  /// <summary>Checks the packet holds exactly one MPEG-1 I-picture; says whether a sequence header precedes it.</summary>
  private static bool _ValidatePicture(ReadOnlySpan<byte> data) {
    var foundPicture = false;
    var foundSequence = false;
    for (var i = 0; i <= data.Length - 4; ++i) {
      if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
        continue;

      switch (data[i + 3]) {
        case MpegStartCode.Extension:
          throw new InvalidDataException("XMPG MPEG-2 extensions are outside the MPEG-1 intra-picture subset.");
        case MpegStartCode.SequenceHeader when foundPicture:
          throw new InvalidDataException("XMPG sequence header must precede the packet's picture.");
        case MpegStartCode.SequenceHeader:
          foundSequence = true;
          break;
        case MpegStartCode.Picture:
          if (foundPicture)
            throw new InvalidDataException("XMPG packet contains more than one picture.");
          if (data.Length - i < 6)
            throw new InvalidDataException("XMPG picture header is truncated.");
          var type = (data[i + 5] >> 3) & 7;
          if (type != MpegPictureDecoder.IntraCoded)
            throw new InvalidDataException($"XMPG requires picture_coding_type 1 (I), not {type}.");
          foundPicture = true;
          break;
      }

      i += 3;
    }

    if (!foundPicture)
      throw new InvalidDataException("XMPG packet contains no MPEG-1 picture start code.");
    return foundSequence;
  }
}
