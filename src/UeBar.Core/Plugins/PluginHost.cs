// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.Reflection;
using UeBar.Core.Localization;
using UeBar.Core.Logging;
using UeBar.Core.Modules;
using UeBar.Core.Settings;
using UeBar.Sdk;

namespace UeBar.Core.Plugins;

public enum PluginOrigin
{
    /// <summary>Comes with ue Bar (<c>&lt;app folder&gt;\plugins</c>).</summary>
    Bundled,

    /// <summary>Added by the user (<c>%APPDATA%\ueBar\plugins</c>).</summary>
    Installed,

    /// <summary>
    /// P3-1: next to the portable exe (<c>&lt;exe folder&gt;\plugins</c>, e.g. on a USB stick) – used where it is, never
    /// copied, never removed by the app, never trusted as bundled: confirmed like any added plugin. P3-2: a folder or a
    /// plugin ZIP lying there (<see cref="PluginInfo.Archive"/>, unpacked into the plugin cache).
    /// </summary>
    Portable,
}

public enum PluginState
{
    /// <summary>Found and fine – will be loaded by <see cref="PluginHost.LoadAsync"/>.</summary>
    Pending,

    /// <summary>Module created; its further life is the module registry's business.</summary>
    Loaded,

    /// <summary>Switched off in the settings – not loaded.</summary>
    Disabled,

    /// <summary>Not bundled and no (valid) decision yet – the user has to allow it first.</summary>
    NeedsApproval,

    /// <summary>The user chose "do not load".</summary>
    Refused,

    /// <summary>Made for another contract version (<see cref="CoreApiVersion"/>).</summary>
    Incompatible,

    /// <summary>Broken, in conflict with another plugin, or failed while loading.</summary>
    Error,
}

/// <summary>A plugin folder and what became of it.</summary>
public sealed class PluginInfo
{
    internal PluginInfo(string id, string directory, PluginOrigin origin)
    {
        Id = id;
        Directory = directory;
        Origin = origin;
    }

    /// <summary>Plugin ID = module ID. Not unique in the list if two folders claim the same ID.</summary>
    public string Id { get; }

    public string Directory { get; }

    public PluginOrigin Origin { get; }

    /// <summary>
    /// P3-2: the plugin ZIP next to the portable exe this plugin comes from (<see cref="Directory"/> is then its folder in
    /// the plugin cache); null for a plugin folder.
    /// </summary>
    public string? Archive { get; internal set; }

    /// <summary>null if plugin.json is missing or unreadable.</summary>
    public PluginManifest? Manifest { get; internal set; }

    public PluginState State { get; internal set; } = PluginState.Error;

    /// <summary>Reason for <see cref="PluginState.Error"/>/<see cref="PluginState.Incompatible"/> in the UI language.</summary>
    public string? Problem { get; internal set; }

    /// <summary>Checksum of the code files (see <see cref="PluginHash"/>); empty if the folder is unreadable.</summary>
    public string Hash { get; internal set; } = "";

    /// <summary>Bundled and unchanged since ue Bar was built.</summary>
    public bool IsVerifiedBundled { get; internal set; }

    /// <summary>The files changed since the user's last decision (or since the build, for bundled plugins).</summary>
    public bool FilesChanged { get; internal set; }

    /// <summary>Another plugin with the same ID was found first; this one is ignored.</summary>
    public bool IsDuplicate { get; internal set; }

    /// <summary>
    /// P3-2: the same plugin is next to the portable exe more than once and this copy lost (lower version, or the same
    /// version as a ZIP next to a folder) – not an error, only a hint. Null otherwise.
    /// </summary>
    public PluginInfo? SupersededBy { get; internal set; }

    /// <summary>Saved on/off setting (a plugin without one is on).</summary>
    public bool IsEnabled { get; internal set; } = true;

    public IModule? Module { get; internal set; }

    /// <summary>The user removed it while it was loaded – the folder is deleted on the next start.</summary>
    public bool RemovalPending { get; internal set; }

    /// <summary>A newer package was added while it was loaded – this version takes its place on the next start.</summary>
    public string? UpdatePendingVersion { get; internal set; }

