using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Mj2;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Imf;

/// <summary>Writes an IMF package: MXF track files with the CPL, packing list and asset map around them.</summary>
/// <remarks>
/// <see cref="FinishFiles"/> is the package as stored: the Composition Playlist under the given name, one MXF track
/// file for the image and one for each sound stream, a packing list (ST 2067-2) with the SHA-1 hash and size of each
/// asset, and <c>ASSETMAP.xml</c> (ST 429-9). The CPL has one segment that plays every track file from its start for as
/// long as the picture lasts, and repeats the essence descriptor of each.
/// <see cref="Finish"/> has to answer with one array, so it returns the CPL alone, with the asset map
/// embedded and the track files in it as RFC 2397 <c>data:</c> URIs — a CPL this package's reader opens on
/// its own, which no other IMF tool will.
/// <para/>
/// JPEG 2000 pictures are stored as Application 2E (ST 2067-21) wants them; the CPL names the application where size,
/// rate, colour and depth are one of its combinations. Pictures of the other codecs <see cref="MxfWriter"/> wraps make
/// a package without an application, which FFmpeg plays and a mastering tool will not take.
/// Sound is stored as 24-bit PCM at 48 or 96 kHz (ST 2067-2, 5.3): shorter than the picture, it ends in silence; longer,
/// the CPL stops playing it with the picture.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ImfWriter : IVideoContainerWriter<ImfWriter> {

  private static readonly XNamespace _Cpl = "http://www.smpte-ra.org/schemas/2067-3/2016";
  private static readonly XNamespace _Core = "http://www.smpte-ra.org/ns/2067-2/2020";
  private static readonly XNamespace _Pkl = "http://www.smpte-ra.org/schemas/2067-2/2016/PKL";
  private static readonly XNamespace _Am = ImfContainer.ASSETMAP_NAMESPACE;
  private static readonly XNamespace _Xsi = "http://www.w3.org/2001/XMLSchema-instance";
  private static readonly XNamespace _Ds = "http://www.w3.org/2000/09/xmldsig#";

  private readonly MediaStreamInfo _video;
  private readonly int _videoIndex;
  private readonly MediaStreamInfo[] _sound;
  private readonly Rational _editRate;
  private readonly VideoMetadata _metadata;
  private readonly Dictionary<int, List<CodedPacket>> _packets;
  private bool _finished;

  private ImfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count(static s => s.Kind == MediaStreamKind.Video) != 1)
      throw new NotSupportedException("An IMF composition plays one image track, whose rate is its edit rate; exactly one video stream is needed.");
    if (streams.FirstOrDefault(static s => s.Kind is not (MediaStreamKind.Video or MediaStreamKind.Audio)) is { } other)
      throw new NotSupportedException($"Stream {other.Index} is {other.Kind}; this IMF writer packages an image track and sound tracks.");
    if (streams.Select(static s => s.Index).Distinct().Count() != streams.Count)
      throw new NotSupportedException("Every stream of an IMF package needs an index of its own.");

    var video = streams.Single(static s => s.Kind == MediaStreamKind.Video);
    this._sound = [.. streams.Where(static s => s.Kind == MediaStreamKind.Audio)];
    foreach (var sound in this._sound)
      ImfSound.Check(sound);

    this._editRate = video.FrameRate.IsKnown ? video.FrameRate
      : video.TimeBase.IsKnown ? new(video.TimeBase.Denominator, video.TimeBase.Numerator)
      : throw new NotSupportedException("An IMF composition's edit rate is the image frame rate, and the video stream states none.");
    if (this._editRate.Numerator is <= 0 or > int.MaxValue || this._editRate.Denominator is <= 0 or > int.MaxValue)
      throw new NotSupportedException($"Edit rate {this._editRate} cannot be written.");

    this._packets = streams.ToDictionary(static s => s.Index, static _ => new List<CodedPacket>());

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
    this._videoIndex = video.Index;
    if (!Mj2Writer.IsJpeg2000(video))
      MxfWriter.Create([this._video], metadata);
    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".xml";
  public static string[] FileExtensions => [".xml"];

  public static ImfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The IMF writer has already been finished.");
    if (!this._packets.TryGetValue(packet.StreamIndex, out var packets))
      throw new InvalidDataException($"The IMF package has no stream {packet.StreamIndex}.");
    if (!packet.Data.IsEmpty)
      packets.Add(packet);
  }

  /// <summary>The CPL alone, with the asset map embedded and the track files inlined as <c>data:</c> URIs.</summary>
  public byte[] Finish() {
    var package = this._Build("composition.xml");
    var assetMap = _AssetMap(package.AssetMapId, package.Tracks.Select(static t => (t.Id, ManifestResources.DataUri(_MXF, t.File), false)));
    package.Cpl.Root!.Add(assetMap.Root);
    return _Bytes(package.Cpl);
  }

  /// <summary>The package: CPL as <paramref name="fileName"/>, the track files, the packing list and ASSETMAP.xml.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    ArgumentException.ThrowIfNullOrEmpty(fileName);
    var package = this._Build(fileName);
    var stem = Path.GetFileNameWithoutExtension(fileName);
    var cplName = Path.GetFileName(fileName);
    var cpl = _Bytes(package.Cpl);
    var pklName = "PKL_" + package.PklId[9..] + ".xml";
    var tracks = package.Tracks.Select(t => (t.Id, t.File, Name: $"{stem}-{t.Name}.mxf")).ToArray();

    var pkl = new XDocument(new XDeclaration("1.0", "UTF-8", null),
      new XElement(_Pkl + "PackingList",
        new XAttribute(XNamespace.Xmlns + "ds", _Ds),
        new XElement(_Pkl + "Id", package.PklId),
        new XElement(_Pkl + "IssueDate", package.IssueDate),
        new XElement(_Pkl + "Issuer", _TOOL),
        new XElement(_Pkl + "Creator", _TOOL),
        new XElement(_Pkl + "AssetList",
          tracks.Select(static t => _PklAsset(t.Id, t.File, _MXF, t.Name)),
          _PklAsset(package.CplId, cpl, "text/xml", cplName))));
    var pklBytes = _Bytes(pkl);

    var assetMap = _AssetMap(package.AssetMapId, [
      .. tracks.Select(static t => (t.Id, t.Name, false)),
      (package.CplId, cplName, false),
      (package.PklId, pklName, true),
    ]);

    var folder = Path.GetDirectoryName(fileName) ?? string.Empty;
    return [
      new(fileName, cpl),
      .. tracks.Select(t => new ContainerFile(Path.Combine(folder, t.Name), t.File)),
      new(Path.Combine(folder, pklName), pklBytes),
      new(Path.Combine(folder, "ASSETMAP.xml"), _Bytes(assetMap)),
    ];
  }

  private const string _MXF = "application/mxf";
  private const string _TOOL = "Hawkynt.FileFormats";

  /// <summary>One track file and how the CPL plays it, counted in its own edit rate.</summary>
  private sealed record _Track(string Name, string Sequence, byte[] File, string Id, XElement Descriptor, Rational Rate, long Intrinsic, long Played);

  private sealed record _Package(XDocument Cpl, IReadOnlyList<_Track> Tracks, string CplId, string PklId, string AssetMapId, string IssueDate);

  private static _Track _TrackOf(string name, string sequence, byte[] file, Rational rate, long intrinsic, long played) {
    var (descriptor, id) = MxfRegXml.Describe(file);
    return new(name, sequence, file, MxfRegXml.UuidUrn(id), descriptor, rate, intrinsic, played);
  }

  private _Package _Build(string fileName) {
    if (this._finished)
      throw new InvalidOperationException("The IMF writer has already been finished.");
    this._finished = true;

    var pictures = this._packets[this._videoIndex];
    if (pictures.Count == 0)
      throw new InvalidDataException("An IMF composition needs at least one picture.");

    var isApplication2E = false;
    byte[] image;
    if (Mj2Writer.IsJpeg2000(this._video))
      (image, isApplication2E) = ImfPicture.Write(this._video, pictures, this._editRate, this._metadata);
    else
      image = VideoIO.Mux<MxfWriter>([this._video], pictures.Select(static p => p with { StreamIndex = 0 }), this._metadata);

    var tracks = new List<_Track> { _TrackOf("image", "MainImageSequence", image, this._editRate, pictures.Count, pictures.Count) };
    foreach (var sound in this._sound) {
      // Where the picture ends between two samples, the sound ends with the last whole one before it.
      var needed = (long)((Int128)pictures.Count * sound.SampleRate * this._editRate.Denominator / this._editRate.Numerator);
      if (needed == 0)
        throw new NotSupportedException($"The pictures last less than one sound sample at {sound.SampleRate} Hz.");
      var (file, samples) = ImfSound.Write(sound, this._packets[sound.Index], needed, this._editRate, this._metadata);
      var name = this._sound.Length == 1 ? "audio" : $"audio{tracks.Count}";
      tracks.Add(_TrackOf(name, "MainAudioSequence", file, new(sound.SampleRate, 1), samples, needed));
    }

    var issued = (this._metadata.CreationTime ?? DateTimeOffset.UnixEpoch).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    var seed = Encoding.UTF8.GetBytes(string.Concat(tracks.Select(static t => t.Id)) + Path.GetFileName(fileName));
    string Id(string role, int track) => _NameUuid($"{role} {track}", seed);

    var cplId = _NameUuid("composition", seed);
    var cpl = new XDocument(new XDeclaration("1.0", "UTF-8", null),
      new XElement(_Cpl + "CompositionPlaylist",
        new XAttribute(XNamespace.Xmlns + "cc", _Core),
        new XAttribute(XNamespace.Xmlns + "xsi", _Xsi),
        new XElement(_Cpl + "Id", cplId),
        new XElement(_Cpl + "IssueDate", issued),
        new XElement(_Cpl + "Issuer", _TOOL),
        new XElement(_Cpl + "Creator", _TOOL),
        new XElement(_Cpl + "ContentTitle", this._metadata.Title ?? Path.GetFileNameWithoutExtension(fileName)),
        new XElement(_Cpl + "EssenceDescriptorList", tracks.Select((t, i) => new XElement(_Cpl + "EssenceDescriptor",
          new XElement(_Cpl + "Id", Id("descriptor", i)),
          t.Descriptor))),
        new XElement(_Cpl + "EditRate", _RateText(this._editRate)),
        isApplication2E
          ? new XElement(_Cpl + "ExtensionProperties", new XElement(_Core + "ApplicationIdentification", ImfPicture.APPLICATION_2E))
          : null,
        new XElement(_Cpl + "SegmentList",
          new XElement(_Cpl + "Segment",
            new XElement(_Cpl + "Id", _NameUuid("segment", seed)),
            new XElement(_Cpl + "SequenceList", tracks.Select((t, i) => new XElement(_Core + t.Sequence,
              new XElement(_Cpl + "Id", Id("sequence", i)),
              new XElement(_Cpl + "TrackId", Id("track", i)),
              new XElement(_Cpl + "ResourceList",
                new XElement(_Cpl + "Resource",
                  new XAttribute(_Xsi + "type", "TrackFileResourceType"),
                  new XElement(_Cpl + "Id", Id("resource", i)),
                  new XElement(_Cpl + "EditRate", _RateText(t.Rate)),
                  new XElement(_Cpl + "IntrinsicDuration", t.Intrinsic),
                  new XElement(_Cpl + "EntryPoint", 0),
                  new XElement(_Cpl + "SourceDuration", t.Played),
                  new XElement(_Cpl + "SourceEncoding", Id("descriptor", i)),
                  new XElement(_Cpl + "TrackFileId", t.Id))))))))));

    return new(cpl, tracks, cplId, _NameUuid("packing list", seed), _NameUuid("asset map", seed), issued);
  }

  private static string _RateText(Rational rate) => string.Create(CultureInfo.InvariantCulture, $"{rate.Numerator} {rate.Denominator}");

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
        new XElement(_Am + "Creator", _TOOL),
        new XElement(_Am + "VolumeCount", 1),
        new XElement(_Am + "IssueDate", "1970-01-01T00:00:00Z"),
        new XElement(_Am + "Issuer", _TOOL),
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
