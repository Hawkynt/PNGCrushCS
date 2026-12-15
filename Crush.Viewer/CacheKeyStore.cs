using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Crush.Viewer;

/// <summary>Keeps the thumbnail cache's key where only the current user can read it.</summary>
/// <remarks>
/// The key never touches the disk in the clear. A store that is not there is not replaced by a file:
/// <see cref="CacheKeyStores.ForCurrentPlatform"/> then answers <c>null</c> and the cache runs on a key that lives
/// only as long as the process.
/// </remarks>
internal interface ICacheKeyStore {

  /// <summary>Where the key is kept, for the log.</summary>
  string Name { get; }

  /// <summary>The stored key, or <c>null</c> when none was stored yet.</summary>
  /// <exception cref="CryptographicException">The store is there but refused.</exception>
  byte[]? Load();

  /// <summary>Stores <paramref name="key"/>, replacing what was there.</summary>
  /// <exception cref="CryptographicException">The store refused; nothing was kept.</exception>
  void Save(ReadOnlySpan<byte> key);

  /// <summary>Forgets the key. Every entry encrypted with it can no longer be read.</summary>
  void Delete();
}

/// <summary>Picks the key store of the running operating system.</summary>
internal static class CacheKeyStores {

  /// <summary>The store for this platform, or <c>null</c> when it has none the viewer can use.</summary>
  /// <param name="cacheRoot">The cache directory, for a store that keeps an OS-protected blob next to it.</param>
  /// <remarks>
  /// The blob sits beside the directory, not in it: a cache left by another build is moved away and
  /// deleted whole, and the key just loaded would go with it.
  /// </remarks>
  internal static ICacheKeyStore? ForCurrentPlatform(DirectoryInfo cacheRoot) {
    if (OperatingSystem.IsWindows())
      return new DpapiKeyStore(new(Path.Combine(cacheRoot.Parent?.FullName ?? cacheRoot.FullName, $"{cacheRoot.Name}.key.dpapi")));

    if (OperatingSystem.IsLinux() && LinuxKeyringStore.IsAvailable)
      return new LinuxKeyringStore();

    return null;
  }
}

/// <summary>The key in the Linux kernel's per-user keyring.</summary>
/// <remarks>
/// <para>
/// The user keyring (<c>@u</c>) belongs to the user's id: every process of that user can reach it,
/// no other user's can, and it is never written to disk. It lasts while the user has processes
/// running — after a reboot the key is gone, which makes the old entries unreadable; they then age
/// out of the cache like any other miss. A desktop's Secret Service would keep the key across
/// reboots, but asks to be unlocked with a dialog at a moment nobody expects one; the kernel keyring
/// needs no prompt and no running service.
/// </para>
/// <para>
/// The calls are libkeyutils' wrappers of the <c>add_key</c> and <c>keyctl</c> system calls. The key's
/// permissions are set to all for possessor and user, so a viewer started from a different login
/// session of the same user finds it without possessing the keyring.
/// </para>
/// </remarks>
/// <param name="description">The name the key is kept under; another one only for tests, which must not touch the real key.</param>
[SupportedOSPlatform("linux")]
internal sealed partial class LinuxKeyringStore(string description = LinuxKeyringStore.Description) : ICacheKeyStore {

  private const string _LIBRARY = "libkeyutils.so.1";
  private const string _TYPE = "user";
  /// <summary>The name the viewer keeps its key under.</summary>
  internal const string Description = "crush-viewer:thumbnail-cache";
  private const int _KEY_SPEC_USER_KEYRING = -4;
  private const uint _POSSESSOR_AND_USER_ALL = 0x3f3f0000;

  public string Name => "the kernel user keyring";

  /// <summary>Whether libkeyutils can be loaded at all.</summary>
  internal static bool IsAvailable {
    get {
      if (!NativeLibrary.TryLoad(_LIBRARY, out var handle))
        return false;

      NativeLibrary.Free(handle);
      return true;
    }
  }

  public byte[]? Load() {
    var id = keyctl_search(_KEY_SPEC_USER_KEYRING, _TYPE, description, 0);
    if (id < 0)
      return null;

    var buffer = new byte[64];
    var length = keyctl_read((int)id, buffer, buffer.Length);
    if (length < 0)
      throw new CryptographicException($"The kernel keyring refused to hand out the thumbnail cache key (errno {Marshal.GetLastPInvokeError()}).");

    var key = buffer.AsSpan(0, (int)Math.Min(length, buffer.Length)).ToArray();
    CryptographicOperations.ZeroMemory(buffer);
    return key;
  }

  public void Save(ReadOnlySpan<byte> key) {
    var copy = key.ToArray();
    try {
      var id = add_key(_TYPE, description, copy, copy.Length, _KEY_SPEC_USER_KEYRING);
      if (id < 0 || keyctl_setperm(id, _POSSESSOR_AND_USER_ALL) < 0)
        throw new CryptographicException($"The kernel keyring refused to keep the thumbnail cache key (errno {Marshal.GetLastPInvokeError()}).");
    } finally {
      CryptographicOperations.ZeroMemory(copy);
    }
  }

  public void Delete() {
    var id = keyctl_search(_KEY_SPEC_USER_KEYRING, _TYPE, description, 0);
    if (id >= 0)
      _ = keyctl_unlink((int)id, _KEY_SPEC_USER_KEYRING);
  }

  // Source-generated marshalling, so the calls survive trimming and native AOT compilation.
  [LibraryImport(_LIBRARY, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
  private static partial int add_key(string type, string description, byte[] payload, nint length, int keyring);

  [LibraryImport(_LIBRARY, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
  private static partial long keyctl_search(int keyring, string type, string description, int destination);

  [LibraryImport(_LIBRARY, SetLastError = true)]
  private static partial long keyctl_read(int id, [Out] byte[] buffer, nint length);

  [LibraryImport(_LIBRARY, SetLastError = true)]
  private static partial long keyctl_setperm(int id, uint permissions);

  [LibraryImport(_LIBRARY, SetLastError = true)]
  private static partial long keyctl_unlink(int id, int keyring);
}

/// <summary>The key sealed with DPAPI for the current Windows user, kept as a blob beside the entries.</summary>
/// <remarks>The blob opens only for the same user on the same machine; copied anywhere else it is noise.</remarks>
[SupportedOSPlatform("windows")]
internal sealed class DpapiKeyStore(FileInfo blob) : ICacheKeyStore {

  private static readonly byte[] _ENTROPY = "Crush.Viewer thumbnail cache"u8.ToArray();

  public string Name => "Windows DPAPI (current user)";

  public byte[]? Load() {
    blob.Refresh();
    return blob.Exists ? ProtectedData.Unprotect(File.ReadAllBytes(blob.FullName), _ENTROPY, DataProtectionScope.CurrentUser) : null;
  }

  public void Save(ReadOnlySpan<byte> key) {
    var copy = key.ToArray();
    try {
      Directory.CreateDirectory(blob.DirectoryName!);
      File.WriteAllBytes(blob.FullName, ProtectedData.Protect(copy, _ENTROPY, DataProtectionScope.CurrentUser));
    } finally {
      CryptographicOperations.ZeroMemory(copy);
    }
  }

  public void Delete() {
    blob.Refresh();
    if (blob.Exists)
      blob.Delete();
  }
}
