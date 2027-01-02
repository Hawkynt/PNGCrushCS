using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Thp;

/// <summary>Writes THP films from coded pictures and THP ADPCM blocks.</summary>
/// <remarks>
/// A film that was read from a THP file keeps its version, its byte order and its interlacing and comes out
/// byte for byte the same; others are written as version 1.1 for GameCube and Wii. Each picture goes with
/// one block of every audio track; a track that ends early is filled up with empty blocks.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ThpWriter : IVideoContainerWriter<ThpWriter> {

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo[] _audio;
  private readonly List<ReadOnlyMemory<byte>> _pictures = [];
  private readonly List<ReadOnlyMemory<byte>>[] _blocks;
  private readonly uint _version = ThpContainer.Version11, _videoType;
  private readonly bool _littleEndian;
  private readonly float _rate;
  private bool _finished;

  private ThpWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    var videos = streams.Where(static s => s.Kind == MediaStreamKind.Video).ToList();
    this._audio = streams.Where(static s => s.Kind == MediaStreamKind.Audio).ToArray();
    if (videos.Count != 1 || videos.Count + this._audio.Length != streams.Count)
      throw new NotSupportedException("THP holds one video stream and audio tracks, nothing else.");
    this._video = videos[0];
    if (!ThpVideoDecoder.Accepts(this._video))
      throw new NotSupportedException($"THP holds THP pictures, not {this._video.Codec}.");
    if (this._video.Width is < 1 or > ushort.MaxValue || this._video.Height is < 1 or > ushort.MaxValue)
      throw new NotSupportedException($"THP cannot state a picture of {this._video.Width}x{this._video.Height}.");

    var state = this._video.ContainerPrivateData.Span;
    var known = state.Length == ThpContainer.PrivateSize && state.StartsWith("THP\0"u8);
    if (known) {
      this._version = ThpBytes.Read32(state, 4, false);
      this._videoType = ThpBytes.Read32(state, 8, false);
      if (this._version is not (ThpContainer.Version10 or ThpContainer.Version11))
        throw new InvalidDataException("Invalid THP stream private data.");
    }
    this._littleEndian = known ? state[12] != 0 : this._audio.Any(ThpAdpcmDecoder.IsLittleEndian);

    foreach (var track in this._audio) {
      if (!ThpAdpcmDecoder.Accepts(track))
        throw new NotSupportedException($"THP holds THP ADPCM, not {track.CodecId ?? track.Codec.ToString()}.");
      if (ThpAdpcmDecoder.IsLittleEndian(track) != this._littleEndian)
        throw new NotSupportedException("The audio blocks are in the other byte order than the film.");
      if (track.Channels is not (1 or 2) || track.SampleRate <= 0
          || track.Channels != this._audio[0].Channels || track.SampleRate != this._audio[0].SampleRate)
        throw new NotSupportedException("THP audio tracks are mono or stereo and all of one rate.");
    }
    if (this._audio.Length > 1)
      this._version = ThpContainer.Version11;

    this._rate = (float)ThpBytes.RateOf(this._video).ToDouble();
    if (!ThpBytes.RateOf(this._rate).IsKnown)
      throw new NotSupportedException($"THP cannot state {this._rate} pictures a second.");
    this._blocks = this._audio.Select(static _ => new List<ReadOnlyMemory<byte>>()).ToArray();
  }

  public static string PrimaryExtension => ".thp";
  public static string[] FileExtensions => [".thp"];

  public static ThpWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The THP writer has already been finished.");
    if (packet.StreamIndex == this._video.Index) {
      if (packet.Data.IsEmpty)
        throw new InvalidDataException("THP has no empty pictures.");
      this._pictures.Add(packet.Data);
      return;
    }

    var track = Array.FindIndex(this._audio, s => s.Index == packet.StreamIndex);
    if (track < 0)
      throw new InvalidDataException($"The film has no stream {packet.StreamIndex}.");
    if (packet.Data.Length < ThpAdpcmDecoder.HeaderSize)
      throw new InvalidDataException("A THP audio block has a header of 80 bytes.");
    this._blocks[track].Add(packet.Data);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The THP writer has already been finished.");
    if (this._pictures.Count == 0)
      throw new InvalidDataException("A THP film needs at least one picture.");
    if (this._blocks.Any(b => b.Count > this._pictures.Count))
      throw new InvalidDataException("THP stores one audio block of a track with each picture; there are more blocks than pictures.");
    this._finished = true;

    var tracks = this._audio.Length;
    var isNew = this._version == ThpContainer.Version11;
    var firstFrame = ThpContainer.HeaderSize + ThpContainer.ComponentTableSize
      + (isNew ? 12 : 8) + (tracks == 0 ? 0 : isNew ? 16 : 12);
    var frameHeader = tracks == 0 ? 12 : 16;
    var count = this._pictures.Count;
    var sizes = new int[count];
    var blockSizes = new int[count];
    long total = firstFrame, samples = 0;
    uint mostSamples = 0;
    for (var i = 0; i < count; ++i) {
      for (var track = 0; track < tracks; ++track) {
        var block = this._Block(track, i);
        if (track > 0 && block.Length != blockSizes[i])
          throw new InvalidDataException($"The audio blocks of picture {i} differ in size, which THP cannot state.");
        blockSizes[i] = block.Length;
        var inBlock = ThpBytes.Read32(block, 4, this._littleEndian);
        mostSamples = Math.Max(mostSamples, inBlock);
        if (track == 0)
          samples += inBlock;
      }
      sizes[i] = ThpBytes.Align32(checked(frameHeader + _Align4(this._pictures[i].Length) + blockSizes[i] * tracks));
      total += sizes[i];
    }
    if (total > Array.MaxLength)
      throw new NotSupportedException("The THP film would be larger than two gigabytes.");

    var file = new byte[total];
    "THP\0"u8.CopyTo(file);
    this._Write(file, 4, this._version);
    this._Write(file, 8, (uint)sizes.Max());
    this._Write(file, 12, mostSamples);
    this._Write(file, 16, BitConverter.SingleToUInt32Bits(this._rate));
    this._Write(file, 20, (uint)count);
    this._Write(file, 24, (uint)sizes[0]);
    this._Write(file, 28, (uint)(total - firstFrame));
    this._Write(file, 32, ThpContainer.HeaderSize);
    this._Write(file, 40, (uint)firstFrame);
    this._Write(file, 44, (uint)(total - sizes[^1]));

    var at = ThpContainer.HeaderSize;
    this._Write(file, at, tracks == 0 ? 1u : 2u);
    file.AsSpan(at + 4, 16).Fill(0xFF);
    file[at + 4] = 0;
    if (tracks > 0)
      file[at + 5] = 1;
    at += ThpContainer.ComponentTableSize;
    this._Write(file, at, (uint)this._video.Width);
    this._Write(file, at + 4, (uint)this._video.Height);
    at += 8;
    if (isNew) {
      this._Write(file, at, this._videoType);
      at += 4;
    }
    if (tracks > 0) {
      this._Write(file, at, (uint)this._audio[0].Channels);
      this._Write(file, at + 4, (uint)this._audio[0].SampleRate);
      this._Write(file, at + 8, (uint)samples);
      if (isNew)
        this._Write(file, at + 12, (uint)tracks);
    }

    // The chain is a ring: the last frame names the first as the next one, for films that loop.
    at = firstFrame;
    for (var i = 0; i < count; ++i) {
      var picture = this._pictures[i].Span;
      this._Write(file, at, (uint)sizes[(i + 1) % count]);
      this._Write(file, at + 4, (uint)sizes[(i + count - 1) % count]);
      this._Write(file, at + 8, (uint)_Align4(picture.Length));
      if (tracks > 0)
        this._Write(file, at + 12, (uint)blockSizes[i]);
      picture.CopyTo(file.AsSpan(at + frameHeader));
      var audioAt = at + frameHeader + _Align4(picture.Length);
      for (var track = 0; track < tracks; ++track)
        this._Block(track, i).CopyTo(file.AsSpan(audioAt + track * blockSizes[i]));
      at += sizes[i];
    }
    return file;
  }

  private static int _Align4(int size) => checked(size + 3) & ~3;

  private ReadOnlySpan<byte> _Block(int track, int frame)
    => frame < this._blocks[track].Count ? this._blocks[track][frame].Span : _EmptyBlock;

  /// <summary>A header that announces no samples.</summary>
  private static readonly byte[] _EmptyBlock = new byte[ThpAdpcmDecoder.HeaderSize];

  private void _Write(Span<byte> file, int at, uint value) => ThpBytes.Write32(file, at, value, this._littleEndian);
}
