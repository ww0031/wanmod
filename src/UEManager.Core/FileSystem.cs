using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace UEManager.Core;

internal static class FileSystem
{
    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    /// <summary>Files Unreal Engine mounts: a .pak, or an IoStore .utoc/.ucas pair.</summary>
    public static readonly string[] PackageExtensions = [".pak", ".utoc", ".ucas"];

    public static readonly string[] IoStoreExtensions = [".utoc", ".ucas"];

    /// <summary>A package's signature, which goes where the package goes.</summary>
    public static readonly string[] SignatureExtensions = [".sig"];

    public static bool HasExtension(string path, string[] extensions) =>
        extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether two paths name the same folder, whatever the case and a trailing separator.</summary>
    public static bool IsSameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// Gives a file a second name (a hard link), so its content is on the disk once under both. Windows does that
    /// only within one drive, and only on a drive formatted as NTFS.
    /// </summary>
    /// <param name="link">The new name; no file may be there.</param>
    /// <returns>False when Windows refuses, as from one drive to another: the caller copies the file instead.</returns>
    public static bool TryLink(string existing, string link) => CreateHardLink(link, existing, IntPtr.Zero);

    /// <summary>Whether a file in a folder can get a second name there, which its drive decides: tried on an empty file.</summary>
    public static bool CanLink(string folder)
    {
        var probe = Path.Combine(folder, $".link-test-{Guid.NewGuid():N}");
        File.WriteAllText(probe, "");
        try
        {
            return TryLink(probe, probe + "-2");
        }
        finally
        {
            TryDeleteFile(probe + "-2");
            TryDeleteFile(probe);
        }
    }

    /// <summary>Whether two paths are names of one file on the disk, as after <see cref="TryLink"/>.</summary>
    public static bool IsSameFile(string a, string b)
    {
        using var first = File.OpenHandle(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var second = File.OpenHandle(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return GetFileInformationByHandle(first, out var one) && GetFileInformationByHandle(second, out var other)
            && (one.Volume, one.IndexHigh, one.IndexLow) == (other.Volume, other.IndexHigh, other.IndexLow);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileIdentity identity);

    /// <summary>
    /// What names one file in Windows' BY_HANDLE_FILE_INFORMATION: the drive's serial number and the file's index on
    /// that drive. The other fields, as its times and size, are left out.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileIdentity
    {
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(44)] public uint IndexHigh;
        [FieldOffset(48)] public uint IndexLow;
    }

    /// <summary>A name usable as a file or folder name: characters Windows refuses are dropped.</summary>
    public static string SafeName(string name, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.');
        return safe.Length > 0 ? safe : fallback;
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Folder '{path}' could not be removed: {ex.Message}");
        }
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"File '{path}' could not be removed: {ex.Message}");
        }
    }
}