    public string DisplayName => Manifest?.DisplayName() ?? Id;
}

public sealed class PluginHostOptions
{
    /// <summary>Folder with the plugins that come with ue Bar; null = none.</summary>
    public string? BundledDirectory { get; init; }

    /// <summary>Checksums of the bundled plugins (written at build time).</summary>
    public BundledPluginList BundledList { get; init; } = BundledPluginList.Empty;

    /// <summary>Folder with the plugins the user added.</summary>
    public required string UserDirectory { get; init; }

    /// <summary>P3-1: plugins next to the portable exe (read only, may be write-protected); null = none.</summary>
    public string? PortableDirectory { get; init; }

    /// <summary>
    /// P3-2: where plugin ZIPs next to the portable exe are unpacked (<c>%LOCALAPPDATA%\ueBar\plugin-cache</c>); null = ZIPs
    /// there are ignored. Folders in it that no ZIP matches any more are removed by <see cref="PluginHost.Discover"/>.
    /// </summary>
    public string? PortableCacheDirectory { get; init; }

    /// <summary>Contract version of this app.</summary>
    public Version ApiVersion { get; init; } = CoreApiVersion.Version;

    /// <summary>
    /// A plugin that does not finish loading (constructor) within this time counts as failed. P2-5-Fix 2: 45 s
    /// instead of 15 s – loading maps the plugin's DLLs, and the virus scanner's cloud check of a DLL alone can
    /// take 15 s; a plugin must not fail because of that.
    /// </summary>
    public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>Checksums of unchanged files from the last start (P2-5-Fix 1); none = every file is hashed.</summary>
    public PluginHashCache HashCache { get; init; } = PluginHashCache.None;
}

/// <summary>
/// Finds, checks and loads plugins (SPEC 4.4). Three steps, so that the app can ask the user in
/// between: <see cref="Discover"/> (reads <c>plugin.json</c>, runs no plugin code) →
/// <see cref="Decide"/> for every plugin in <see cref="PluginState.NeedsApproval"/> →
/// <see cref="LoadAsync"/>. Nothing here throws because of a plugin: a broken one gets the state
/// <see cref="PluginState.Error"/> with a reason and the app keeps running (SPEC 4.6).
/// </summary>
public sealed class PluginHost
{
    private readonly PluginHostOptions _options;
    private readonly IModuleEnabledLookup? _enabled;
    private readonly PluginTrustStore _trust;
    private readonly IUeLogger _log;
    private List<PluginInfo> _plugins = [];

    public PluginHost(PluginHostOptions options, IModuleEnabledLookup? enabled, PluginTrustStore trust, IUeLogger? log = null)
    {
        _options = options;
        _enabled = enabled;
        _trust = trust;
        _log = log ?? NullLogger.Instance;
        Installer = new PluginInstaller(options.UserDirectory, IsBundledId, options.ApiVersion, _log) { HashCache = options.HashCache };
    }

    /// <summary>Opens and checks plugin packages (ZIP/folder) for <see cref="Install"/>.</summary>
    public PluginInstaller Installer { get; }

    public PluginHostOptions Options => _options;

    public PluginTrustStore Trust => _trust;

    /// <summary>All plugin folders found: bundled first (order of the build list), then installed by ID.</summary>
    public IReadOnlyList<PluginInfo> Plugins => _plugins;

