using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Bink;

/// <summary>
/// A RAD Bink file (<c>.bik</c>, <c>.bk2</c>) — Bink 1 (<c>BIKb</c> to <c>BIKk</c>) or Bink 2
/// (<c>KB2a</c> to <c>KB2n</c>) — taken apart into its video stream, its Bink Audio tracks and its frames.
/// </summary>
/// <remarks>
/// A fixed header states the picture, the frame rate, the video flags and the audio tracks; a table of
/// absolute frame offsets follows, one more entry than there are frames, whose bit zero marks a key
/// frame. Each frame holds, for every audio track in header order, a 32-bit length and that many bytes
/// of Bink Audio, and then the video packet takes the rest. See <see cref="BinkReader"/> for the layout
/// and its sources, and <see cref="BinkWriter"/> for the packet-copy muxer.
/// <para/>
/// <b>What travels where.</b> The video stream's codec tag is the file's own four-byte signature, so a
/// decoder can see the revision letter; its <see cref="MediaStreamInfo.CodecPrivateData"/> is the 32-bit
/// video-flags word (alpha plane, grayscale, the display-scaling nibble), which is what FFmpeg hands its
/// decoder as extradata too. The header words a decoder has no use for but a faithful remux needs — the
/// second frame-count word and, from <c>BIKk</c> and <c>KB2i</c> on, one more undocumented word — go in
/// the video stream's <see cref="MediaStreamInfo.ContainerPrivateData"/>. Each audio track carries its
/// decoder-relevant identity (sample rate, channels, DCT or RDFT) as ordinary stream fields, the file
/// signature as private data the way FFmpeg passes it to <c>binkaudio</c>, and its own header words —
/// maximum decoded size, flags and track id — as container private data.
/// <para/>
/// <b>Audio is carried, not decoded.</b> This package has no Bink Audio decoder; the tracks are demuxed
/// and remuxed packet for packet, each packet starting with the decoded byte count Bink states for it.
/// </remarks>
[FormatMimeType("video/vnd.radgametools.bink")]
public sealed class BinkContainer : IVideoContainerReader<BinkContainer> {

  /// <summary>Codec tag this package uses for a Bink Audio track coded with the DCT.</summary>
  public static readonly CodecTag AudioDctCodec = CodecTag.FromCharacters("BKAD");

  /// <summary>Codec tag this package uses for a Bink Audio track coded with the RDFT.</summary>
  public static readonly CodecTag AudioRdftCodec = CodecTag.FromCharacters("BKAR");

  /// <summary>The whole file, which every packet is a window onto.</summary>
  public required ReadOnlyMemory<byte> Data { get; init; }

  /// <summary>Where the Bink header begins: zero, or past the 512-byte <c>SMUS</c> blocks some
  /// executables wrap it in.</summary>
  public required int BaseOffset { get; init; }

  /// <summary>The file's four-byte signature: <c>BIK</c> or <c>KB2</c> and the revision letter.</summary>
  public required uint Signature { get; init; }

  /// <summary>Picture width in pixels.</summary>
  public required int Width { get; init; }

  /// <summary>Picture height in pixels.</summary>
  public required int Height { get; init; }

  /// <summary>Frames per second, as the header's dividend and divisor state it.</summary>
  public required Rational FrameRate { get; init; }

  /// <summary>The header's video-flags word.</summary>
  public required uint VideoFlags { get; init; }

  /// <summary>The header's second frame-count word, which some files fill with something else.</summary>
  public required uint SecondFrameCountWord { get; init; }

  /// <summary>The extra header word <c>BIKk</c> and <c>KB2i</c> onwards carry, or null before them.</summary>
  public required uint? ExtraHeaderWord { get; init; }

  /// <summary>The header's per-track maximum decoded size words.</summary>
  public required uint[] AudioMaximumSizes { get; init; }

  /// <summary>The header's per-track sample rates.</summary>
  public required ushort[] AudioSampleRates { get; init; }

  /// <summary>The header's per-track flag words.</summary>
  public required ushort[] AudioFlags { get; init; }

  /// <summary>The header's per-track ids.</summary>
  public required uint[] AudioTrackIds { get; init; }

  /// <summary>Each frame's absolute offset within <see cref="Data"/> (the base offset applied).</summary>
  public required long[] FrameOffsets { get; init; }

