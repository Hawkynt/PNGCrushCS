using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;

namespace FileFormat.JpegXs.Tests;

/// <summary>Codestreams in a row, as films hold them (#1120): temporal coding of the TDC profiles, damage, and what a codestream says of itself.</summary>
[TestFixture]
public sealed class JpegXsSequenceTests {

  private static readonly string[] _Films = ["tdc-444-8", "tdc-444-10", "tdc-lossless-8"];

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "JpegXsFixtures", name);

  /// <summary>The codestreams of a film.</summary>
  private static List<byte[]> _Film(string name) {
    var data = File.ReadAllBytes(_Path(name + ".jxs"));
    var result = new List<byte[]>();
    for (var at = 0; at < data.Length; at += result[^1].Length)
      result.Add(data.AsSpan(at, JpegXsCodestreamInfo.Read(data.AsSpan(at)).Length).ToArray());
    return result;
  }

  private static string _Hash(JpegXsFile picture) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var plane in picture.Planes) {
      var bytes = new byte[2 * plane.Length];
      for (var i = 0; i < plane.Length; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * i), plane[i]);
      hash.AppendData(bytes);
    }

    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
  }

  /// <summary>The hashes in temporal.tsv are of what the reference decoder of ISO/IEC 21122-5 (version 3.0.2) makes of the same films.</summary>
  private static string[] _Expected(string name) => File.ReadLines(_Path("temporal.tsv")).Select(static line => line.Split('\t')).Single(parts => parts[0] == name)[1..];

  [TestCaseSource(nameof(_Films))]
  [Category("Unit")]
  public void PicturesThatReferToTheOneBefore_HaveTheSamplesOfTheReferenceDecoder(string name) {
    var film = _Film(name);
    var sequence = new JpegXsSequence();

    var hashes = film.Select(codestream => _Hash(sequence.Decode(codestream))).ToArray();

    Assert.Multiple(() => {
      Assert.That(hashes, Has.Length.EqualTo(6));
      Assert.That(hashes, Is.EqualTo(_Expected(name)));
      Assert.That(film.Select(static codestream => JpegXsCodestreamInfo.Read(codestream).IsTemporal), Is.All.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void ARefusedPicture_LeavesTheOneBeforeInPlace() {
    var film = _Film("tdc-444-10");
    var sequence = new JpegXsSequence();
    var hashes = new List<string>();
    foreach (var codestream in film) {
      // Given a damaged copy in front of every picture: cut off, and with its last slice header overwritten.
      var damaged = (byte[])codestream.Clone();
      damaged.AsSpan(damaged.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0xFF, 0x21]), 2).Clear();
      Assert.Throws<InvalidDataException>(() => sequence.Decode(codestream.AsMemory(0, codestream.Length - 40)));
      Assert.Throws<InvalidDataException>(() => sequence.Decode(damaged));
      hashes.Add(_Hash(sequence.Decode(codestream)));
    }

    Assert.That(hashes, Is.EqualTo(_Expected("tdc-444-10")));
  }

  [Test]
  [Category("Unit")]
  public void AFilmIsNotTakenForAPicture() {
    var picture = File.ReadAllBytes(_Path("svt-422-10.jxsc"));
    Assert.Multiple(() => {
      Assert.That(() => JpegXsReader.FromBytes([.. picture, .. picture]), Throws.TypeOf<NotSupportedException>().With.Message.Contains("film"));
      Assert.That(_Hash(JpegXsReader.FromBytes([.. picture, 0, 0, 0])), Is.EqualTo(_Hash(JpegXsReader.FromBytes(picture))), "padding");
    });
  }

  [Test]
  [Category("Unit")]
  public void AfterAReset_ASequenceStartsAnew() {
    var film = _Film("tdc-444-8");
    var sequence = new JpegXsSequence();
    foreach (var codestream in film)
      sequence.Decode(codestream);

    // The first picture again right after the last one is wrong only if something of the last one is used.
    sequence.Reset();
    Assert.That(film.Select(codestream => _Hash(sequence.Decode(codestream))), Is.EqualTo(_Expected("tdc-444-8")));
  }

  [Test]
  [Category("Unit")]
  public void ASequenceMayBeEnteredInItsMiddle_AndBeInterruptedByAnotherSize() {
    var film = _Film("tdc-444-10");
    var sequence = new JpegXsSequence();
    Assert.That(sequence.Decode(film[3]).Planes, Has.Length.EqualTo(3));

    var still = sequence.Decode(File.ReadAllBytes(_Path("iso-main422-10.jxsc")));
    Assert.That((still.Width, still.Height), Is.EqualTo((96, 50)));
    Assert.That(sequence.Decode(_Film("tdc-444-8")[1]).Width, Is.EqualTo(96));
  }

  [Test]
  [Category("Unit")]
  public void ACodestream_SaysWhatContainersRepeat() {
    var info = JpegXsCodestreamInfo.Read(_Film("tdc-444-10")[0]);
    var still = JpegXsCodestreamInfo.Read(File.ReadAllBytes(_Path("iso-main422-10.jxsc")));
    Assert.Multiple(() => {
      Assert.That((info.Width, info.Height, info.Length, info.Profile), Is.EqualTo((96, 48, 3456, 0x4A45)));
      Assert.That((still.Width, still.Height, still.Length, still.IsTemporal), Is.EqualTo((96, 50, 1800, false)));
      Assert.That(still.ComponentTable, Is.EqualTo(new byte[] { 0xFF, 0x13, 0, 8, 10, 0x11, 10, 0x21, 10, 0x21 }), "the whole segment");
      Assert.Throws<InvalidDataException>(() => JpegXsCodestreamInfo.Read([]));
      Assert.Throws<InvalidDataException>(() => JpegXsCodestreamInfo.Read(new byte[100]));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedSequences_AreReadOrRefused() {
    var random = new Random(1120);
    foreach (var name in _Films) {
      var film = _Film(name);
      var sequence = new JpegXsSequence();
      for (var i = 0; i < 700; ++i) {
        var data = (byte[])film[i % film.Count].Clone();
        for (var k = random.Next(0, 5); k > 0; --k)
          data[random.Next(random.Next(2) == 0 ? 150 : data.Length)] = (byte)random.Next(256);
        try {
          Assert.That(JpegXsFile.ToRawImage(sequence.Decode(data)).HasEnoughPixelData, Is.True);
        } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
          // Refused by name.
        }
      }
    }
  }
}