    /// <summary>The plugin that owns an ID (the first one found).</summary>
    public PluginInfo? Find(string id) =>
        _plugins.FirstOrDefault(p => !p.IsDuplicate && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Does a plugin with this ID come with ue Bar?</summary>
    public bool IsBundledId(string id) =>
        _plugins.Any(p => p.Origin == PluginOrigin.Bundled && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Saved on/off setting right now (may differ from what was loaded at the start).</summary>
    public bool IsEnabledNow(PluginInfo plugin) => _enabled?.GetModuleEnabled(plugin.Id) ?? true;

    /// <summary>Is a change waiting that only takes effect when the app starts again?</summary>
    public bool RestartNeeded => _plugins.Any(p =>
        p.RemovalPending
        || p.UpdatePendingVersion is not null
        || p.State == PluginState.Pending
        || (p.State == PluginState.Disabled && !p.IsDuplicate && IsEnabledNow(p)));

    /// <summary>Did the user decide about this plugin before, with other files?</summary>
    public bool IsChanged(PluginPackage package) => _trust.HasOtherDecision(package.Manifest.Id, package.Hash);

    /// <summary>
    /// Adds a checked package to the user's plugins. Call it only after the user allowed the plugin –
    /// the permission is remembered with the checksum. The plugin is loaded on the next start; if a
    /// plugin with this ID is loaded right now, the new version replaces it then.
    /// </summary>
    public PluginInfo Install(PluginPackage package) => Register(package, InstallFiles(package));

    /// <summary>
    /// P3-3-Fix 2: the file work of <see cref="Install"/> – copying, checksums for the next start. Slow when a virus
    /// scanner looks at the new files, so the app calls it in the background and then <see cref="Register"/>.
    /// </summary>
    public (string Target, bool ReplacesLoaded) InstallFiles(PluginPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var id = package.Manifest.Id;
        var existing = _plugins.FirstOrDefault(p => p.Origin == PluginOrigin.Installed && !p.IsDuplicate && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        var loaded = existing?.State == PluginState.Loaded;
        return (Installer.Install(package, replacesLoaded: loaded), loaded);
    }

    /// <summary>The second half of <see cref="Install"/>: the permission and the list of plugins (on the app's thread).</summary>
    public PluginInfo Register(PluginPackage package, (string Target, bool ReplacesLoaded) files)
    {
        ArgumentNullException.ThrowIfNull(package);
        var id = package.Manifest.Id;
        var existing = _plugins.FirstOrDefault(p => p.Origin == PluginOrigin.Installed && !p.IsDuplicate && string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        var (target, loaded) = files;
        _trust.Set(id, package.Hash, allowed: true, package.Manifest.DisplayName(), package.Manifest.Version);
        if (loaded)
        {
            existing!.UpdatePendingVersion = package.Manifest.Version;
            existing.RemovalPending = false;
            try
            {
                File.Delete(Path.Combine(existing.Directory, PluginHash.RemoveMarker));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the staged update replaces the folder anyway
            }

            return existing;
        }

        if (existing is not null)
        {
            _plugins.Remove(existing);
        }

        var added = Inspect(target, PluginOrigin.Installed, _plugins);
        _plugins.Add(added);
        return added;
    }

    /// <summary>
    /// Removes an installed plugin and forgets the permission. Returns true if it is gone now, false if
    /// it is loaded and its folder is deleted on the next start.
    /// </summary>
    public bool Uninstall(PluginInfo plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var gone = Installer.Remove(plugin);
        if (!plugin.IsDuplicate)
        {
            _trust.Remove(plugin.Id);
        }

        plugin.UpdatePendingVersion = null;
        if (gone)
        {
            _plugins.Remove(plugin);
        }
        else
        {
            plugin.RemovalPending = true;
        }

        return gone;
    }

    /// <summary>
    /// Looks at all plugin folders. Applies removals/updates that were waiting for a restart first.
    /// No plugin code runs.
    /// </summary>
    public IReadOnlyList<PluginInfo> Discover()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        // P2-5-Fix 2: if discovering takes long, say which step it is in (once after 3 s, once after 10 s).
        using var busy = new Timer(_ => _log.Info(null, $"Startup: plugin discovery still busy after {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds:0} s – now: {Volatile.Read(ref _currentStep)}"), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7));
        Step(null, "checksum cache read", _options.HashCache.Load);
        Step(null, "pending removals and updates", () => PluginInstaller.ApplyPending(_options.UserDirectory, _log, _options.HashCache));

        var found = new List<PluginInfo>();
        var bundled = Step(null, "bundled folders listed", () => BundledFolders().ToList());
        foreach (var directory in bundled)
        {
            found.Add(Timed(directory, () => Inspect(directory, PluginOrigin.Bundled, found)));
        }

        // P3-1: plugins next to the portable exe – after the bundled ones, before the user's. P3-2: folders and ZIPs.
        DiscoverPortable(found);

        var installed = Step(null, "user plugin folders listed", () => Folders(_options.UserDirectory).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList());
        foreach (var directory in installed)
        {
            found.Add(Timed(directory, () => Inspect(directory, PluginOrigin.Installed, found)));
        }

        _sharedVerified = Step(null, "shared assemblies checked", VerifyShared);
        Step(null, "checksum cache saved", _options.HashCache.Save);
        busy.Change(Timeout.Infinite, Timeout.Infinite);
        var (hits, misses) = _options.HashCache.Stats;
        _log.Debug(null, $"Startup: plugins discovered in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms (checksums and checks: {hits} from the cache, {misses} done again)");

        _plugins = found;
        foreach (var plugin in found)
        {
            var version = plugin.Manifest is { } m ? $" {m.Version} (API {m.SdkVersionText})" : "";
            var origin = plugin.Archive is null ? plugin.Origin.ToString().ToLowerInvariant() : "portable zip";
            var where = plugin.Archive is { } zip && !string.Equals(zip, plugin.Directory, StringComparison.OrdinalIgnoreCase) ? $"{zip} → {plugin.Directory}" : plugin.Directory;
            var line = $"Plugin '{plugin.Id}'{version}, {origin}: {plugin.State}{(plugin.Problem is null ? "" : " – " + plugin.Problem)} [{where}]";
            if (plugin.State is PluginState.Error or PluginState.Incompatible)
            {
                _log.Warn(null, line);
            }
            else
            {
                _log.Info(null, line);
            }
        }

        return found;
    }

    /// <summary>
    /// P3-2: folders and plugin ZIPs next to the portable exe. A ZIP is unpacked into the plugin cache (or found there);
    /// a broken one is listed as an error and skipped. If an ID is there more than once, the higher version that also
    /// loads is used (P3-3), with the same version the folder before the ZIP; the others are shown with a hint and logged.
    /// </summary>
    private void DiscoverPortable(List<PluginInfo> found)
    {
        var candidates = new List<(string Directory, string? Archive)>();
        if (_options.PortableDirectory is { Length: > 0 } root)
        {
            var folders = Step(null, "portable plugin folders listed", () => Folders(root).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList());
            candidates.AddRange(folders.Select(d => (d, (string?)null)));
            if (_options.PortableCacheDirectory is { Length: > 0 })
            {
                foreach (var zip in Step(null, "portable plugin ZIPs listed", () => PortablePluginArchives.Find(root)))
                {
                    var result = Step(Path.GetFileName(zip), "ZIP unpacked or found in the cache", () => PortableArchives!.Prepare(zip));
                    if (result.Directory is { } directory)
                    {
                        candidates.Add((directory, zip));
                    }
                    else
                    {
                        found.Add(new PluginInfo(Path.GetFileNameWithoutExtension(zip).ToLowerInvariant(), zip, PluginOrigin.Portable)
                        {
                            Archive = zip,
                            Problem = CoreText.T.Format("Plugin_ZipSkipped", Path.GetFileName(zip), result.Problem),
                            State = PluginState.Error,
                        });
                    }
                }
            }
        }

        // Clean up even without a plugins folder: then no cached ZIP is needed any more.
        if (PortableArchives is { } archives)
        {
            Step(null, "plugin cache cleaned up", () => archives.CleanUp(candidates.Where(c => c.Archive is not null).Select(c => c.Directory)));
        }

        // Who wins an ID: higher version, then folder before ZIP, then by name.
        var ranked = candidates
            .Select(c => (c.Directory, c.Archive, Manifest: TryManifest(c.Directory)))
            .OrderBy(c => c.Manifest?.Id ?? Path.GetFileName(c.Directory), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(c => c.Manifest is { } m ? ParseVersion(m.Version) : new Version(0, 0))
            .ThenBy(c => c.Archive is null ? 0 : 1)
            .ThenBy(c => c.Archive ?? c.Directory, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // P3-3: the newest version that also loads wins – a higher one that cannot load (e.g. it needs a newer
        // interface) gives way to the next older one, and says why.
        foreach (var group in ranked.GroupBy(c => c.Manifest?.Id ?? Path.GetFileName(c.Directory), StringComparer.OrdinalIgnoreCase))
        {
            var copies = new List<PluginInfo>();
            foreach (var (directory, archive, _) in group)
            {
                var copy = Timed(directory, () => Inspect(directory, PluginOrigin.Portable, found));
                copy.Archive = archive;
                copies.Add(copy);
            }

            var winner = copies.FirstOrDefault(p => !p.IsDuplicate && p.State is not (PluginState.Error or PluginState.Incompatible))
                ?? copies.FirstOrDefault(p => !p.IsDuplicate);
            foreach (var plugin in copies)
            {
                if (winner is not null && !ReferenceEquals(plugin, winner))
                {
                    var newerButBroken = plugin.State is PluginState.Error or PluginState.Incompatible && !plugin.IsDuplicate
                        && ParseVersion(plugin.Manifest?.Version ?? "") > ParseVersion(winner.Manifest?.Version ?? "");
                    var reason = plugin.Problem;
                    plugin.IsDuplicate = true;
                    plugin.SupersededBy = winner;
                    plugin.State = plugin.State == PluginState.Incompatible ? PluginState.Incompatible : PluginState.Error;
                    plugin.Problem = newerButBroken
                        ? CoreText.T.Format("Plugin_PortableNewerFails", plugin.Manifest?.Version ?? "?", Source(plugin), reason ?? "", winner.Manifest?.Version ?? "?", Source(winner))
                        : CoreText.T.Format("Plugin_PortableTwice", plugin.Manifest?.Version ?? "?", Source(plugin), winner.Manifest?.Version ?? "?", Source(winner));
                    _log.Info(null, newerButBroken
                        ? $"Plugin '{plugin.Id}': {plugin.Manifest?.Version} ({Source(plugin)}) does not load – using the older {winner.Manifest?.Version} ({Source(winner)})"
                        : $"Plugin '{plugin.Id}' is next to the exe more than once – using {winner.Manifest?.Version} ({Source(winner)}), ignoring {plugin.Manifest?.Version} ({Source(plugin)})");
                }

                found.Add(plugin);
            }
        }

        static string Source(PluginInfo p) => p.Archive is { } zip ? Path.GetFileName(zip) : Path.GetFileName(p.Directory) + Path.DirectorySeparatorChar;
    }

    private PortablePluginArchives? _archives;

    /// <summary>The plugin cache for ZIPs next to the portable exe; null when the app has none.</summary>
    public PortablePluginArchives? PortableArchives => _options.PortableCacheDirectory is { Length: > 0 } cache
        ? _archives ??= new PortablePluginArchives(cache, _log)
        : null;

    private static PluginManifest? TryManifest(string directory)
    {
        try
        {
            return PluginManifest.Load(directory);
        }
        catch (PluginException)
        {
            return null;
        }
    }

    /// <summary>"1.2.3" (a "-beta" or "+build" part is ignored); unreadable = 0.0.</summary>
    internal static Version ParseVersion(string text)
    {
        var plain = text.Split('-', '+')[0].Trim();
        return Version.TryParse(plain, out var version) ? version : new Version(0, 0);
    }

    /// <summary>The user's answer for a plugin in <see cref="PluginState.NeedsApproval"/> (remembered with the checksum).</summary>
    public void Decide(PluginInfo plugin, bool allow)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        if (plugin.State is not (PluginState.NeedsApproval or PluginState.Refused))
        {
            return;
        }

        _trust.Set(plugin.Id, plugin.Hash, allow, plugin.Manifest?.DisplayName(), plugin.Manifest?.Version);
        plugin.FilesChanged = false;
        plugin.State = allow ? PluginState.Pending : PluginState.Refused;
    }

    /// <summary>Loads every plugin in <see cref="PluginState.Pending"/>: own load context, create the module.</summary>
    public async Task LoadAsync()
    {
        // P2-5: copies of assemblies that may exist only once per process – the highest version is shared.
        // P2-5-Fix 1: the bundled plugins bring them once, in plugins\.shared (only if they match the list).
        if (_sharedVerified is { } shared)
        {
            ProcessWideAssemblies.Offer(shared);
        }

        foreach (var plugin in _plugins.Where(p => p.State == PluginState.Pending))
        {
            ProcessWideAssemblies.Offer(plugin.Directory);
        }

        foreach (var plugin in _plugins.Where(p => p.State == PluginState.Pending).ToList())
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                // On the thread pool with a time limit: a constructor that hangs must not hang the app.
                plugin.Module = await Task.Run(() => CreateModule(plugin)).WaitAsync(_options.LoadTimeout).ConfigureAwait(false);
                plugin.State = PluginState.Loaded;
                _log.Info(plugin.Id, $"Plugin loaded in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            }
            catch (PluginException ex)
            {
                Fail(plugin, ex.Message, ex.InnerException);
            }
            catch (TimeoutException)
            {
                Fail(plugin, CoreText.T.Format("Plugin_LoadTimeout", _options.LoadTimeout.TotalSeconds), null);
            }
            catch (Exception ex)
            {
                Fail(plugin, CoreText.T.Format("Plugin_LoadFailed", ex.Message), ex);
            }
        }
    }

    /// <summary>
    /// Hands the result to the module registry: loaded modules are registered; plugins that are off,
    /// refused or broken are announced so that their tiles show the right placeholder (SPEC 4.5).
    /// </summary>
    public void RegisterAll(ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var plugin in _plugins.Where(p => !p.IsDuplicate))
        {
            if (plugin.State == PluginState.Loaded && plugin.Module is { } module)
            {
                if (registry.Register(module) is null)
                {
                    Fail(plugin, CoreText.T.Format("Plugin_LoadFailed", "IModule.Id"), null);
                }
                else
                {
                    continue;
                }
            }

            var status = plugin.State switch
            {
                PluginState.Disabled => ModuleStatus.Disabled,
                PluginState.NeedsApproval or PluginState.Refused => new ModuleStatus(ModuleState.Disabled, CoreText.T["Plugin_NotAllowed"]),
                _ => ModuleStatus.Error(plugin.Problem ?? CoreText.T["ModuleState_Error"]),
            };
            registry.RegisterUnavailable(plugin.Id, plugin.DisplayName, status);
        }
    }

    // ------------------------------------------------------------------ internal

    private string? _sharedVerified;
    private string _currentStep = "";

    /// <summary>Note in the checksum cache: the entry assembly passed <see cref="PluginInspector.Check"/> (value: its SDK version).</summary>
    private const string EntryCheckNote = PluginHashCache.EntryCheckNote;

    /// <summary>A step of discovering longer than this is written to the log also without Debug (P2-5-Fix 2).</summary>
    private static readonly TimeSpan SlowStep = TimeSpan.FromSeconds(1);

    private PluginInfo Timed(string directory, Func<PluginInfo> inspect)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var plugin = inspect();
        _log.Debug(null, $"Startup: plugin folder {Path.GetFileName(directory)} checked in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
        return plugin;
    }

    /// <summary>One measured step of discovering: Debug always, Info when slow – with the plugin and the step.</summary>
    private T Step<T>(string? plugin, string step, Func<T> work)
    {
        var name = plugin is null ? step : $"{plugin}: {step}";
        Volatile.Write(ref _currentStep, name);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return work();
        }
        finally
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (elapsed >= SlowStep)
            {
                _log.Info(null, $"Startup: slow step – {name} took {elapsed.TotalMilliseconds:0} ms");
            }
            else
            {
                _log.Debug(null, $"Startup: {name} in {elapsed.TotalMilliseconds:0} ms");
            }
        }
    }

