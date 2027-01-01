using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Mxf;

/// <summary>An IMF essence component (SMPTE ST 2067-5): an OP1a file of one track, with its own UUID.</summary>
/// <remarks>
/// The header partition holds the header metadata and at least 8 KiB of fill, so that metadata can be corrected in
/// place. Every body partition holds either essence or the index table of the essence partition in front of it, and
/// the footer is empty. Pictures are frame-wrapped and partitioned every 60 seconds; sound is one clip with an index
/// of a constant sample size. The last sixteen bytes of the file package's UMID are <see cref="Id"/>, which is how a
/// composition names the file (ST 2067-2, 5.1.7).
/// </remarks>
internal sealed class MxfTrackFile {

  private const uint _BODY_SID = 1;
  private const uint _INDEX_SID = 129;
  private const uint _TRACK_ID = 1;
  private const int _HEADER_ALIGNMENT = 0x4000;
  private const int _MINIMUM_FILL = 8192;
  private const int _PARTITION_SECONDS = 60;

  /// <summary>Entries of 11 bytes that fit a local set item with its 16-bit length.</summary>
  private const int _ENTRIES_PER_SEGMENT = (0xFFFF - 8) / 11;

  private const uint _PICTURE_TRACK_NUMBER = 0x15010801;
  private const uint _WAVE_CLIP_TRACK_NUMBER = 0x16010201;

  private static readonly byte[] _SingleTrackPattern = [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x01, 0x0D, 0x01, 0x02, 0x01, 0x01, 0x01, 0x01, 0x00];
  private static readonly byte[] _UmidPrefix = [0x06, 0x0A, 0x2B, 0x34, 0x01, 0x01, 0x01, 0x05, 0x01, 0x01, 0x0F, 0x20, 0x13, 0x00, 0x00, 0x00];

  private readonly byte[] _seed;
  private readonly VideoMetadata _metadata;
  private readonly SortedSet<int> _tags = [];
  private readonly List<(byte[] Key, MxfWriter.SetWriter Set)> _sets = [];
  private uint _uids;

  /// <summary>The UUID of the track file: a hash of everything it holds.</summary>
  internal byte[] Id { get; }

  /// <summary>Starts a file whose <paramref name="identity"/> is a hash of its essence and the parameters it is described with.</summary>
  internal MxfTrackFile(byte[] identity, VideoMetadata metadata) {
    this._seed = identity;
    this._metadata = metadata;
    this.Id = this.Uuid("file package");
  }

