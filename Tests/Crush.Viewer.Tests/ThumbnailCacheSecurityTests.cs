using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Crush.Viewer.Tests;

/// <summary>A key store that keeps its key in memory: one per test plays one user's OS key store.</summary>
internal sealed class MemoryKeyStore : ICacheKeyStore {

  private byte[]? _key;

  public string Name => "memory";

  public int Deletes { get; private set; }

  public byte[]? Load() => this._key?.ToArray();

  public void Save(ReadOnlySpan<byte> key) => this._key = key.ToArray();

  public void Delete() {
    this._key = null;
    ++this.Deletes;
  }
}

/// <summary>The disk cache gives nothing away to somebody who copies it, and opens only for the build and the files it was written for.</summary>
[TestFixture]
public sealed class ThumbnailCacheSecurityTests {

  private static readonly byte[] _PEPPER = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
  private static readonly byte[] _OTHER_PEPPER = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();

  /// <summary>A pixel run no picture and no cipher text would contain by accident.</summary>
  private static int[] _Pattern(int count) => Enumerable.Range(0, count).Select(i => unchecked((int)0x5A3CC3A5) ^ (i & 3)).ToArray();

  private static FileInfo[] _Entries(DirectoryInfo root) => root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).ToArray();

  [Test]
  public void AnEntry_ReadsBackInALaterSession_WithTheSameStoreAndBuild() {
    using var scratch = new ScratchFolder("cache-sessions");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var store = new MemoryKeyStore();
    var thumbnail = new Thumbnail(4, 2, _Pattern(8));
    new ThumbnailCache(scratch.Sub("cache"), store: store, pepper: _PEPPER).Put(file, 96, thumbnail);

    var later = new ThumbnailCache(new(Path.Combine(scratch.Directory.FullName, "cache")), store: store, pepper: _PEPPER);

    Assert.That(later.TryGet(file, 96)?.Argb, Is.EqualTo(thumbnail.Argb));
  }

  [Test]
  public void AnotherUsersKey_OpensNothing_AndTheEntryIsDropped() {
    using var scratch = new ScratchFolder("cache-wrong-key");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER).Put(file, 96, new Thumbnail(1, 1, [7]));

    var stranger = new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER);

    Assert.That(stranger.TryGet(file, 96), Is.Null);
  }

  [Test]
  public void AnotherBuild_RetiresTheOldEntries_OnItsFirstStart() {
    using var scratch = new ScratchFolder("cache-new-build");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var store = new MemoryKeyStore();
    new ThumbnailCache(root, store: store, pepper: _PEPPER).Put(file, 96, new Thumbnail(1, 1, [7]));
    Assert.That(_Entries(root), Has.Length.EqualTo(1));

    var next = new ThumbnailCache(root, store: store, pepper: _OTHER_PEPPER);

    Assert.Multiple(() => {
      Assert.That(_Entries(new(root.FullName)), Is.Empty, "the old build's entries are gone before anything is looked up");
      Assert.That(next.TryGet(file, 96), Is.Null);
    });
  }

  [Test]
  public void AFlippedByte_FailsAuthentication_AndTheEntryIsDeleted() {
    using var scratch = new ScratchFolder("cache-tamper");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var cache = new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER);
    cache.Put(file, 96, new Thumbnail(2, 2, _Pattern(4)));
    var entry = _Entries(root).Single();
    var bytes = File.ReadAllBytes(entry.FullName);
    bytes[^1] ^= 1;
    File.WriteAllBytes(entry.FullName, bytes);

    Assert.Multiple(() => {
      Assert.That(cache.TryGet(file, 96), Is.Null);
      Assert.That(File.Exists(entry.FullName), Is.False);
    });
  }

  [Test]
  public void TwoEntriesSwapped_BothFailAuthentication() {
    using var scratch = new ScratchFolder("cache-swap");
    var pictures = scratch.Sub("pictures");
    var a = ViewerTestPictures.WritePng(pictures, "a.png", 4, 4, 1, 2, 3);
    var b = ViewerTestPictures.WritePng(pictures, "b.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var cache = new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER);
    cache.Put(a, 96, new Thumbnail(1, 1, [1]));
    var entryA = _Entries(root).Single();
    cache.Put(b, 96, new Thumbnail(1, 1, [2]));
    var entryB = _Entries(root).Single(e => e.FullName != entryA.FullName);
    var bytesA = File.ReadAllBytes(entryA.FullName);
    File.WriteAllBytes(entryA.FullName, File.ReadAllBytes(entryB.FullName));
    File.WriteAllBytes(entryB.FullName, bytesA);

    Assert.Multiple(() => {
      Assert.That(cache.TryGet(a, 96), Is.Null);
      Assert.That(cache.TryGet(b, 96), Is.Null);
    });
  }

  [Test]
  public void AnEntry_DoesNotOpen_ForTheSamePathWithAnotherWriteTimeOrSize() {
    using var scratch = new ScratchFolder("cache-bound");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var cache = new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER);
    cache.Put(file, 96, new Thumbnail(1, 1, [1]));
    var original = File.ReadAllBytes(_Entries(root).Single().FullName);

    // Same path, other write time: the right keys and the right path, and still the old entry put
    // where the new name points must not open.
    File.SetLastWriteTimeUtc(file.FullName, DateTime.UtcNow.AddMinutes(-5));
    cache.Put(file, 96, new Thumbnail(1, 1, [2]));
    var moved = _Entries(root).Single(e => !File.ReadAllBytes(e.FullName).SequenceEqual(original));
    File.WriteAllBytes(moved.FullName, original);
    Assert.That(cache.TryGet(new FileInfo(file.FullName), 96), Is.Null, "another write time");

    // Same path, other size.
    var resized = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 9, 9, 1, 2, 3);
    cache.Put(resized, 96, new Thumbnail(1, 1, [3]));
    var newest = _Entries(root).OrderBy(e => e.CreationTimeUtc).Last();
    File.WriteAllBytes(newest.FullName, original);
    Assert.That(cache.TryGet(new FileInfo(file.FullName), 96), Is.Null, "another size");
  }

  [Test]
  public void TheCacheDirectory_HoldsNoPathNoNameAndNoPixelsInTheClear() {
    using var scratch = new ScratchFolder("cache-plaintext");
    var pictures = scratch.Sub("Holiday-Snapshot-Marker");
    var file = ViewerTestPictures.WritePng(pictures, "unmistakable-name.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var pattern = _Pattern(64 * 64);
    new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER).Put(file, 96, new Thumbnail(64, 64, pattern));

    var everything = root.EnumerateFiles("*", SearchOption.AllDirectories).ToArray();
    var names = string.Join("\n", root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Select(f => f.FullName[root.FullName.Length..]));
    var pixelRun = new byte[16];
    Buffer.BlockCopy(pattern, 0, pixelRun, 0, 16);
    var needles = new[] {
      Encoding.UTF8.GetBytes("unmistakable-name"),
      Encoding.UTF8.GetBytes("Holiday-Snapshot-Marker"),
      Encoding.Unicode.GetBytes("unmistakable-name"),
      pixelRun,
    };

    Assert.Multiple(() => {
      Assert.That(names, Does.Not.Contain("unmistakable").And.Not.Contain("Holiday").And.Not.Contain(".png"));
      Assert.That(_Entries(root).Select(e => Path.GetFileNameWithoutExtension(e.Name)), Has.All.Match("^[0-9a-f]{64}$"));
      foreach (var entry in everything) {
        var bytes = File.ReadAllBytes(entry.FullName);
        foreach (var needle in needles)
          Assert.That(bytes.AsSpan().IndexOf(needle), Is.EqualTo(-1), $"{entry.Name} holds {Encoding.UTF8.GetString(needle)}");
      }
    });
  }

  [Test]
  public void OnUnix_TheCacheIsOwnerOnly() {
    if (OperatingSystem.IsWindows()) {
      Assert.Ignore("Unix permissions.");
      return;
    }

    using var scratch = new ScratchFolder("cache-modes");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = new DirectoryInfo(Path.Combine(scratch.Directory.FullName, "cache"));
    new ThumbnailCache(root, store: new MemoryKeyStore(), pepper: _PEPPER).Put(file, 96, new Thumbnail(1, 1, [1]));

    var entry = _Entries(root).Single();
    var fileMode = File.GetUnixFileMode(entry.FullName);
    var folderMode = File.GetUnixFileMode(entry.DirectoryName!);
    var rootMode = File.GetUnixFileMode(root.FullName);
    Assert.Multiple(() => {
      Assert.That(fileMode, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
      Assert.That(folderMode, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
      Assert.That(rootMode, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
    });
  }

  [Test]
  public void Clear_DeletesTheEntries_AndForgetsTheKey() {
    using var scratch = new ScratchFolder("cache-clear");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var store = new MemoryKeyStore();
    var cache = new ThumbnailCache(root, store: store, pepper: _PEPPER);
    cache.Put(file, 96, new Thumbnail(1, 1, [1]));
    var oldKey = store.Load();

    cache.Clear();

    Assert.Multiple(() => {
      Assert.That(_Entries(root), Is.Empty);
      Assert.That(store.Deletes, Is.EqualTo(1));
      Assert.That(store.Load(), Is.Not.EqualTo(oldKey), "a new key for what comes next");
      Assert.That(cache.TryGet(file, 96), Is.Null);
    });
  }

  [Test]
  public void NormalisePath_GivesOneNameForTheComposedAndDecomposedSpelling() {
    var composed = Path.Combine(Path.GetTempPath(), "caf\u00e9.png");
    var decomposed = Path.Combine(Path.GetTempPath(), "cafe\u0301.png");

    Assert.That(ThumbnailCache.NormalisePath(decomposed), Is.EqualTo(ThumbnailCache.NormalisePath(composed)));
  }

  [Test]
  [Category("Integration")]
  public void ThePepperGenerator_MakesADifferentPepperEveryTime() {
    var targets = _RepositoryFile("build", "CachePepper.targets");
    using var scratch = new ScratchFolder("pepper");
    var project = Path.Combine(scratch.Directory.FullName, "pepper.proj");
    File.WriteAllText(project, $"""
      <Project>
        <Import Project="{targets.FullName}" />
        <Target Name="Make"><WriteCachePepper Path="$(Out)" /></Target>
      </Project>
      """);

    string Make(string name) {
      var output = Path.Combine(scratch.Directory.FullName, name);
      var start = new ProcessStartInfo("dotnet", ["msbuild", project, "-t:Make", $"-p:Out={output}", "-nologo", "-v:q"]) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
      };
      using var process = Process.Start(start)!;
      var log = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
      Assert.That(process.WaitForExit(120_000), Is.True, "msbuild finished");
      Assert.That(process.ExitCode, Is.Zero, log);
      var text = File.ReadAllText(output);
      Assert.That(log, Does.Not.Contain(text[text.IndexOf("0x", StringComparison.Ordinal)..][..30]), "the pepper is not printed");
      return text;
    }

    var first = Make("one.cs");
    var second = Make("two.cs");

    Assert.Multiple(() => {
      Assert.That(first, Does.Contain("internal static System.ReadOnlySpan<byte> Value => ["));
      Assert.That(first.Split("0x").Length - 1, Is.EqualTo(32), "256 bits");
      Assert.That(second, Is.Not.EqualTo(first));
    });
  }

  private static FileInfo _RepositoryFile(params string[] parts) {
    for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent) {
      var candidate = new FileInfo(Path.Combine([folder.FullName, .. parts]));
      if (candidate.Exists)
        return candidate;
    }

    throw new FileNotFoundException(Path.Combine(parts));
  }

  [Test]
  public void LinuxKeyring_KeepsAndHandsBackTheKey() {
    // Under its own name: the real key must not be touched by a test.
    if (!OperatingSystem.IsLinux() || !LinuxKeyringStore.IsAvailable) {
      Assert.Ignore("No kernel keyring here.");
      return;
    }

    var store = new LinuxKeyringStore($"crush-viewer:test-{Guid.NewGuid():N}");
    var key = RandomNumberGenerator.GetBytes(32);
    try {
      store.Save(key);
    } catch (CryptographicException ex) {
      Assert.Ignore($"The keyring is not usable here: {ex.Message}");
    }

    try {
      Assert.That(store.Load(), Is.EqualTo(key));
    } finally {
      store.Delete();
    }

    Assert.That(store.Load(), Is.Null, "and lets go of it again");
  }
}