    private void Step(string? plugin, string step, Action work) => Step(plugin, step, () =>
    {
        work();
        return 0;
    });

    /// <summary>
    /// The shared folder of the bundled plugins (<see cref="PluginHash.SharedFolder"/>): used only if every code
    /// file in it is in <c>bundled.sha256</c> with the same checksum – otherwise ignored (with a warning).
    /// </summary>
    private string? VerifyShared()
    {
        if (_options.BundledDirectory is not { Length: > 0 } root)
        {
            return null;
        }

        var shared = Path.Combine(root, PluginHash.SharedFolder);
        if (!Directory.Exists(shared))
        {
            return null;
        }

        try
        {
            var files = PluginHash.Files(shared, _options.HashCache);
            var bad = files.Where(f => !string.Equals(_options.BundledList.HashOf(PluginHash.SharedFolder, f.Key), f.Value, StringComparison.OrdinalIgnoreCase)).Select(f => f.Key).ToList();
            if (files.Count == 0 || bad.Count > 0)
            {
                _log.Warn(null, $"Shared plugin assemblies not used – they do not match the bundled list: {string.Join(", ", bad)}");
                return null;
            }

            return shared;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn(null, $"Shared plugin assemblies not readable: {ex.Message}");
            return null;
        }
    }

    private IEnumerable<string> BundledFolders()
    {
        if (_options.BundledDirectory is not { Length: > 0 } root)
        {
            return [];
        }

        // Order of the build list = order of the modules (and of their suggested tabs).
        var order = _options.BundledList.Ids.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index, StringComparer.OrdinalIgnoreCase);
        return Folders(root)
            .OrderBy(d => order.TryGetValue(Path.GetFileName(d), out var index) ? index : int.MaxValue)
            .ThenBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> Folders(string root)
    {
        try
        {
            return Directory.Exists(root)
                ? [.. Directory.EnumerateDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.') && !File.Exists(Path.Combine(d, PluginHash.RemoveMarker)))]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private PluginInfo Inspect(string directory, PluginOrigin origin, List<PluginInfo> earlier)
    {
        PluginManifest? manifest = null;
        string? problem = null;
        var incompatible = false;
        var folder = Path.GetFileName(directory);
        try
        {
            manifest = Step(folder, "plugin.json read", () => PluginManifest.Load(directory));
        }
        catch (PluginException ex)
        {
            problem = ex.Message;
        }

        var plugin = new PluginInfo(manifest?.Id ?? Path.GetFileName(directory).ToLowerInvariant(), directory, origin) { Manifest = manifest };
        plugin.IsEnabled = _enabled?.GetModuleEnabled(plugin.Id) ?? true;

        if (manifest is not null)
        {
            var first = earlier.FirstOrDefault(p => !p.IsDuplicate && string.Equals(p.Id, plugin.Id, StringComparison.OrdinalIgnoreCase));
            if (first is not null)
            {
                plugin.IsDuplicate = true;
                problem = first.Origin == PluginOrigin.Bundled && origin != PluginOrigin.Bundled
                    ? CoreText.T.Format("Plugin_BundledId", plugin.Id)
                    : CoreText.T.Format("Plugin_DuplicateId", plugin.Id, first.Directory);
            }
        }

        if (problem is null && manifest is not null)
        {
            try
            {
                var entry = Path.Combine(directory, manifest.EntryAssembly);
                if (!File.Exists(entry))
                {
                    throw new PluginException(CoreText.T.Format("Plugin_EntryMissing", manifest.EntryAssembly));
                }

                PluginInspector.ThrowIfIncompatible(manifest.SdkVersion, _options.ApiVersion);

                // P2-5-Fix 2: an unchanged entry assembly that passed before is not opened again – every
                // opened DLL may make the virus scanner look at it once more (its cloud check takes up to 15 s).
                var checkedBefore = _options.HashCache.NoteOf(entry, EntryCheckNote);
                if (checkedBefore is not null && Version.TryParse(checkedBefore, out var sdk))
                {
                    PluginInspector.ThrowIfIncompatible(sdk, _options.ApiVersion);
                    _log.Debug(null, $"Startup: {folder}: entry assembly unchanged, check from the cache");
                }
                else
                {
                    var checkedSdk = Step(folder, "entry assembly checked", () => PluginInspector.Check(entry, _options.ApiVersion));
                    _options.HashCache.SetNote(entry, EntryCheckNote, $"{checkedSdk.Major}.{checkedSdk.Minor}");
                }
            }
            catch (PluginException ex)
            {
                problem = ex.Message;
                incompatible = ex.Incompatible;
            }
        }

        IReadOnlyDictionary<string, string> files = new Dictionary<string, string>();
        try
        {
            files = Step(folder, "checksums", () => PluginHash.Files(directory, _options.HashCache));
            plugin.Hash = PluginHash.Combine(files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem ??= CoreText.T.Format("Plugin_LoadFailed", ex.Message);
        }

        if (problem is not null)
        {
            plugin.Problem = problem;
            plugin.State = incompatible ? PluginState.Incompatible : PluginState.Error;
            return plugin;
        }

        plugin.IsVerifiedBundled = origin == PluginOrigin.Bundled && _options.BundledList.Matches(plugin.Id, files);
        if (!plugin.IsEnabled)
        {
            plugin.State = PluginState.Disabled;
            return plugin;
        }

        if (plugin.IsVerifiedBundled)
        {
            plugin.State = PluginState.Pending;
            return plugin;
        }

        plugin.FilesChanged = origin == PluginOrigin.Bundled || _trust.HasOtherDecision(plugin.Id, plugin.Hash);
        plugin.State = Step(folder, "trust", () => _trust.Check(plugin.Id, plugin.Hash)) switch
        {
            PluginTrust.Allowed => PluginState.Pending,
            PluginTrust.Denied => PluginState.Refused,
            _ => PluginState.NeedsApproval,
        };
        if (plugin.State != PluginState.NeedsApproval)
        {
            plugin.FilesChanged = false;
        }

        return plugin;
    }

    private static IModule CreateModule(PluginInfo plugin)
    {
        var manifest = plugin.Manifest!;
        var entry = Path.Combine(plugin.Directory, manifest.EntryAssembly);
        var context = new PluginLoadContext(plugin.Id, entry);

        Assembly assembly;
        Type[] types;
        try
        {
            assembly = context.LoadFromAssemblyPath(entry);
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            var reason = ex.LoaderExceptions.FirstOrDefault(e => e is not null)?.Message ?? ex.Message;
            throw new PluginException(CoreText.T.Format("Plugin_DependencyMissing", reason), inner: ex);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException)
        {
            throw new PluginException(CoreText.T.Format("Plugin_LoadFailed", ex.Message), inner: ex);
        }

        var modules = types.Where(t => t is { IsClass: true, IsAbstract: false, IsPublic: true } && typeof(IModule).IsAssignableFrom(t)).ToList();
        Type type;
        if (manifest.EntryType is { } wanted)
        {
            type = modules.FirstOrDefault(t => string.Equals(t.FullName, wanted, StringComparison.Ordinal))
                ?? throw new PluginException(CoreText.T.Format("Plugin_EntryTypeMissing", wanted));
        }
        else if (modules.Count == 1)
        {
            type = modules[0];
        }
        else
        {
            throw new PluginException(modules.Count == 0
                ? CoreText.T.Format("Plugin_NoModule", manifest.EntryAssembly)
                : CoreText.T.Format("Plugin_SeveralModules", manifest.EntryAssembly, string.Join(", ", modules.Select(t => t.FullName))));
        }

        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new PluginException(CoreText.T.Format("Plugin_NoModule", manifest.EntryAssembly));
        }

        IModule module;
        string id;
        try
        {
            module = (IModule)Activator.CreateInstance(type)!;
            id = module.Id;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner)
        {
            throw Unwrap(inner);
        }
        catch (Exception ex)
        {
            throw Unwrap(ex);
        }

        if (!string.Equals(id, manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            throw new PluginException(CoreText.T.Format("Plugin_IdMismatch", id, manifest.Id));
        }

        return module;

        static PluginException Unwrap(Exception ex) => ex is FileNotFoundException or FileLoadException or TypeLoadException or MissingMethodException
            ? new PluginException(CoreText.T.Format("Plugin_DependencyMissing", ex.Message), inner: ex)
            : new PluginException(CoreText.T.Format("Plugin_ConstructorFailed", ex.Message), inner: ex);
    }

    private void Fail(PluginInfo plugin, string problem, Exception? exception)
    {
        plugin.Module = null;
        plugin.State = PluginState.Error;
        plugin.Problem = problem;
        _log.Error(plugin.Id, $"Plugin not loaded: {problem}", exception);
    }
}