  /// <summary>A UUID of version 5 layout that belongs to this file and the role given.</summary>
  internal byte[] Uuid(string role) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
    hash.AppendData(this._seed);
    hash.AppendData(Encoding.UTF8.GetBytes(role));
    var uuid = hash.GetHashAndReset()[..16];
    uuid[6] = (byte)(uuid[6] & 0x0F | 0x50);
    uuid[8] = (byte)(uuid[8] & 0x3F | 0x80);
    return uuid;
  }

  /// <summary>Opens a header metadata set, which states its instance UID first.</summary>
  internal MxfWriter.SetWriter NewSet(ushort type, out byte[] uid) {
    var key = new byte[16];
    MxfLabels.MetadataSetPrefix.CopyTo(key);
    key[13] = (byte)(type >> 8);
    key[14] = (byte)type;
    var set = new MxfWriter.SetWriter(this._tags);
    uid = this.Uuid($"set {++this._uids}");
    set.Bytes(0x3C0A, uid);
    this._sets.Add((key, set));
    return set;
  }

  /// <summary>
  /// Writes pictures, one KLV triplet for each; <paramref name="describe"/> adds the picture descriptor with its
  /// sub-descriptors and returns the descriptor's UID.
  /// </summary>
  internal byte[] WritePictures(IReadOnlyList<byte[]> pictures, Rational rate, byte[] container, Func<MxfTrackFile, byte[]> describe) {
    var perPartition = (int)Math.Clamp((long)Math.Round((double)_PARTITION_SECONDS * rate.Numerator / rate.Denominator), 1, _ENTRIES_PER_SEGMENT);
    var body = new List<(Action<Stream> Essence, byte[] Index)>();
    long offset = 0;
    for (var start = 0; start < pictures.Count; start += perPartition) {
      var count = Math.Min(perPartition, pictures.Count - start);
      var entries = new byte[8 + 11 * count];
      BinaryPrimitives.WriteUInt32BigEndian(entries, (uint)count);
      BinaryPrimitives.WriteUInt32BigEndian(entries.AsSpan(4), 11);
      for (var i = 0; i < count; ++i) {
        entries[8 + 11 * i + 2] = 0x80; // every picture is a random access point
        BinaryPrimitives.WriteInt64BigEndian(entries.AsSpan(8 + 11 * i + 3), offset);
        offset += _ElementLength(pictures[start + i].Length);
      }

      var first = start;
      body.Add((output => {
        for (var i = 0; i < count; ++i)
          MxfWriter.Layout.WriteElement(output, MxfLabels.EssenceElementPrefix, _PICTURE_TRACK_NUMBER, pictures[first + i]);
      }, this._Index(rate, start, count, 0, entries)));
    }

    return this._Write(body, container, MxfLabels.DataDefinitionPicture, _PICTURE_TRACK_NUMBER, rate, pictures.Count, describe);
  }

  /// <summary>Writes sound as one clip whose edit unit is a sample of every channel.</summary>
  internal byte[] WriteSound(ReadOnlyMemory<byte> sound, int blockAlign, int sampleRate, byte[] container, Func<MxfTrackFile, byte[]> describe) {
    var samples = sound.Length / blockAlign;
    var rate = new Rational(sampleRate, 1);
    var index = this._Index(rate, 0, samples, (uint)blockAlign, [0, 0, 0, 0, 0, 0, 0, 11]);
    return this._Write(
      [(output => MxfWriter.Layout.WriteElement(output, MxfLabels.EssenceElementPrefix, _WAVE_CLIP_TRACK_NUMBER, sound.Span), index)],
      container, MxfLabels.DataDefinitionSound, _WAVE_CLIP_TRACK_NUMBER, rate, samples, describe);
  }

  /// <summary>The bytes <see cref="MxfWriter.Layout.WriteElement"/> takes for a value.</summary>
  private static long _ElementLength(int value) => 16 + (value <= 0xFFFFFF ? 4 : 9) + (long)value;

  private byte[] _Index(Rational rate, long start, long count, uint editUnitBytes, byte[] entries) {
    var set = new MxfWriter.SetWriter(null);
    set.Bytes(0x3C0A, this.Uuid($"index {start}"));
    set.Rational(0x3F0B, rate);
    set.Int64(0x3F0C, start);
    set.Int64(0x3F0D, count);
    set.UInt32(0x3F05, editUnitBytes);
    set.UInt32(0x3F06, _INDEX_SID);
    set.UInt32(0x3F07, _BODY_SID);
    set.UInt8(0x3F08, 0);
    set.Bytes(0x3F0A, entries);
    using var output = new MemoryStream();
    set.WriteTo(output, MxfLabels.IndexTableSegmentKey);
    return output.ToArray();
  }

  private byte[] _Write(
    List<(Action<Stream> Essence, byte[] Index)> body, byte[] container, byte[] dataDefinition, uint trackNumber, Rational rate, long duration,
    Func<MxfTrackFile, byte[]> describe) {
    var metadata = this._HeaderMetadata(container, dataDefinition, trackNumber, rate, duration, describe);
    List<byte[]> containers = [container];
    var packLength = 16 + 4 + 88 + 8 + 16 * containers.Count;
    var headerEnd = (packLength + metadata.Length + 20 + _MINIMUM_FILL + _HEADER_ALIGNMENT - 1) / _HEADER_ALIGNMENT * _HEADER_ALIGNMENT;

    using var file = new MemoryStream();
    var partitions = new List<(long Offset, byte Kind, long Previous, long HeaderBytes, long IndexBytes, uint IndexSid, long BodyOffset, uint BodySid)>();
    void Partition(byte kind, long headerBytes = 0, long indexBytes = 0, uint indexSid = 0, long bodyOffset = 0, uint bodySid = 0) {
      partitions.Add((file.Position, kind, partitions.Count == 0 ? 0 : partitions[^1].Offset, headerBytes, indexBytes, indexSid, bodyOffset, bodySid));
      file.Write(new byte[packLength]); // written once the footer's place is known
    }

    Partition(MxfLabels.PartitionHeader, headerBytes: headerEnd - packLength);
    file.Write(metadata);
    file.Write(MxfLabels.FillKey);
    Span<byte> length = stackalloc byte[4];
    MxfLabels.WriteBer4(length, headerEnd - packLength - metadata.Length - 20);
    file.Write(length);
    file.Write(new byte[headerEnd - file.Position]);

    long streamOffset = 0;
    foreach (var (essence, index) in body) {
      Partition(MxfLabels.PartitionBody, bodyOffset: streamOffset, bodySid: _BODY_SID);
      var start = file.Position;
      essence(file);
      streamOffset += file.Position - start;
      Partition(MxfLabels.PartitionBody, indexBytes: index.Length, indexSid: _INDEX_SID);
      file.Write(index);
    }

    Partition(MxfLabels.PartitionFooter);
    file.Write(MxfLabels.RandomIndexPackKey);
    MxfLabels.WriteBer4(length, 12 * partitions.Count + 4);
    file.Write(length);
    Span<byte> pair = stackalloc byte[12];
    foreach (var partition in partitions) {
      BinaryPrimitives.WriteUInt32BigEndian(pair, partition.BodySid);
      BinaryPrimitives.WriteInt64BigEndian(pair[4..], partition.Offset);
      file.Write(pair);
    }

    BinaryPrimitives.WriteUInt32BigEndian(length, (uint)(20 + 12 * partitions.Count + 4));
    file.Write(length);

    foreach (var p in partitions) {
      file.Position = p.Offset;
      MxfWriter.Layout.WritePartition(
        file, p.Kind, p.Offset, p.Previous, partitions[^1].Offset, p.HeaderBytes, p.IndexBytes, p.IndexSid, p.BodyOffset, p.BodySid, _SingleTrackPattern, containers);
    }

    return file.ToArray();
  }

  private byte[] _HeaderMetadata(byte[] container, byte[] dataDefinition, uint trackNumber, Rational rate, long duration, Func<MxfTrackFile, byte[]> describe) {
    var timestamp = MxfWriter.Layout.Timestamp(this._metadata.CreationTime);
    byte[] fileUmid = [.. _UmidPrefix, .. this.Id];
    byte[] materialUmid = [.. _UmidPrefix, .. this.Uuid("material package")];

    var preface = this.NewSet(MxfLabels.SetPreface, out _);
    var identification = this.NewSet(MxfLabels.SetIdentification, out var identificationUid);
    identification.Bytes(0x3C09, this.Uuid("generation"));
    identification.Text(0x3C01, "Hawkynt");
    identification.Text(0x3C02, "Hawkynt.FileFormats.Video");
    identification.Text(0x3C04, typeof(MxfTrackFile).Assembly.GetName().Version?.ToString() ?? "0");
    identification.Bytes(0x3C05, MxfWriter.Layout.ProductUid);
    identification.Bytes(0x3C06, timestamp);

    var storage = this.NewSet(MxfLabels.SetContentStorage, out var storageUid);
    var data = this.NewSet(MxfLabels.SetEssenceContainerData, out var dataUid);
    data.Bytes(0x2701, fileUmid);
    data.UInt32(0x3F07, _BODY_SID);
    data.UInt32(0x3F06, _INDEX_SID);

    var material = this.NewSet(MxfLabels.SetMaterialPackage, out var materialUid);
    if (!string.IsNullOrEmpty(this._metadata.Title))
      material.Text(0x4402, this._metadata.Title);
    this._Track(material, materialUmid, timestamp, dataDefinition, 0, rate, duration, fileUmid);
    var source = this.NewSet(MxfLabels.SetSourcePackage, out var sourceUid);
    this._Track(source, fileUmid, timestamp, dataDefinition, trackNumber, rate, duration, null);
    source.Bytes(0x4701, describe(this));

    storage.Batch(0x1901, [materialUid, sourceUid]);
    storage.Batch(0x1902, [dataUid]);

    preface.Bytes(0x3B02, timestamp);
    preface.UInt16(0x3B05, 259);
    preface.Batch(0x3B06, [identificationUid]);
    preface.Bytes(0x3B03, storageUid);
    preface.Bytes(0x3B08, sourceUid);
    preface.Bytes(0x3B09, _SingleTrackPattern);
    preface.Batch(0x3B0A, [container]);
    preface.Batch(0x3B0B, []);

    using var output = new MemoryStream();
    MxfWriter.Layout.WritePrimer(output, this._tags);
    foreach (var (key, set) in this._sets)
      set.WriteTo(output, key);
    return output.ToArray();
  }

  /// <summary>Gives a package its UMID, its dates and its one track, which plays the package <paramref name="played"/> or is the origin.</summary>
  private void _Track(MxfWriter.SetWriter package, byte[] umid, byte[] timestamp, byte[] dataDefinition, uint trackNumber, Rational rate, long duration, byte[]? played) {
    package.Bytes(0x4401, umid);
    package.Bytes(0x4405, timestamp);
    package.Bytes(0x4404, timestamp);

    var track = this.NewSet(MxfLabels.SetTrack, out var trackUid);
    package.Batch(0x4403, [trackUid]);
    track.UInt32(0x4801, _TRACK_ID);
    track.UInt32(0x4804, trackNumber);
    track.Rational(0x4B01, rate);
    track.Int64(0x4B02, 0);

    var sequence = this.NewSet(MxfLabels.SetSequence, out var sequenceUid);
    track.Bytes(0x4803, sequenceUid);
    sequence.Bytes(0x0201, dataDefinition);
    sequence.Int64(0x0202, duration);

    var clip = this.NewSet(MxfLabels.SetSourceClip, out var clipUid);
    sequence.Batch(0x1001, [clipUid]);
    clip.Bytes(0x0201, dataDefinition);
    clip.Int64(0x0202, duration);
    clip.Int64(0x1201, 0);
    clip.Bytes(0x1101, played ?? new byte[32]);
    clip.UInt32(0x1102, played == null ? 0 : _TRACK_ID);
  }

  /// <summary>Opens a descriptor and states what every one of them does: the track, its rate and length, and the container.</summary>
  internal MxfWriter.SetWriter NewDescriptor(ushort type, Rational rate, long duration, byte[] container, out byte[] uid) {
    var set = this.NewSet(type, out uid);
    set.UInt32(0x3006, _TRACK_ID);
    set.Rational(0x3001, rate);
    set.Int64(0x3002, duration);
    set.Bytes(0x3004, container);
    return set;
  }
}
