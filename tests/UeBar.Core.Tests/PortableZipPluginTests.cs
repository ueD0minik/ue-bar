// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO.Compression;
using UeBar.Core.Plugins;

namespace UeBar.Core.Tests;

/// <summary>
/// P3-2 "plug and play": a plugin ZIP put into <c>plugins\</c> next to the portable exe works without unpacking it. It is
/// unpacked into the plugin cache (<c>&lt;id&gt;-&lt;sha256 short&gt;</c>), reused while unchanged, asked for like any added
/// plugin, and its cache folder goes away with the ZIP. Nothing is ever written next to the exe.
/// </summary>
[Trait("Category", "Slow")]
public sealed class PortableZipPluginTests
{
    /// <summary>A plugin folder made into a ZIP next to the exe: files right in the ZIP, or in one folder named after the ID.</summary>
    private static string Zip(PluginSandbox box, string id, bool inFolder, string version = "1.0.0", string? name = null, string sdkVersion = "1.0")
    {
        var source = box.Add(Path.Combine(box.Root, "build-" + Guid.NewGuid().ToString("N")), id, sdkVersion: sdkVersion, version: version);
        Directory.CreateDirectory(box.Portable);
        var zip = Path.Combine(box.Portable, name ?? $"ueBar-plugin-{id}-{version}.zip");
        File.Delete(zip);
        ZipFile.CreateFromDirectory(source, zip, CompressionLevel.Fastest, includeBaseDirectory: inFolder);
        return zip;
    }

