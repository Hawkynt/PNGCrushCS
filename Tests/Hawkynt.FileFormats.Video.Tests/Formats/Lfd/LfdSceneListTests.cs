using System;
using System.IO;
using System.Linq;

namespace FileFormat.Lfd.Tests;

[TestFixture]
public sealed class LfdSceneListTests {

  [Test]
  [Category("Unit")]
  public void ExternalSceneRateMatchesArchiveAndFilmName() {
    var scenes = LfdSceneList.Parse("CUT 1.0\nCUTS 2\n1: intro.lfd intro 15 2 0 1 100\n2: intro.lfd outro 8 0 0 2 75\n");
    Assert.That(scenes.Count, Is.EqualTo(2));
    Assert.That(LfdSceneList.FindRate(scenes, "INTRO.LFD", "intro"), Is.EqualTo(15));
    Assert.That(LfdSceneList.FindRate(scenes, "intro.lfd", "OUTRO.FILM"), Is.EqualTo(8));
    Assert.That(LfdSceneList.FindRate(scenes, "other.lfd", "intro"), Is.Null);
    Assert.That(scenes[0].MusicVolume, Is.EqualTo(100));
  }

  [Test]
  [Category("Unit")]
  public void MalformedOrAmbiguousTimingIsRefused() {
    Assert.Throws<InvalidDataException>(() => LfdSceneList.Parse("CUT 1.0\nCUTS 2\n1: intro.lfd intro 15 2 0 1 100\n"));
    Assert.Throws<InvalidDataException>(() => LfdSceneList.Parse("CUT 1.0\nCUTS 1\n1: intro.lfd intro 0 0 0 1 100\n"));
    var scenes = LfdSceneList.Parse("CUT 1.0\nCUTS 2\n1: intro.lfd intro 15 0 0 1 100\n2: intro.lfd intro 10 0 0 1 100\n");
    Assert.Throws<InvalidDataException>(() => LfdSceneList.FindRate(scenes, "intro.lfd", "intro"));
  }
}