  /// <summary>Each frame's length, from its offset to the next frame's (or the end of the file the
  /// header states, for the last).</summary>
  public required long[] FrameLengths { get; init; }

  /// <summary>Each frame's key-frame bit; the first frame is always one.</summary>
  public required bool[] FrameKeyFrames { get; init; }

  /// <summary>Whether the file ends before the last frame its index states, in which case packets stop
  /// after the last complete frame.</summary>
  public required bool IsTruncated { get; init; }

  /// <summary>Whether this is a Bink 2 file.</summary>
  public bool IsBink2 => (this.Signature & 0xFFFFFF) == ('K' | 'B' << 8 | '2' << 16);

  /// <summary>The revision letter.</summary>
  public char Revision => (char)(this.Signature >> 24);

  // -------- Format identity --------

  public static string PrimaryExtension => ".bik";

  public static string[] FileExtensions => [".bik", ".bk2"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => BinkReader.LooksLikeHeader(header) ? true : null;

  // -------- Demux --------

  public static BinkContainer FromSpan(ReadOnlySpan<byte> data) => BinkReader.Open(data.ToArray());

  /// <summary>Opens a file over the caller's array, keeping it rather than copying it.</summary>
  public static BinkContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);

    return BinkReader.Open(data);
  }

  public static BinkContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Bink file not found.", file.FullName);

    return BinkReader.Open(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(BinkContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var flags = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(flags, container.VideoFlags);
    var containerWords = new byte[container.ExtraHeaderWord.HasValue ? 8 : 4];
    BinaryPrimitives.WriteUInt32LittleEndian(containerWords, container.SecondFrameCountWord);
    if (container.ExtraHeaderWord is { } extra)
      BinaryPrimitives.WriteUInt32LittleEndian(containerWords.AsSpan(4), extra);

    var streams = new List<MediaStreamInfo> {
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = new(container.Signature),
        CodecId = container.IsBink2 ? "binkvideo2" : "binkvideo",
        Width = container.Width,
        Height = container.Height,
        FrameRate = container.FrameRate,
        TimeBase = new(container.FrameRate.Denominator, container.FrameRate.Numerator),
        DeclaredFrameCount = container.FrameOffsets.Length,
        CodecPrivateData = flags,
        ContainerPrivateData = containerWords,
      },
    };

    var signature = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(signature, container.Signature);
    for (var t = 0; t < container.AudioSampleRates.Length; ++t) {
      var trackFlags = container.AudioFlags[t];
      var isDct = (trackFlags & BinkReader.AUDIO_FLAG_DCT) != 0;
      var words = new byte[12];
      BinaryPrimitives.WriteUInt32LittleEndian(words, container.AudioMaximumSizes[t]);
      BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(4), container.AudioSampleRates[t]);
      BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(6), trackFlags);
      BinaryPrimitives.WriteUInt32LittleEndian(words.AsSpan(8), container.AudioTrackIds[t]);

      streams.Add(new() {
        Index = 1 + t,
        Kind = MediaStreamKind.Audio,
        Codec = isDct ? AudioDctCodec : AudioRdftCodec,
        CodecId = isDct ? "binkaudio_dct" : "binkaudio_rdft",
        SampleRate = container.AudioSampleRates[t],
        Channels = (trackFlags & BinkReader.AUDIO_FLAG_STEREO) != 0 ? 2 : 1,
        BitsPerSample = 16,
        TimeBase = container.AudioSampleRates[t] > 0 ? new(1, container.AudioSampleRates[t]) : Rational.Unknown,
        CodecPrivateData = signature,
        ContainerPrivateData = words,
      });
    }

    return streams;
  }

  public static IEnumerable<CodedPacket> ReadPackets(BinkContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    return BinkReader.ReadPackets(container);
  }

  /// <summary>Nothing beyond the streams themselves; a Bink header has no title or author field.</summary>
  public static VideoMetadata Metadata(BinkContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var streams = Streams(container);
    var declared = new MediaStreamMetadata[streams.Count];
    for (var i = 0; i < streams.Count; ++i)
      declared[i] = new(streams[i].Index, streams[i].Kind, streams[i].Codec);

    return new() { Streams = declared };
  }
}