    private static List<string> FilesNextToTheExe(PluginSandbox box) =>
        [.. Directory.GetFiles(box.Portable, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_zip_next_to_the_exe_asks_once_and_loads_from_the_cache(bool inFolder)
    {
        using var box = new PluginSandbox();
        var zip = Zip(box, "zipped", inFolder);
        var before = FilesNextToTheExe(box);

        var host = box.Host(portable: true);
        var plugin = Assert.Single(host.Discover());
        Assert.Equal((PluginOrigin.Portable, PluginState.NeedsApproval, zip), (plugin.Origin, plugin.State, plugin.Archive));
        Assert.Equal(box.Cache, Path.GetDirectoryName(plugin.Directory));
        Assert.Matches(@"^zipped-[0-9a-f]{16}$", Path.GetFileName(plugin.Directory));
        Assert.False(plugin.IsVerifiedBundled);

        host.Decide(plugin, allow: true);
        await host.LoadAsync();
        Assert.Equal(PluginState.Loaded, plugin.State);
        Assert.Equal(before, FilesNextToTheExe(box)); // nothing unpacked or written next to the exe
        Assert.False(Directory.Exists(Path.Combine(box.User, "zipped"))); // nothing installed

        // Second start: no new question.
        Assert.Equal(PluginState.Pending, Assert.Single(box.Host(portable: true).Discover()).State);
    }

    [Fact]
    public void An_unchanged_zip_reuses_its_cache_folder()
    {
        using var box = new PluginSandbox();
        Zip(box, "reused", inFolder: true);
        var first = Assert.Single(box.Host(portable: true).Discover());
        var sentinel = Path.Combine(first.Directory, "sentinel.txt");
        File.WriteAllText(sentinel, "still here");
        var unpackedBefore = box.Log.Entries.Count(e => e.Message.Contains("unpacked to", StringComparison.Ordinal));

        var second = Assert.Single(box.Host(portable: true).Discover());
        Assert.Equal(first.Directory, second.Directory);
        Assert.True(File.Exists(sentinel)); // not unpacked again
        Assert.Equal(unpackedBefore, box.Log.Entries.Count(e => e.Message.Contains("unpacked to", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_changed_zip_gets_a_new_cache_folder_and_asks_again()
    {
        using var box = new PluginSandbox();
        Zip(box, "changing", inFolder: true, name: "changing.zip");
        var host = box.Host(portable: true);
        var first = Assert.Single(host.Discover());
        host.Decide(first, allow: true);

        Zip(box, "changing", inFolder: true, version: "1.1.0", name: "changing.zip"); // other plugin.json = other code checksum
        var second = Assert.Single(box.Host(portable: true).Discover());
        Assert.NotEqual(first.Directory, second.Directory);
        Assert.Equal(PluginState.NeedsApproval, second.State);
        Assert.True(second.FilesChanged);
        Assert.False(Directory.Exists(first.Directory)); // the old cache folder is cleaned up
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("sub/../../evil.dll")]
    [InlineData("/absolute.dll")]
    [InlineData("C:/absolute.dll")]
    [InlineData("plugin.json:stream")]
    [InlineData("shortcut.lnk")]
    [InlineData("link")]
    public void An_unsafe_zip_is_skipped_with_a_reason(string entryName)
    {
        using var box = new PluginSandbox();
        var source = box.Add(Path.Combine(box.Root, "build"), "unsafe");
        Directory.CreateDirectory(box.Portable);
        var zip = Path.Combine(box.Portable, "unsafe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(source))
            {
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
            }

            var entry = archive.CreateEntry(entryName);
            if (entryName == "link")
            {
                entry.ExternalAttributes = unchecked((int)0xA1FF0000); // Unix symbolic link
            }

            using var writer = new StreamWriter(entry.Open());
            writer.Write("C:/Windows");
        }

        var plugin = Assert.Single(box.Host(portable: true).Discover());
        Assert.Equal((PluginState.Error, zip), (plugin.State, plugin.Archive));
        Assert.Contains(Localization.CoreText.T["Plugin_PackageUnsafe"], plugin.Problem!, StringComparison.Ordinal);
        Assert.Contains(box.Log.Entries, e => e.Message.Contains("unsafe.zip skipped", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(box.Root, "local", "evil.dll")));
        Assert.False(File.Exists(Path.Combine(box.Root, "evil.dll")));
        Assert.Empty(Directory.GetDirectories(box.Cache)); // nothing left in the cache
    }

    [Fact]
    public void A_zip_that_unpacks_to_more_than_the_limit_is_skipped()
    {
        using var box = new PluginSandbox();
        var source = box.Add(Path.Combine(box.Root, "build"), "huge");
        Directory.CreateDirectory(box.Portable);
        var zip = Path.Combine(box.Portable, "huge.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(source))
            {
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
            }

            using var stream = archive.CreateEntry("zeros.bin", CompressionLevel.Fastest).Open();
            var block = new byte[1024 * 1024];
            for (var i = 0; i <= PortablePluginArchives.MaxBytes / block.Length; i++)
            {
                stream.Write(block);
            }
        }

        Assert.True(new FileInfo(zip).Length < PortablePluginArchives.MaxBytes); // small ZIP, big content
        var plugin = Assert.Single(box.Host(portable: true).Discover());
        Assert.Equal(PluginState.Error, plugin.State);
        Assert.Contains(Localization.CoreText.T["Plugin_PackageTooBig"], plugin.Problem!, StringComparison.Ordinal);
    }

    [Fact]
    public void Folder_and_zip_with_the_same_id_the_higher_version_wins()
    {
        using var box = new PluginSandbox();
        box.Add(box.Portable, "twice", version: "1.0.0");
        var zip = Zip(box, "twice", inFolder: true, version: "1.1.0");

        var plugins = box.Host(portable: true).Discover();
        var used = Assert.Single(plugins, p => !p.IsDuplicate);
        var ignored = Assert.Single(plugins, p => p.IsDuplicate);
        Assert.Equal((zip, "1.1.0"), (used.Archive, used.Manifest!.Version));
        Assert.Null(ignored.Archive);
        Assert.Same(used, ignored.SupersededBy);
        Assert.Contains("1.1.0", ignored.Problem!, StringComparison.Ordinal);
        Assert.Contains(box.Log.Entries, e => e.Message.Contains("more than once", StringComparison.Ordinal));
    }

    [Fact]
    public void Same_version_as_folder_and_zip_the_folder_wins()
    {
        using var box = new PluginSandbox();
        var folder = box.Add(box.Portable, "same", version: "2.0.0");
        Zip(box, "same", inFolder: false, version: "2.0.0");

        var used = Assert.Single(box.Host(portable: true).Discover(), p => !p.IsDuplicate);
        Assert.Equal((folder, (string?)null), (used.Directory, used.Archive));
    }

    [Fact]
    public void Two_zips_with_the_same_id_the_higher_version_wins()
    {
        using var box = new PluginSandbox();
        Zip(box, "two", inFolder: true, version: "1.9.0");
        var newer = Zip(box, "two", inFolder: true, version: "1.10.0");

        var plugins = box.Host(portable: true).Discover();
        Assert.Equal(newer, Assert.Single(plugins, p => !p.IsDuplicate).Archive);
        Assert.NotNull(Assert.Single(plugins, p => p.IsDuplicate).SupersededBy);
    }

    [Fact]
    public void A_higher_version_that_does_not_load_gives_way_to_the_next_older_one()
    {
        // P3-3: the newest version that also loads wins.
        using var box = new PluginSandbox();
        var folder = box.Add(box.Portable, "fallback", version: "1.0.0");
        var newer = Zip(box, "fallback", inFolder: true, version: "1.2.0", sdkVersion: "1.99");
        var newest = Zip(box, "fallback", inFolder: true, version: "2.0.0", sdkVersion: "2.0");

        var plugins = box.Host(portable: true).Discover();
        var used = Assert.Single(plugins, p => !p.IsDuplicate);
        Assert.Equal((folder, "1.0.0", PluginState.NeedsApproval), (used.Directory, used.Manifest!.Version, used.State));
        var ignored = plugins.Where(p => p.IsDuplicate).OrderBy(p => p.Archive, StringComparer.Ordinal).ToList();
        Assert.Equal([newer, newest], ignored.Select(p => p.Archive).Order(StringComparer.Ordinal));
        Assert.All(ignored, p =>
        {
            Assert.Same(used, p.SupersededBy);
            Assert.Equal(PluginState.Incompatible, p.State);
            Assert.Contains("1.0.0", p.Problem!, StringComparison.Ordinal);
        });
        Assert.Contains(box.Log.Entries, e => e.Message.Contains("does not load – using the older 1.0.0", StringComparison.Ordinal));
    }

    [Fact]
    public void If_no_copy_loads_the_highest_version_is_shown_with_its_problem()
    {
        using var box = new PluginSandbox();
        box.Add(box.Portable, "none", version: "1.0.0", sdkVersion: "1.99");
        var newer = Zip(box, "none", inFolder: true, version: "1.1.0", sdkVersion: "1.99");

        var plugins = box.Host(portable: true).Discover();
        var used = Assert.Single(plugins, p => !p.IsDuplicate);
        Assert.Equal((newer, PluginState.Incompatible), (used.Archive, used.State));
        Assert.Same(used, Assert.Single(plugins, p => p.IsDuplicate).SupersededBy);
    }

    [Fact]
    public void Cache_folders_without_their_zip_are_removed_and_nothing_else()
    {
        using var box = new PluginSandbox();
        var zip = Zip(box, "gone", inFolder: true);
        var plugin = Assert.Single(box.Host(portable: true).Discover());
        var broken = Directory.CreateDirectory(Path.Combine(box.Cache, ".unpack-left-over")).FullName;
        var neighbour = Directory.CreateDirectory(Path.Combine(box.Root, "local", "builtin-plugins", "keep")).FullName;

        File.Delete(zip);
        Assert.Empty(box.Host(portable: true).Discover());
        Assert.False(Directory.Exists(plugin.Directory));
        Assert.False(Directory.Exists(broken));
        Assert.True(Directory.Exists(neighbour)); // only below plugin-cache
        Assert.Contains(box.Log.Entries, e => e.Message.Contains("Plugin cache removed", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_plugins_folder_the_cache_is_emptied()
    {
        using var box = new PluginSandbox();
        Zip(box, "stick", inFolder: true);
        var plugin = Assert.Single(box.Host(portable: true).Discover());

        Directory.Delete(box.Portable, recursive: true); // other stick, no plugins folder
        Assert.Empty(box.Host(portable: true).Discover());
        Assert.False(Directory.Exists(plugin.Directory));
    }

    [Fact]
    public async Task A_zip_on_a_write_protected_stick_works()
    {
        using var box = new PluginSandbox();
        var zip = Zip(box, "readonlyzip", inFolder: true);
        var before = FilesNextToTheExe(box);
        File.SetAttributes(zip, FileAttributes.ReadOnly);
        var folder = new DirectoryInfo(box.Portable);
        folder.Attributes |= FileAttributes.ReadOnly;
        try
        {
            var host = box.Host(portable: true);
            var plugin = Assert.Single(host.Discover());
            host.Decide(plugin, allow: true);
            await host.LoadAsync();
            Assert.Equal(PluginState.Loaded, plugin.State);
            Assert.Equal(before, FilesNextToTheExe(box));
        }
        finally
        {
            folder.Attributes &= ~FileAttributes.ReadOnly;
            File.SetAttributes(zip, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Unpacked_into_the_plugins_folder_it_is_the_same_plugin_no_new_question()
    {
        using var box = new PluginSandbox();
        var zip = Zip(box, "same-files", inFolder: true);
        var host = box.Host(portable: true);
        host.Decide(Assert.Single(host.Discover()), allow: true);

        // Dominik's way 2: unzip into plugins\ – the ZIP holds a folder named after the ID.
        ZipFile.ExtractToDirectory(zip, box.Portable);
        File.Delete(zip);
        var plugin = Assert.Single(box.Host(portable: true).Discover());
        Assert.Equal((Path.Combine(box.Portable, "same-files"), (string?)null, PluginState.Pending), (plugin.Directory, plugin.Archive, plugin.State));
    }

    [Fact]
    public void Without_a_cache_folder_zips_are_ignored()
    {
        using var box = new PluginSandbox();
        Zip(box, "nocache", inFolder: true);
        var host = new PluginHost(
            new PluginHostOptions { UserDirectory = box.User, PortableDirectory = box.Portable },
            box.State,
            new PluginTrustStore(box.TrustFile, box.Log),
            box.Log);
        Assert.Empty(host.Discover());
    }
}
