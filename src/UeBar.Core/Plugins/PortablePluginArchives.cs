// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Security.Cryptography;
using UeBar.Core.Localization;
using UeBar.Core.Logging;

namespace UeBar.Core.Plugins;

/// <summary>
/// P3-2 "plug and play": a plugin ZIP lying in <c>plugins\</c> next to the portable exe is used without unpacking it
/// there. It is unpacked once into <c>%LOCALAPPDATA%\ueBar\plugin-cache\&lt;id&gt;-&lt;sha256 short&gt;\</c> (works on a
/// write-protected stick: nothing is written next to the exe) and loaded from that folder. The same ZIP again reuses
/// the folder; a changed ZIP gets a new one. Folders no ZIP matches any more are deleted on the next start – only
/// below the cache folder, never anywhere else.
/// </summary>
public sealed class PortablePluginArchives
{
    /// <summary>Largest ZIP file and largest unpacked size of a ZIP next to the exe.</summary>
    public const long MaxBytes = 100L * 1024 * 1024;

    /// <summary>Length of the checksum part of a cache folder's name (hex digits of the ZIP's SHA-256).</summary>
    public const int ShortHashLength = 16;

    /// <summary>Written into a cache folder last – a folder without it was not unpacked completely.</summary>
    public const string CompleteMarker = ".uebar-complete";

    private const string UnpackPrefix = ".unpack-";

    private readonly string _root;
    private readonly IUeLogger _log;

    public PortablePluginArchives(string cacheDirectory, IUeLogger? log = null)
    {
        _root = Path.GetFullPath(cacheDirectory);
        _log = log ?? NullLogger.Instance;
    }

    public string CacheDirectory => _root;

    /// <summary>What became of one ZIP: the folder to load the plugin from, or the reason it is skipped.</summary>
    public sealed record Result(string Archive, string? Directory, string? Problem, bool Reused);

    /// <summary>The ZIP files in a plugins folder (top level only), by name.</summary>
    public static IReadOnlyList<string> Find(string pluginsDirectory)
    {
        try
        {
            return Directory.Exists(pluginsDirectory)
                ? [.. Directory.EnumerateFiles(pluginsDirectory, "*.zip").Order(StringComparer.OrdinalIgnoreCase)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Unpacks a ZIP into the cache – or finds it there already. Never throws because of the ZIP.</summary>
    public Result Prepare(string zipFile)
    {
        string? unpack = null;
        try
        {
            var size = new FileInfo(zipFile).Length;
            if (size > MaxBytes)
            {
                return Skip(zipFile, CoreText.T["Plugin_PackageTooBig"]);
            }

            string hash;
            using (var stream = File.OpenRead(zipFile))
            {
                hash = Convert.ToHexStringLower(SHA256.HashData(stream))[..ShortHashLength];
            }

            if (Existing(hash) is { } cached)
            {
                _log.Debug(null, $"Plugin ZIP {Path.GetFileName(zipFile)}: unchanged, using {cached}");
                return new Result(zipFile, cached, null, Reused: true);
            }

            Directory.CreateDirectory(_root);
            unpack = Path.Combine(_root, UnpackPrefix + Guid.NewGuid().ToString("N"));
            PluginInstaller.Extract(zipFile, unpack, MaxBytes);
            var folder = PluginInstaller.FindManifestFolder(unpack) ?? throw new PluginException(CoreText.T["Plugin_PackageNoManifest"]);
            var manifest = PluginManifest.Load(folder);
            var target = Path.Combine(_root, $"{manifest.Id}-{hash}");
            DeleteBelowRoot(target);
            Directory.Move(folder, target);
            File.WriteAllText(Path.Combine(target, CompleteMarker), Path.GetFileName(zipFile));
            _log.Info(null, $"Plugin ZIP {Path.GetFileName(zipFile)} unpacked to {target}");
            return new Result(zipFile, target, null, Reused: false);
        }
        catch (PluginException ex)
        {
            return Skip(zipFile, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Skip(zipFile, CoreText.T.Format("Plugin_PackageUnreadable", ex.Message));
        }
        finally
        {
            if (unpack is not null)
            {
                DeleteBelowRoot(unpack);
            }
        }
    }

    /// <summary>
    /// Deletes every folder in the cache that is not in <paramref name="keep"/> (ZIPs that are gone or changed, broken
    /// unpacks). Only direct subfolders of the cache folder; a link is removed as a link, its target stays untouched.
    /// </summary>
    public void CleanUp(IEnumerable<string> keep)
    {
        var wanted = new HashSet<string>(keep.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!Directory.Exists(_root))
            {
                return;
            }

            foreach (var directory in Directory.EnumerateDirectories(_root).ToList())
            {
                if (wanted.Contains(Path.GetFullPath(directory)))
                {
                    continue;
                }

                if (DeleteBelowRoot(directory))
                {
                    _log.Info(null, $"Plugin cache removed (no ZIP for it any more): {directory}");
                }
                else
                {
                    _log.Warn(null, $"Plugin cache could not be removed (next start): {directory}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn(null, $"Plugin cache could not be cleaned up: {ex.Message}");
        }
    }

    private string? Existing(string hash)
    {
        if (!Directory.Exists(_root))
        {
            return null;
        }

        return Directory.EnumerateDirectories(_root, "*-" + hash)
            .FirstOrDefault(d => !Path.GetFileName(d).StartsWith('.') && File.Exists(Path.Combine(d, CompleteMarker)) && File.Exists(Path.Combine(d, PluginManifest.FileName)));
    }

    private Result Skip(string zipFile, string problem)
    {
        _log.Warn(null, $"Plugin ZIP {Path.GetFileName(zipFile)} skipped: {problem}");
        return new Result(zipFile, null, problem, Reused: false);
    }

    /// <summary>Deletes a folder, but only one directly below the cache folder; a link is removed, not followed.</summary>
    private bool DeleteBelowRoot(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (!string.Equals(Path.GetDirectoryName(full), _root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Not inside the plugin cache: {full}");
        }

        try
        {
            if (!Directory.Exists(full))
            {
                return true;
            }

            if (new DirectoryInfo(full).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(full, recursive: false);
                return true;
            }

            // Marker first: a folder that could only be deleted partly is never taken for complete again.
            File.Delete(Path.Combine(full, CompleteMarker));
            Directory.Delete(full, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
