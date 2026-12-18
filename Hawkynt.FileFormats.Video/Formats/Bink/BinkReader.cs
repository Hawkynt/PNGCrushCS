using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Bink;

/// <summary>
/// Reads the Bink header, its audio-track tables and its frame index, and walks the frames.
/// </summary>
/// <remarks>
/// <b>Sources.</b> Converted from FFmpeg's <c>libavformat/bink.c</c> (Peter Ross, Daniel Verkamp;
/// LGPL-2.1-or-later — see <c>THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>), which is what settles the
/// points MultimediaWiki's "Bink Container" page leaves open: the per-track words are the maximum decoded
/// size, then rate and flags, then id; <c>BIKk</c> and <c>KB2i</c> onwards insert one extra word after the
/// track count; the last frame ends where the header's file size says the file ends, not at the index's
/// extra entry; and an audio chunk shorter than four bytes is no packet at all.
/// <para/>
/// <b>Layout (all little-endian).</b>
/// <code>
///  0  signature  'BIK' + b f g h i k, or 'KB2' + a..n
///  4  file size minus 8
///  8  frame count (at most 1,000,000)
/// 12  largest frame
/// 16  a second frame-count word (not always one: necrovision_credits.bik states 7511 for 189 frames)
/// 20  width, 24 height (FFmpeg's probe: 1..7680 and 1..4800)
/// 28  frame-rate dividend, 32 divisor (neither zero)
/// 36  video flags: bit 20 alpha plane, bit 17 grayscale, bits 28-31 display scaling
/// 40  audio track count (at most 256)
/// 44  BIKk / KB2i+: one undocumented word
///     per track: maximum decoded size (u32)
///     per track: sample rate (u16), flags (u16: 0x1000 DCT, 0x2000 stereo, 0x4000 16-bit)
///     per track: track id (u32)
///     frame count + 1 offsets (u32, bit 0 = key frame), absolute from the header's start
/// </code>
/// <b>Truncation.</b> A file cut short keeps every frame that is whole: the index is read in full (it
/// sits before any frame), packets stop at the first frame that runs past the end, and
/// <see cref="BinkContainer.IsTruncated"/> says so. Every size is checked against the bytes present
/// before anything is allocated for it.
/// </remarks>
internal static class BinkReader {

  internal const ushort AUDIO_FLAG_DCT = 0x1000;
  internal const ushort AUDIO_FLAG_STEREO = 0x2000;

  private const int _HEADER_LENGTH = 44;
  private const int _SMUSH_BLOCK = 512;
  private const uint _MAXIMUM_FRAMES = 1_000_000;
  private const int _MAXIMUM_TRACKS = 256;
  private const int _MAXIMUM_WIDTH = 7680;
  private const int _MAXIMUM_HEIGHT = 4800;

  /// <summary>FFmpeg's probe: the signature and revision, a non-zero frame count, a picture within its
  /// limits and a frame rate with neither half zero.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> header) {
    if (header.Length < 36)
      return false;

    var isBink1 = header[0] == 'B' && header[1] == 'I' && header[2] == 'K' && header[3] is (byte)'b' or (byte)'f' or (byte)'g' or (byte)'h' or (byte)'i' or (byte)'k';
    var isBink2 = header[0] == 'K' && header[1] == 'B' && header[2] == '2' && header[3] is >= (byte)'a' and <= (byte)'n';
    if (!isBink1 && !isBink2)
      return false;

