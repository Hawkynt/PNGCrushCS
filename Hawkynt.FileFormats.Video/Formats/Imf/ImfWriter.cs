using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Imf;

/// <summary>Writes an IMF package: an MXF image track file with the CPL, packing list and asset map around it.</summary>
/// <remarks>
/// <see cref="FinishFiles"/> is the package as stored: the Composition Playlist under the given name, the
/// image track file (written by <see cref="MxfWriter"/>, frame-wrapped), a packing list (ST 2067-2) with the
/// SHA-1 hash and size of each asset, and <c>ASSETMAP.xml</c> (ST 429-9). The CPL has one segment whose main
/// image sequence plays the whole track file once, at the video stream's frame rate as edit rate.
/// <see cref="Finish"/> has to answer with one array, so it returns the CPL alone, with the asset map
/// embedded and the track file in it as an RFC 2397 <c>data:</c> URI — a CPL this package's reader opens on
/// its own, which no other IMF tool will.
/// <para/>
/// Only an image track is written: every IMF track file carries one stream, and <see cref="MxfWriter"/>
/// writes no sound-only file, so audio streams are refused. Neither does the CPL carry essence descriptors,
/// and the essence is whatever the MXF writer wraps (MPEG-2, DV, VC-3, ProRes, uncompressed), not the JPEG
/// 2000 an Application 2E package requires: the result plays in FFmpeg's IMF demuxer but does not pass an
/// application-profile validator.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ImfWriter : IVideoContainerWriter<ImfWriter> {

  private static readonly XNamespace _Cpl = "http://www.smpte-ra.org/schemas/2067-3/2016";
  private static readonly XNamespace _Core = "http://www.smpte-ra.org/schemas/2067-2/2016";
  private static readonly XNamespace _Pkl = "http://www.smpte-ra.org/schemas/2067-2/2016/PKL";
  private static readonly XNamespace _Am = ImfContainer.ASSETMAP_NAMESPACE;
  private static readonly XNamespace _Xsi = "http://www.w3.org/2001/XMLSchema-instance";
  private static readonly XNamespace _Ds = "http://www.w3.org/2000/09/xmldsig#";

  private readonly MediaStreamInfo _video;
  private readonly Rational _editRate;
  private readonly VideoMetadata _metadata;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private ImfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("This IMF writer packages one image track: each IMF track file carries one stream, and no sound-only MXF track file is written here.");

    var video = streams[0];
    this._editRate = video.FrameRate.IsKnown ? video.FrameRate
      : video.TimeBase.IsKnown ? new(video.TimeBase.Denominator, video.TimeBase.Numerator)
      : throw new NotSupportedException("An IMF composition's edit rate is the image frame rate, and the video stream states none.");
    if (this._editRate.Numerator is <= 0 or > int.MaxValue || this._editRate.Denominator is <= 0 or > int.MaxValue)
      throw new NotSupportedException($"Edit rate {this._editRate} cannot be written.");

    // The track file's one stream, timed in edit units; the MXF writer refuses what it cannot wrap now, not at the end.
    this._video = new() {
      Index = 0,
      Kind = video.Kind,
      Codec = video.Codec,
      Handler = video.Handler,
      CodecId = video.CodecId,
      TimeBase = video.TimeBase,
      FrameRate = this._editRate,
      Width = video.Width,
      Height = video.Height,
      BitsPerPixel = video.BitsPerPixel,
      CodecPrivateData = video.CodecPrivateData,
      ContainerPrivateData = video.ContainerPrivateData,
      Language = video.Language,
      Name = video.Name,
    };
    MxfWriter.Create([this._video], metadata);
    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".xml";
  public static string[] FileExtensions => [".xml"];

  public static ImfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The IMF writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new InvalidDataException($"The IMF package has no stream {packet.StreamIndex}.");

    this._packets.Add(packet);
  }

  /// <summary>The CPL alone, with the asset map embedded and the image track file inlined as a <c>data:</c> URI.</summary>
  public byte[] Finish() {
    var package = this._Build("composition.xml");
    var assetMap = _AssetMap(package.AssetMapId, [
      (package.TrackFileId, ManifestResources.DataUri("application/mxf", package.TrackFile), false),
    ]);
    package.Cpl.Root!.Add(assetMap.Root);
    return _Bytes(package.Cpl);
  }

  /// <summary>The package: CPL as <paramref name="fileName"/>, the image track file, the packing list and ASSETMAP.xml.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    var package = this._Build(fileName);
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var trackFileName = stem + "-image.mxf";
    var cplName = Path.GetFileName(fileName);
    var cpl = _Bytes(package.Cpl);
    var pklName = "PKL_" + package.PklId[9..] + ".xml";

    var pkl = new XDocument(new XDeclaration("1.0", "UTF-8", null),
      new XElement(_Pkl + "PackingList",
        new XAttribute(XNamespace.Xmlns + "ds", _Ds),
        new XElement(_Pkl + "Id", package.PklId),
        new XElement(_Pkl + "IssueDate", package.IssueDate),
        new XElement(_Pkl + "Issuer", "Hawkynt.FileFormats"),
        new XElement(_Pkl + "Creator", "Hawkynt.FileFormats"),
        new XElement(_Pkl + "AssetList",
          _PklAsset(package.TrackFileId, package.TrackFile, "application/mxf", trackFileName),
          _PklAsset(package.CplId, cpl, "text/xml", cplName))));
    var pklBytes = _Bytes(pkl);

    var assetMap = _AssetMap(package.AssetMapId, [
      (package.TrackFileId, trackFileName, false),
      (package.CplId, cplName, false),
      (package.PklId, pklName, true),
    ]);

    var folder = Path.GetDirectoryName(fileName) ?? string.Empty;
    return [
      new(fileName, cpl),
      new(Path.Combine(folder, trackFileName), package.TrackFile),
      new(Path.Combine(folder, pklName), pklBytes),
      new(Path.Combine(folder, "ASSETMAP.xml"), _Bytes(assetMap)),
    ];
  }

  private sealed record _Package(XDocument Cpl, byte[] TrackFile, string CplId, string TrackFileId, string PklId, string AssetMapId, string IssueDate);

  private _Package _Build(string fileName) {
    if (this._finished)
      throw new InvalidOperationException("The IMF writer has already been finished.");
    this._finished = true;

    var frames = this._packets.Count(static p => !p.Data.IsEmpty);
    if (frames == 0)
      throw new InvalidDataException("An IMF composition needs at least one picture.");

    var trackFile = VideoIO.Mux<MxfWriter>([this._video], this._packets, this._metadata);
    var trackFileId = _NameUuid("track file", trackFile);
    var issued = (this._metadata.CreationTime ?? DateTimeOffset.UnixEpoch).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    var rate = string.Create(CultureInfo.InvariantCulture, $"{this._editRate.Numerator} {this._editRate.Denominator}");
    var seed = Encoding.UTF8.GetBytes(trackFileId + fileName);

    var cplId = _NameUuid("composition", seed);
    var cpl = new XDocument(new XDeclaration("1.0", "UTF-8", null),
      new XElement(_Cpl + "CompositionPlaylist",
        new XAttribute(XNamespace.Xmlns + "cc", _Core),
        new XAttribute(XNamespace.Xmlns + "xsi", _Xsi),
        new XElement(_Cpl + "Id", cplId),
        new XElement(_Cpl + "IssueDate", issued),
        new XElement(_Cpl + "Creator", "Hawkynt.FileFormats"),
        new XElement(_Cpl + "ContentTitle", this._metadata.Title ?? Path.GetFileNameWithoutExtension(fileName)),
        new XElement(_Cpl + "EditRate", rate),
        new XElement(_Cpl + "SegmentList",
          new XElement(_Cpl + "Segment",
            new XElement(_Cpl + "Id", _NameUuid("segment", seed)),
            new XElement(_Cpl + "SequenceList",
              new XElement(_Core + "MainImageSequence",
                new XElement(_Cpl + "Id", _NameUuid("sequence", seed)),
                new XElement(_Cpl + "TrackId", _NameUuid("track", seed)),
                new XElement(_Cpl + "ResourceList",
                  new XElement(_Cpl + "Resource",
                    new XAttribute(_Xsi + "type", "TrackFileResourceType"),
                    new XElement(_Cpl + "Id", _NameUuid("resource", seed)),
                    new XElement(_Cpl + "EditRate", rate),
                    new XElement(_Cpl + "IntrinsicDuration", frames),
                    new XElement(_Cpl + "EntryPoint", 0),
                    new XElement(_Cpl + "SourceDuration", frames),
                    new XElement(_Cpl + "TrackFileId", trackFileId)))))))));

    return new(cpl, trackFile, cplId, trackFileId, _NameUuid("packing list", seed), _NameUuid("asset map", seed), issued);
  }

  private static XElement _PklAsset(string id, byte[] data, string type, string name)
    => new(_Pkl + "Asset",
      new XElement(_Pkl + "Id", id),
      new XElement(_Pkl + "Hash", Convert.ToBase64String(SHA1.HashData(data))),
      new XElement(_Pkl + "Size", data.LongLength),
      new XElement(_Pkl + "Type", type),
      new XElement(_Pkl + "OriginalFileName", name),
      new XElement(_Pkl + "HashAlgorithm", new XAttribute("Algorithm", "http://www.w3.org/2000/09/xmldsig#sha1")));

  private static XDocument _AssetMap(string id, IEnumerable<(string Id, string Path, bool PackingList)> assets)
    => new(new XDeclaration("1.0", "UTF-8", null),
      new XElement(_Am + "AssetMap",
        new XElement(_Am + "Id", id),
        new XElement(_Am + "Creator", "Hawkynt.FileFormats"),
        new XElement(_Am + "VolumeCount", 1),
        new XElement(_Am + "IssueDate", "1970-01-01T00:00:00Z"),
        new XElement(_Am + "Issuer", "Hawkynt.FileFormats"),
        new XElement(_Am + "AssetList", assets.Select(static a => new XElement(_Am + "Asset",
          new XElement(_Am + "Id", a.Id),
          a.PackingList ? new XElement(_Am + "PackingList", "true") : null,
          new XElement(_Am + "ChunkList", new XElement(_Am + "Chunk", new XElement(_Am + "Path", a.Path))))))));

  private static byte[] _Bytes(XDocument document) {
    using var output = new MemoryStream();
    using (var writer = System.Xml.XmlWriter.Create(output, new() { Encoding = new UTF8Encoding(false), Indent = true }))
      document.Save(writer);

    return output.ToArray();
  }

  /// <summary>A name-based UUID (RFC 4122 version 5 layout over SHA-1) so the same input makes the same package.</summary>
  private static string _NameUuid(string role, ReadOnlySpan<byte> content) {
    var roleBytes = Encoding.UTF8.GetBytes(role);
    var input = new byte[roleBytes.Length + content.Length];
    roleBytes.CopyTo(input, 0);
    content.CopyTo(input.AsSpan(roleBytes.Length));
    var hash = SHA1.HashData(input);
    hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
    hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
    var bytes = hash.AsSpan(0, 16);
    return "urn:uuid:" + Convert.ToHexStringLower(bytes[..4]) + "-" + Convert.ToHexStringLower(bytes[4..6]) + "-" + Convert.ToHexStringLower(bytes[6..8])
           + "-" + Convert.ToHexStringLower(bytes[8..10]) + "-" + Convert.ToHexStringLower(bytes[10..16]);
  }
}
