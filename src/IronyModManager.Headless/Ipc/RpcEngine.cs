using IronyModManager.Application;
using IronyModManager.Headless.Migration;
using IronyModManager.Services.Common;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace IronyModManager.Headless.Ipc;

internal sealed partial class RpcEngine(string profilePath, string steamRoot, DiscoveryRoot discoveryRoot) : IDisposable
{
    private sealed record ConfigureParameters([property: JsonRequired] string Stamp, [property: JsonRequired] string GameId,
        [property: JsonRequired] GameDraft Draft, bool PickedData = false, bool AskCustom = false,
        string Fill = null);

    private static readonly ProtocolVersion Version = new(1, 0);
    private readonly JsonSerializerOptions parameters = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };
    private ApplicationCatalog catalog;
    private ApplicationCatalog Catalog => catalog ??= new(new EngineLocalizationResources());
    private OnboardingProfile onboarding;
    private EngineHost host;
    private EngineOperations operations;
    // The serial worker retains just one bounded result. Never replay a mutation on a lost response.
    private CollectionEditResult lastEdit;
    private AliasResult lastAlias;
    private DescriptorReport lastAttributes;
    private ReloadReport lastReload;
    private RefreshReport lastRefresh;
    internal volatile string ReloadPhase;

    private sealed record StartupIntent(string Game, string Collection);
    private sealed record FocusRequest([property: JsonRequired] bool? Enabled);
    private sealed record RecoveryScan(long Scan);
    private sealed record KeptRequest([property: JsonRequired] string Operation, string Id = null, string Folder = null);
    internal event Action SourceNotice;
    internal InventoryUpdate Inventory => operations?.Workspace.Inventory;
    // Null until a patch folder comes back.
    internal Services.Common.ReturnedPatch[] Patches => operations?.Workspace.PatchNotes is { Length: > 0 } notes ? notes : null;
    internal bool GateClosed => operations?.Workspace.Reconciling == true;

    private void SourceChanged()
    {
        System.Threading.Interlocked.Increment(ref watermark);
        if (Subscribed) SourceNotice?.Invoke();
    }

    public async Task<object> InvokeAsync(PendingRequest work)
    {
        var request = work.Request;
        var token = work.Token;
        token.ThrowIfCancellationRequested();
        host?.Preferences.ApplyThreadCulture();
        if (operations?.Workspace.RecoveryRequired == true && request.Method is not ("game.run.v1" or "collections.files.v1" or "collections.result" or "session.shutdown"))
            throw new RpcMethodException(new(-32019, "Collection recovery required."));
        if (request.Method is "workspace.prepare.v1" or "workspace.inspect" or "workspace.recheck" or "game.select" or "game.configure" or
            "mods.reload.v1" or "mods.refresh.v1" or "mods.attributes.v1" or "mods.alias.v1" or "collections.edit" or "collections.select" or "mods.discover" or "preferences.locale.set" or "session.shutdown") Invalidate();
        switch (request.Method)
        {
            case "session.describe":
                RequireNoParameters(request.Parameters);
                return DescribeSession();
            case "migration.close":
            case "onboarding.inspect":
                RequireNoParameters(request.Parameters);
                onboarding ??= new OnboardingProfile(profilePath, Catalog, steamRoot);
                if (operations != null || request.Method == "migration.close" && !onboarding.CanClose) throw InvalidParameters();
                var plan = await onboarding.InspectAsync(request.Method == "migration.close", token, work.BeginCommit);
                token.ThrowIfCancellationRequested();
                return plan;
            case "onboarding.complete":
                if (operations != null || onboarding == null)
                    throw new RpcMethodException(new(-32012, "Onboarding must be inspected before opening the profile."));
                var choices = Read<CompleteOnboardingParameters>(request.Parameters);
                return new { code = onboarding.Complete(choices.Mode, choices.Token, choices.CatalogRevision,
                    new(choices.Locale, choices.Appearance), work.BeginCommit) };
            case "preferences.appearance.get":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return DescribeAppearance();
            case "preferences.appearance.set":
                RequireInitialized();
                return SetAppearance(Read<SetAppearanceParameters>(request.Parameters), work);
            case "preferences.mergeTemplates.v1":
                RequireInitialized();
                return MergeTemplates(Read<MergeTemplateParameters>(request.Parameters), work);
            case "preferences.shortcuts.v1":
                RequireInitialized();
                return Shortcuts(Read<ShortcutParameters>(request.Parameters), work);
            case "preferences.window.v1":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return DescribeWindow();
            case "session.initialize":
                work.BeginCommit();
                return Initialize(Read<InitializeParameters>(request.Parameters));
            case "engine.info":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return DescribeEngine();
            case "engine.logs.v1":
                RequireInitialized();
                if (!HasNoParameters(request.Parameters)) throw InvalidParameters();
                return new { errorLog = operations.Workspace.FindErrorLog() };
            case "games.list":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return operations.Workspace.GetGames().Select(game => new GameInfo(game.Abrv, game.Name)).ToArray();
            case "game.context":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return operations.Workspace.ReadContext(discoveryRoot);
            case "game.detect":
                RequireInitialized();
                var detect = Read<DetectParameters>(request.Parameters);
                if (string.IsNullOrEmpty(detect.Folder)) throw InvalidParameters();
                return operations.Workspace.ReadContext(discoveryRoot, detect.Folder, detect.Stamp, detect.DataPicker);
            case "game.select":
                RequireInitialized();
                var selection = Read<SelectParameters>(request.Parameters);
                return operations.Workspace.ChangeGame(selection.Stamp, selection.GameId, null, discoveryRoot, work.BeginCommit);
            case "game.configure":
                RequireInitialized();
                var save = Read<ConfigureParameters>(request.Parameters);
                if (save.Draft == null) throw InvalidParameters();
                return operations.Workspace.ChangeGame(save.Stamp, save.GameId, save.Draft, discoveryRoot, work.BeginCommit,
                    save.PickedData, save.AskCustom, save.Fill);
            case "workspace.prepare.v1":
                RequireInitialized();
                var prepare = Read<SelectParameters>(request.Parameters);
                if (prepare.Stamp?.Length != 64 || prepare.GameId?.Length is not (> 0 and <= 64)) throw InvalidParameters();
                try
                {
                    return await operations.Workspace.InspectAsync(prepare.GameId, true, discoveryRoot, token,
                        preparationStamp: prepare.Stamp, beginCommit: work.BeginCommit);
                }
                catch (DiscoveryException) { throw new RpcMethodException(new(-32018, "Workspace preparation expired.")); }
            case "workspace.recheck":
            case "workspace.inspect":
                RequireInitialized();
                var inspection = Read<WorkspaceParameters>(request.Parameters);
                if (inspection.GameId is { Length: > 64 } || (inspection.GameId == null && inspection.Refresh))
                    throw InvalidParameters();
                try
                {
                    return await operations.Workspace.InspectAsync(inspection.GameId, inspection.Refresh, discoveryRoot, token, request.Method == "workspace.recheck");
                }
                catch (DiscoveryException)
                {
                    throw InvalidParameters();
                }
            case "workspace.working":
            case "workspace.flush":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return operations.Workspace.WorkingStatus(profilePath, request.Method == "workspace.flush");
            case "collections.result":
                RequireInitialized();
                var lookup = Read<CollectionEdit>(request.Parameters);
                try { GameWorkspace.ValidateEdit(lookup); }
                catch (DiscoveryException) { throw InvalidParameters(); }
                return lastEdit?.Command.Matches(lookup) == true ? lastEdit : new CollectionEditResult(lookup, "unconfirmed");
            case "collections.edit":
                RequireInitialized();
                try
                {
                    var edit = Read<CollectionEdit>(request.Parameters);
                    return lastEdit = operations.Workspace.EditCollection(edit, discoveryRoot, profilePath, work.BeginCommit, token);
                }
                catch (DiscoveryException error) when (error.Code == "invalid") { throw InvalidParameters(); }
            case "collections.kept.v1":
                RequireInitialized();
                var kept = Read<KeptRequest>(request.Parameters);
                if (kept.Operation == "list" && kept.Id == null && kept.Folder == null) return operations.Workspace.ListKept(profilePath);
                if (kept.Operation != "delete") throw InvalidParameters();
                try { return operations.Workspace.DeleteKept(profilePath, kept.Id, kept.Folder, discoveryRoot, work.BeginCommit); }
                catch (DiscoveryException error) when (error.Code == "invalid") { throw InvalidParameters(); }
            case "collections.select":
                RequireInitialized();
                try
                {
                    return operations.Workspace.SelectCollection(Read<CollectionSelection>(request.Parameters), discoveryRoot, work.BeginCommit);
                }
                catch (DiscoveryException error) when (error.Code == "invalid")
                {
                    throw InvalidParameters();
                }
            case "mods.names.v1":
                RequireInitialized();
                try { return operations.Workspace.InspectNames(Read<NameQuery>(request.Parameters)); }
                catch (DiscoveryException) { throw new RpcMethodException(new(-32018, "Registration scan superseded.")); }
            case "workspace.reconciled.v1":
                RequireInitialized();
                try { return operations.Workspace.Reconciled(Read<RecoveryScan>(request.Parameters).Scan); }
                catch (DiscoveryException) { throw new RpcMethodException(new(-32018, "Recovery superseded.")); }
            case "workspace.inventory.v1":
                RequireInitialized();
                if (!HasNoParameters(request.Parameters)) throw InvalidParameters();
                return new { watermark = Watermark, inventory = Inventory };
            case "workspace.subscribe.v1":
                RequireInitialized();
                if (!HasNoParameters(request.Parameters)) throw InvalidParameters();
                Subscribed = true;
                return new { watermark = Watermark };
            case "workspace.credit.v1":
                RequireInitialized();
                var credit = Read<Credit>(request.Parameters);
                return credit.Panel switch
                {
                    "members" => memberStream.Next(credit.Generation, credit.Offset, credit.Sequence, request.Id),
                    "installed" => installedStream.Next(credit.Generation, credit.Offset, credit.Sequence, request.Id),
                    _ => throw InvalidParameters()
                };
            case "mods.reload.review.v1":
                RequireInitialized();
                return operations.Workspace.ReviewReload(Read<DescriptorQuery>(request.Parameters), discoveryRoot, token);
            case "mods.reload.plan.v1":
            case "mods.reload.result.v1":
            case "mods.reload.v1":
            {
                RequireInitialized();
                var command = Read<DescriptorCommand>(request.Parameters);
                if (lastReload != null && lastReload.Command.Attempt == command?.Attempt)
                    return lastReload.Command == command ? lastReload : new ReloadReport(command, "stale");
                if (request.Method == "mods.reload.result.v1") return new ReloadReport(command, "unconfirmed");
                var execute = request.Method == "mods.reload.v1";
                try
                {
                    var reply = await operations.Workspace.ReloadAsync(command, discoveryRoot, execute,
                        phase => { ReloadPhase = phase; SourceChanged(); }, token);
                    if (execute) lastReload = reply;
                    return reply;
                }
                finally { ReloadPhase = null; SourceChanged(); }
            }
            case "mods.register.v1":
                RequireInitialized();
                try { return await operations.Workspace.RegisterAsync(Read<ModRegistration>(request.Parameters), discoveryRoot, work.BeginCommit, token); }
                catch (DiscoveryException) { throw InvalidParameters(); }
            case "mods.refresh.result.v1":
            case "mods.refresh.v1":
            {
                RequireInitialized();
                var command = Read<DescriptorCommand>(request.Parameters);
                if (lastRefresh != null && lastRefresh.Command.Attempt == command?.Attempt)
                    return lastRefresh.Command == command ? lastRefresh : new RefreshReport(command, "stale");
                if (request.Method == "mods.refresh.result.v1") return new RefreshReport(command, "unconfirmed");
                try { return lastRefresh = await operations.Workspace.RefreshSourcesAsync(command, discoveryRoot, token); }
                catch (DiscoveryException) { throw InvalidParameters(); }
            }
            case "workspace.members.v1":
            case "workspace.members":
            case "mods.alias.result.v1":
            case "mods.alias.v1":
            case "mods.attributes.review.v1":
            case "mods.attributes.v1":
            case "mods.attributes.result.v1":
            case "mods.review.v1":
            case "mods.targets.v1":
            case "collections.page":
                RequireInitialized();
                try
                {
                    if (request.Method == "mods.attributes.review.v1")
                        return operations.Workspace.ReviewAttributes(Read<DescriptorQuery>(request.Parameters), discoveryRoot, token);
                    if (request.Method is "mods.attributes.v1" or "mods.attributes.result.v1")
                    {
                        var command = Read<DescriptorCommand>(request.Parameters);
                        if (lastAttributes != null && lastAttributes.Command.Attempt == command?.Attempt)
                            return lastAttributes.Command == command ? lastAttributes : new DescriptorReport(command, "stale");
                        if (request.Method == "mods.attributes.result.v1") return new DescriptorReport(command, "unconfirmed");
                        return lastAttributes = operations.Workspace.ChangeAttributes(command, discoveryRoot, token);
                    }
                    if (request.Method == "mods.review.v1")
                    return operations.Workspace.ReviewMod(Read<ModTargetQuery>(request.Parameters), discoveryRoot, token);
                if (request.Method == "mods.alias.result.v1")
                {
                    var alias = Read<AliasEdit>(request.Parameters);
                    return lastAlias?.Command == alias ? lastAlias : new AliasResult(alias, "unconfirmed");
                }
                if (request.Method == "mods.alias.v1")
                {
                    var alias = Read<AliasEdit>(request.Parameters);
                    if (lastAlias != null && lastAlias.Command.Attempt == alias?.Attempt)
                        return lastAlias.Command == alias ? lastAlias : new AliasResult(alias, "stale");
                    return lastAlias = operations.Workspace.EditAlias(alias, discoveryRoot, work.BeginCommit, token);
                }
                if (request.Method == "mods.targets.v1")
                        return operations.Workspace.ResolveTargets(Read<ModTargetQuery>(request.Parameters), discoveryRoot, token);
                    if (request.Method is "workspace.members" or "workspace.members.v1")
                    {
                        var transfer = Read<SnapshotRequest<CollectionQuery>>(request.Parameters);
                        if (transfer.Query is not { Offset: 0, Anchor: null, InstalledIds.Length: 0 }) throw InvalidParameters();
                        var members = operations.Workspace.BrowseCollections(transfer.Query, discoveryRoot, token, true);
                        return memberStream.Start(transfer.Base, members with { Rows = [] }, members.Rows, token, request.Method == "workspace.members.v1" ? request.Id : null);
                    }
                    memberStream.Reset();
                    return operations.Workspace.BrowseCollections(Read<CollectionQuery>(request.Parameters), discoveryRoot, token);
                }
                catch (DiscoveryException error)
                {
                    throw error.Code switch
                    {
                        "expired" => new RpcMethodException(new(-32018, "Collection context changed.")),
                        "unavailable" => new RpcMethodException(new(-32019, "Collection state unavailable.")),
                        "unknown" => new RpcMethodException(new(-32021, "Unknown collection.")),
                        _ => InvalidParameters()
                    };
                }
            case "workspace.next":
                RequireInitialized();
                var next = Read<Continuation>(request.Parameters);
                return next.Panel switch
                {
                    "members" => memberStream.Next(next.Generation, next.Offset),
                    "installed" => installedStream.Next(next.Generation, next.Offset),
                    _ => throw InvalidParameters()
                };
            case "workspace.installed.v1":
            case "workspace.installed":
            case "mods.page":
                RequireInitialized();
                var snapshot = request.Method != "mods.page" ? Read<SnapshotRequest<InstalledQuery>>(request.Parameters) : null;
                try
                {
                    if (snapshot != null)
                    {
                        if (snapshot.Query is not { Offset: 0, Mode: "browse" }) throw InvalidParameters();
                        var installed = operations.Workspace.BrowseInstalled(snapshot.Query, token, true);
                        return installedStream.Start(snapshot.Base, installed with { Rows = [] }, installed.Rows, token, request.Method == "workspace.installed.v1" ? request.Id : null);
                    }
                    installedStream.Reset();
                    var page = Read<PageParameters>(request.Parameters);
                    return operations.Workspace.BrowseInstalled(new(page.WorkspaceId, page.Revision, page.GameId,
                        page.Search, page.Sort, page.Descending, page.Offset, page.Limit, page.Mode, page.Library), token);
                }
                catch (DiscoveryException error)
                {
                    throw error.Code switch
                    {
                        "expired" => new RpcMethodException(new(-32018, "Discovery changed.")),
                        "unavailable" => new RpcMethodException(new(-32019, "Discovery unavailable.")),
                        "membership" => new RpcMethodException(new(-32020, "Collection membership unavailable.")),
                        _ => InvalidParameters()
                    };
                }
            case "mods.discover":
                RequireInitialized();
                var discovery = await DiscoverAsync(Read<DiscoverModsParameters>(request.Parameters), token);
                token.ThrowIfCancellationRequested();
                return discovery;
            case "game.intent.v1":
                RequireInitialized();
                var intent = Read<StartupIntent>(request.Parameters);
                Invalidate();
                return new { status = await operations.Workspace.PreselectAsync(intent.Game, intent.Collection, discoveryRoot, work.BeginCommit, token) };
            case "game.dlc.v1":
                RequireInitialized();
                return operations.Workspace.Dlc(Read<DlcRequest>(request.Parameters), discoveryRoot, profilePath, work.BeginCommit, token);
            case "game.run.v1":
                RequireInitialized();
                return await RunGame(Read<RunRequest>(request.Parameters), work);
            case "collections.files.v1":
                    RequireInitialized();
                    return await FileCommand(Read<FileRequest>(request.Parameters), work);
                case "reports.v1":
                RequireInitialized();
                return Report(Read<ReportRequest>(request.Parameters), token);
            case "collections.clipboard.v1":
                RequireInitialized();
                return operations.Workspace.Clipboard(Read<ClipboardRequest>(request.Parameters), discoveryRoot, token);
            case "mods.search.v1":
                RequireInitialized();
                var terms = Read<SearchTerms>(request.Parameters);
                if (terms?.Valid != true) throw InvalidParameters();
                try { return operations.Search.ReadOrSet(terms, work.BeginCommit); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                { throw new RpcMethodException(new(-32014, "Could not save search preferences.")); }
            case "collections.catalog.v1":
                RequireInitialized();
                return operations.Workspace.ReadCatalog(Read<CatalogQuery>(request.Parameters), discoveryRoot, token);
            case "collections.focus.v1":
                RequireInitialized();
                var focus = Read<FocusRequest>(request.Parameters);
                try { return operations.Focus.ReadOrSet(focus.Enabled, work.BeginCommit); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                { throw new RpcMethodException(new(-32014, "Could not save navigation preference.")); }
            case "preferences.locale.get":
                RequireInitialized();
                RequireNoParameters(request.Parameters);
                return DescribeLocale(host.Preferences.GetLocale());
            case "preferences.locale.set":
                RequireInitialized();
                return SetLocale(Read<SetLocaleParameters>(request.Parameters), work);
            case "session.shutdown":
                if (operations?.Workspace.Drain() == false) throw new RpcMethodException(new(-32019, "Working state pending."));
                // Intake validates shutdown parameters before it stops reading.
                return null;
            default:
                throw new RpcMethodException(new(-32601, "Method not found."));
        }
    }

    private InitializeResult Initialize(InitializeParameters request)
    {
        if (request.ProtocolVersion == null)
            throw InvalidParameters();
        if (request.ProtocolVersion != Version)
        {
            throw new RpcMethodException(new(-32010, "Incompatible Irony protocol version.",
                new { supportedVersions = new[] { Version } }));
        }
        if (operations != null)
            throw new RpcMethodException(new(-32012, "Session is already initialized."));

        EngineHost candidate;
        try
        {
            // Preserve direct first-use RPC clients. Once inspection is used, only
            // the inspected store or the validated publication may be opened.
            if (onboarding == null && new LegacyFiles().Probe(profilePath, directory: true) != ArtifactStatus.Missing)
            {
                onboarding = new OnboardingProfile(profilePath, Catalog, steamRoot);
                onboarding.Inspect();
            }
            candidate = onboarding == null ? new EngineHost(profilePath, steamRoot) : onboarding.Open(steamRoot, request.UpgradeToken);
        }
        catch (ProfileIdentityException exception)
        {
            throw new RpcMethodException(new(-32016, exception.Message, exception.Problem));
        }
        catch (Exception ex) when (onboarding != null && ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            var state = (ex as ProfileAccessException)?.State ?? "unreadable";
            throw new RpcMethodException(new(-32017, "The selected profile cannot be opened. Check the destination and retry.", new { state }));
        }
        try
        {
            operations = new EngineOperations(candidate);
            operations.Workspace.EnableReconciliation(profilePath);
            operations.Workspace.InventoryChanged += SourceChanged;
            host = candidate;
        }
        catch
        {
            candidate.Dispose();
            throw;
        }

        return DescribeSession();
    }

    // Shared by read-only qualification and the final handshake. Never construct a host here.
    private InitializeResult DescribeSession() =>
        new(Version, DescribeEngine(),
            ["engine.info", "games.list", "game.context", "game.detect", "game.select", "game.configure", "game.folders.v1", "workspace.recheck", "workspace.prepare.v1",
                "game.dlc.v1", "game.intent.v1", "game.run.v1", "game.run.missing.v1", "collections.files.v1", "reports.v1", "collections.clipboard.v1", "mods.search.v1", "collections.focus.v1", "collections.catalog.v1", "collections.removeVirtual.v1", "mods.names.v1", "workspace.reconciled.v1", "workspace.inventory.v1", "workspace.subscribe.v1", "workspace.members.v1", "workspace.installed.v1", "workspace.credit.v1",
            "workspace.installed", "workspace.members", "workspace.next", "workspace.working", "workspace.flush", "workspace.inspect", "mods.page", "collections.page", "collections.select", "collections.edit", "collections.result", "collections.membership.v1", "collections.order.v1", "collections.interactive.v1", "collections.deselectAll.v1", "collections.patch.v1", "collections.kept.v1", "engine.logs.v1", "mods.targets.v1", "mods.review.v1", "mods.alias.v1", "mods.alias.result.v1", "mods.reload.review.v1", "mods.reload.plan.v1", "mods.reload.v1", "mods.reload.result.v1", "mods.refresh.v1", "mods.refresh.result.v1", "mods.register.v1", "workspace.descriptorFiles.v1", "mods.attributes.review.v1", "mods.attributes.v1", "mods.attributes.result.v1", "mods.discover", "preferences.locale.get", "preferences.locale.set",
                "preferences.appearance.get", "preferences.appearance.set", "preferences.mergeTemplates.v1", "preferences.shortcuts.v1", "preferences.window.v1", "session.shutdown", "$/cancelRequest", "onboarding.inspect",
                "onboarding.complete", "profile.lifecycle.v1", "profile.upgrade.v4", "migration.close"],
            RpcFrames.MaximumPayloadBytes, Catalog.Revision);

    private async Task<DiscoverModsResult> DiscoverAsync(DiscoverModsParameters request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.GameId) || request.GameId.Length > 64)
            throw InvalidParameters();

        try
        {
            var result = await operations.Workspace.DiscoverModsAsync(request.GameId, discoveryRoot, token);
            return new(result.Game, result.Authoritative, result.Locked,
                result.Mods.Select(mod => new ModInfo(mod.Name, mod.DescriptorFile)).ToArray());
        }
        catch (DiscoveryException exception)
        {
            if (exception.Code == "unknownGame")
                throw new RpcMethodException(new(-32602, "Unknown game ID."));
            throw new RpcMethodException(new(-32013, "The game data directory is unavailable."));
        }
    }

    private LocaleInfo SetLocale(SetLocaleParameters request, PendingRequest work)
    {
        if (string.IsNullOrWhiteSpace(request.Locale) || request.Locale.Length > 35)
            throw InvalidParameters();
        if (!string.Equals(request.CatalogRevision, host.Preferences.GetLocale().CatalogRevision, StringComparison.Ordinal))
            throw new RpcMethodException(new(-32015, "The application localization catalogs are incompatible."));
        work.BeginCommit();
        var result = host.Preferences.SetLocale(request.Locale);
        return result.Status switch
        {
            LocaleTransition.Unsupported => throw new RpcMethodException(new(-32602, "Unsupported application locale.")),
            LocaleTransition.PersistenceFailed => throw new RpcMethodException(new(-32014, "The application language could not be saved.")),
            _ => DescribeLocale(result.State)
        };
    }

    private object SetAppearance(SetAppearanceParameters request, PendingRequest work)
    {
        AppearancePreference selection = request.Appearance switch
        {
            "light" => AppearancePreference.Light,
            "dark" => AppearancePreference.Dark,
            "system" => AppearancePreference.System,
            _ => throw InvalidParameters()
        };
        work.BeginCommit();
        string problem = null;
        try
        {
            if (host.Preferences.SetAppearance(selection)) return DescribeAppearance();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            problem = ex.SaveProblem();
        }
        throw new RpcMethodException(new(-32014, "The appearance could not be saved.", problem == null ? null : new { problem }));
    }

    // Without a change this only reads the templates. An empty text returns to the default name.
    private MergeTemplates MergeTemplates(MergeTemplateParameters request, PendingRequest work)
    {
        if (request.Mod == null && request.Collection == null) return host.Preferences.GetMergeTemplates();
        if (request.Mod is { Length: > 0 } && !host.Preferences.IsMergeTemplate(request.Mod) ||
            request.Collection is { Length: > 0 } && !host.Preferences.IsMergeTemplate(request.Collection)) throw InvalidParameters();
        work.BeginCommit();
        string problem = null;
        try
        {
            if (host.Preferences.SetMergeTemplates(request.Mod, request.Collection)) return host.Preferences.GetMergeTemplates();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            problem = ex.SaveProblem();
        }
        throw new RpcMethodException(new(-32014, "The merge templates could not be saved.", problem == null ? null : new { problem }));
    }

    // Without a change this only reads the changed keys. Null returns an action to its default keys.
    private object Shortcuts(ShortcutParameters request, PendingRequest work)
    {
        var changes = request.Changes ?? [];
        if (changes.Count > 128 || changes.Any(change => !host.Preferences.IsShortcut(change.Key, change.Value))) throw InvalidParameters();
        if (changes.Count == 0 && !request.Reset) return new { shortcuts = host.Preferences.GetShortcuts() };
        work.BeginCommit();
        string problem = null;
        try
        {
            if (host.Preferences.SetShortcuts(changes, request.Reset)) return new { shortcuts = host.Preferences.GetShortcuts() };
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            problem = ex.SaveProblem();
        }
        throw new RpcMethodException(new(-32014, "The shortcuts could not be saved.", problem == null ? null : new { problem }));
    }

    // The window of v1, which the migration took over. The desktop keeps its own place from then on.
    // The size has the scaling of the screen taken out, the location has not.
    private object DescribeWindow()
    {
        var state = host.Get<IWindowStateService>();
        var window = state.Get();
        return new { width = window?.Width, height = window?.Height, x = window?.LocationX, y = window?.LocationY, maximized = state.IsMaximized() };
    }

    private object DescribeAppearance() =>
        new { appearance = host.Preferences.GetAppearance()?.ToString().ToLowerInvariant() };

    private LocaleInfo DescribeLocale(LocaleSnapshot state) =>
        new(state.Locale, state.SupportedLocales, state.CatalogRevision, System.Globalization.CultureInfo.CurrentUICulture.Name);

    private EngineInfo DescribeEngine() =>
        new("IronyModManager.Headless", ThisAssembly.AssemblyInformationalVersion,
            RuntimeInformation.FrameworkDescription,
            OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other",
            RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());

    private T Read<T>(JsonElement value) where T : class
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw InvalidParameters();
        try
        {
            return value.Deserialize<T>(parameters) ?? throw InvalidParameters();
        }
        catch (JsonException)
        {
            throw InvalidParameters();
        }
    }

    private void RequireInitialized()
    {
        if (operations == null)
            throw new RpcMethodException(new(-32011, "Session is not initialized."));
    }

    internal static bool HasNoParameters(JsonElement value) =>
        value.ValueKind == JsonValueKind.Undefined ||
        value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();

    private void RequireNoParameters(JsonElement value)
    {
        if (!HasNoParameters(value))
            throw InvalidParameters();
    }

    private RpcMethodException InvalidParameters() => new(new(-32602, "Invalid parameters."));

    public void Dispose()
    {
        ClearFile();
            reportTransfer = null;
        operations?.Workspace.StopSources();
        operations?.Workspace.Drain();
        memberStream.Dispose();
        installedStream.Dispose();
        onboarding?.Dispose();
        host?.Dispose();
    }
}