    var width = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
    return BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) > 0
      && width is > 0 and <= _MAXIMUM_WIDTH
      && height is > 0 and <= _MAXIMUM_HEIGHT
      && BinaryPrimitives.ReadUInt32LittleEndian(header[28..]) > 0
      && BinaryPrimitives.ReadUInt32LittleEndian(header[32..]) > 0;
  }

  internal static BinkContainer Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    var baseOffset = 0;
    if (span.Length >= 4 && span[..4].SequenceEqual("SMUS"u8)) {
      // Some executables wrap the file in 512-byte SMUSH blocks; FFmpeg skips whole blocks until one
      // starts with "BIK".
      do
        baseOffset += _SMUSH_BLOCK;
      while (baseOffset + 4 <= span.Length && !span.Slice(baseOffset, 3).SequenceEqual("BIK"u8));
      if (baseOffset + 4 > span.Length)
        throw new InvalidDataException("A SMUSH-wrapped file holds no Bink header.");
    }

    var header = span[baseOffset..];
    if (header.Length < _HEADER_LENGTH || !LooksLikeHeader(header))
      throw new NotSupportedException(
        "The file does not open with a Bink header (\"BIK\" + b/f/g/h/i/k or \"KB2\" + a..n, a frame "
        + "count, a picture of at most 7680x4800 and a frame rate). This is not a Bink file.");

    var signature = BinaryPrimitives.ReadUInt32LittleEndian(header);
    var fileSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) + 8;
    var frameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
    var largestFrame = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
    var secondFrameCount = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
    var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
    var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
    var rateDividend = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
    var rateDivisor = BinaryPrimitives.ReadUInt32LittleEndian(header[32..]);
    var videoFlags = BinaryPrimitives.ReadUInt32LittleEndian(header[36..]);
    var trackCount = BinaryPrimitives.ReadUInt32LittleEndian(header[40..]);

    if (frameCount > _MAXIMUM_FRAMES)
      throw new InvalidDataException($"A Bink header states {frameCount} frames, more than the 1,000,000 FFmpeg accepts.");
    if (largestFrame > fileSize)
      throw new InvalidDataException("A Bink header states a largest frame bigger than the whole file.");
    if (trackCount > _MAXIMUM_TRACKS)
      throw new InvalidDataException($"A Bink header states {trackCount} audio tracks, more than 256.");

    var revision = (char)(signature >> 24);
    var isBink2 = header[0] == 'K';
    var hasExtraWord = (!isBink2 && revision == 'k') || (isBink2 && revision >= 'i');
    var at = (long)_HEADER_LENGTH;
    uint? extraWord = null;
    var tracks = (int)trackCount;
    var tablesLength = (hasExtraWord ? 4L : 0) + tracks * 12L + (frameCount + 1L) * 4;
    if (at + tablesLength > header.Length)
      throw new InvalidDataException(
        $"A Bink header states {tracks} audio tracks and {frameCount} frames, whose tables run past the "
        + $"file's {header.Length} bytes.");

    if (hasExtraWord) {
      extraWord = BinaryPrimitives.ReadUInt32LittleEndian(header[(int)at..]);
      at += 4;
    }

    var maximumSizes = new uint[tracks];
    var sampleRates = new ushort[tracks];
    var audioFlags = new ushort[tracks];
    var trackIds = new uint[tracks];
    for (var t = 0; t < tracks; ++t, at += 4)
      maximumSizes[t] = BinaryPrimitives.ReadUInt32LittleEndian(header[(int)at..]);
    for (var t = 0; t < tracks; ++t, at += 4) {
      sampleRates[t] = BinaryPrimitives.ReadUInt16LittleEndian(header[(int)at..]);
      audioFlags[t] = BinaryPrimitives.ReadUInt16LittleEndian(header[(int)(at + 2)..]);
    }
    for (var t = 0; t < tracks; ++t, at += 4)
      trackIds[t] = BinaryPrimitives.ReadUInt32LittleEndian(header[(int)at..]);

    var frames = (int)frameCount;
    var offsets = new long[frames];
    var lengths = new long[frames];
    var keyFrames = new bool[frames];
    var next = BinaryPrimitives.ReadUInt32LittleEndian(header[(int)at..]);
    var nextIsKey = true;
    for (var i = 0; i < frames; ++i) {
      var position = next & ~1u;
      var isKey = nextIsKey;
      long end;
      if (i == frames - 1) {
        end = fileSize;
      } else {
        next = BinaryPrimitives.ReadUInt32LittleEndian(header[(int)(at + 4 * (i + 1))..]);
        nextIsKey = (next & 1) != 0;
        end = next & ~1u;
      }

      if (end <= position)
        throw new InvalidDataException($"The Bink frame index places frame {i + 1} at or before frame {i}.");

      offsets[i] = baseOffset + (long)position;
      lengths[i] = end - position;
      keyFrames[i] = isKey;
    }

    var truncated = frames > 0 && offsets[^1] + lengths[^1] > span.Length;

    return new() {
      Data = data,
      BaseOffset = baseOffset,
      Signature = signature,
      Width = width,
      Height = height,
      FrameRate = new(rateDividend, rateDivisor),
      VideoFlags = videoFlags,
      SecondFrameCountWord = secondFrameCount,
      ExtraHeaderWord = extraWord,
      AudioMaximumSizes = maximumSizes,
      AudioSampleRates = sampleRates,
      AudioFlags = audioFlags,
      AudioTrackIds = trackIds,
      FrameOffsets = offsets,
      FrameLengths = lengths,
      FrameKeyFrames = keyFrames,
      IsTruncated = truncated,
    };
  }

  /// <summary>Walks every whole frame: one packet per audio track that has one, then the video
  /// packet.</summary>
  internal static IEnumerable<CodedPacket> ReadPackets(BinkContainer container) {
    var data = container.Data;
    var tracks = container.AudioSampleRates.Length;
    var audioPosition = new long[tracks];

    for (var i = 0; i < container.FrameOffsets.Length; ++i) {
      var offset = container.FrameOffsets[i];
      var length = container.FrameLengths[i];
      if (offset + length > data.Length)
        yield break;

      var frame = data.Slice((int)offset, (int)length);
      var at = 0;
      for (var t = 0; t < tracks; ++t) {
        if (at + 4 > frame.Length)
          throw new InvalidDataException($"Bink frame {i} has no room for audio track {t}'s length word.");

        var size = BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[at..]);
        if (size + 4L > frame.Length - at)
          throw new InvalidDataException(
            $"Bink frame {i}'s audio track {t} states {size} bytes, more than the {frame.Length - at - 4} left in the frame.");

        at += 4;
        if (size >= 4) {
          var payload = frame.Slice(at, (int)size);
          var channels = (container.AudioFlags[t] & AUDIO_FLAG_STEREO) != 0 ? 2 : 1;
          var samples = BinaryPrimitives.ReadUInt32LittleEndian(payload.Span) / (2 * channels);
          yield return new(
            StreamIndex: 1 + t,
            Data: payload,
            PresentationTimestamp: audioPosition[t],
            Duration: samples,
            IsKeyFrame: true);
          audioPosition[t] += samples;
        }

        at += (int)size;
      }

      yield return new(
        StreamIndex: 0,
        Data: frame[at..],
        PresentationTimestamp: i,
        DecodeTimestamp: i,
        Duration: 1,
        IsKeyFrame: container.FrameKeyFrames[i]);
    }
  }
}
