using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed partial class GameWorkspace
{
    // Only the desktop startup parser can request selection. It has no launch verb.
    public async Task<string> PreselectAsync(string gameId, string name, DiscoveryRoot root, Action commit, CancellationToken token)
    {
        if (gameId?.Length > 64 || name?.Length > 256 || gameId == null && name == null) return "invalid";
        var context = Context(root, out _);
        if (gameId != null)
        {
            var target = GetGames().SingleOrDefault(g => string.Equals(g.Abrv, gameId, StringComparison.OrdinalIgnoreCase));
            if (target == null) return "unknown";
            var change = ChangeGame(context.Stamp, target.Abrv, null, root, commit);
            if (change.Status is not ("changed" or "unchanged")) return change.Status;
            context = change.Context;
        }
        if (name == null || context.ActiveGameId == null) return "selected";
        var snapshot = await InspectAsync(context.ActiveGameId, true, root, token);
        lock (selectionLock)
        {
            if (reconciling || library?.Stamp != context.Stamp || installed?.Revision != snapshot.Revision) return "stale";
            var matches = library.Entries.Where(e => string.Equals(e.Model.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return "unknown";
            return SelectCollection(new(workspaceId, context.Stamp, context.ActiveGameId, library.Revision,
                library.Active?.Info.Id, matches[0].Info.Id), root, commit).Status;
        }
    }

    private sealed record LossReview(ReportScope Scope, string Mode, Guid Ticket, string Evidence);
    private LossReview lossReview;

    // The collection is applied and the game waits for the user, who first reads which mods are missing.
    private sealed record WaitingStart(ReportScope Asked, ReportScope Scope, string Mode, Guid Ticket, GameRun Result);
    private WaitingStart waitingStart;

    public bool CanResume(ReportScope scope, DiscoveryRoot root)
    {
        lock (selectionLock) return ReportCurrent(scope, root, out var game) && games.IsContinueGameAllowed(game);
    }

    public async Task<GameRun> RunAsync(ReportScope scope, DiscoveryRoot root, string profile, string mode,
        Guid? confirmation, Action commit, Action<string> phase, CancellationToken token, bool showMissing = false)
    {
        var result = new GameRun("stale");
        var service = mods;
        var launch = mode is "launch" or "resume";
        var asked = scope;
        ReturnedPatch returned = null;
        IGame game = null;
        bool Current() => ReportCurrent(scope, root, out game) && installed.Plan?.MatchesCatalog(game, installed.Mods, token) == true;
        async Task<bool> Reconcile()
        {
            phase("reconciling");
            var snapshot = await InspectAsync(scope.GameId, true, root, CancellationToken.None, replacing: scope.Scan);
            if (snapshot.Discovery?.Authoritative != true) return false;
            scope = scope with { Scan = snapshot.Revision, Inspection = library.Active == null ? null : projection?.Inspection };
            return true;
        }

        try
        {
            lock (selectionLock)
            {
                phase("scope");
                var previous = lossReview;
                lossReview = null;
                var waiting = waitingStart;
                waitingStart = null;
                if (confirmation != null && waiting?.Ticket == confirmation)
                {
                    if (waiting.Asked != scope || waiting.Mode != mode) return result;
                    scope = waiting.Scope;
                    result = waiting.Result;
                    return Start();
                }
                // As in v1, the game starts only with a chosen collection.
                if (!Current() || mode is not ("apply" or "launch" or "resume") || library.Active == null || !scope.Inspection.HasValue ||
                    projection?.Rows.Any(row => row.Availability == "ambiguous") == true) return result;
                if (confirmation != null && (previous?.Ticket != confirmation || previous.Scope != scope ||
                    previous.Mode != mode || !launch || !game.RefreshDescriptors || !game.HasDescriptorFiles)) return result;
                if (service.CheckDispatch(game, mode) is string failure) return new(failure);
                phase("flush");
                if (!Drain()) return new("save");
                returned = LinkPatch(game, profile, root, library.Active.Model);
                if (launch && game.RefreshDescriptors && game.HasDescriptorFiles)
                {
                    phase("planning");
                    var dataset = installed;
                    var all = dataset.Mods.ToArray();
                    ReloadEffects Reload(string evidence) => mods.ReloadDescriptors(game, dataset.Plan, all, all,
                        evidence, () => installed == dataset && !safety.IsLocked(game), phase, token);
                    var plan = Reload(null);
                    if (plan.Status != "planned") return new(plan.Status == "cancelled" ? "cancelled" : "descriptors", Note: plan.Note);
                    if (confirmation != null && plan.Evidence != previous.Evidence) return result;
                    if (plan.WithoutReplacement > 0 && confirmation == null)
                    {
                        lossReview = new(scope, mode, Guid.NewGuid(), plan.Evidence);
                        return new("warning", Ticket: lossReview.Ticket, Missing: plan.WithoutReplacement,
                            Losses: plan.Losses.Take(128).ToArray());
                    }
                    if (service.LaunchFailure(game, library.Active.Model, profile) is { } refused) return Named(refused);
                    if (!Current() || service.CheckDispatch(game, mode) != null) return result;
                    reconciling = true;
                    var effects = Reload(plan.Evidence);
                    result = new(effects.Status is "complete" or "missing" ? "ready" :
                        effects.Status == "cancelled" ? "cancelled" : "descriptors",
                        Deleted: effects.Deleted, Installed: effects.Created + effects.Updated, Refresh: true, Note: effects.Note, Lost: Lost(effects));
                }
            }
            if (result.Refresh)
            {
                if (!await Reconcile()) return result with { Status = "recovery" };
                if (result.Status != "ready") return result;
            }
            lock (selectionLock)
            {
                if (!Current() || library.Active == null || projection?.Rows.Any(row => row.Availability == "ambiguous") != false)
                    return result with { Status = "stale" };
                var members = projection.Rows.Where(r => !r.Mod.IsVirtual).Select(r => r.Mod).ToArray();
                var names = projection.Rows.Where(r => r.Mod.IsVirtual).Take(128).Select(r => MissingName(r.Mod)).ToArray();
                var order = Named(service.ApplyOrder(game, library.Active.Model, members, installed.Mods.ToArray(),
                    profile, Current, commit, phase, token));
                result = order with { Deleted = result.Deleted, Installed = result.Installed,
                    Skipped = projection.Rows.Length - members.Length, MissingMods = order.Applied && names.Length > 0 ? names : null,
                    Refresh = result.Refresh || order.PatchChanged || order.Locked, Note = result.Note, Lost = result.Lost };
                if (order.PatchChanged) reconciling = true;
            }
            // The next inspection of a locked game reads nothing and shows the lock.
            if (result.Locked) return result;
            if (result.PatchChanged && !await Reconcile()) return result with { Status = "recovery" };
            if (!launch || !result.Applied) return result;
            lock (selectionLock)
            {
                if (!showMissing || result.MissingMods == null) return Start();
                if (!Current()) return result with { Status = "stale" };
                waitingStart = new(asked, scope, mode, Guid.NewGuid(), result);
                return result with { Status = "missing", Ticket = waitingStart.Ticket };
            }
        }
        catch (OperationCanceledException) { return result with { Status = "cancelled" }; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return result with { Status = reconciling ? "recovery" : "failed" };
        }

        GameRun Named(GameRun run) => returned != null && run.Status == "mismatch" ?
            run with { Reason = returned.Reason, Detail = returned.Detail } : run;

        GameRun Start()
        {
            if (!Current()) return result with { Status = "stale" };
            phase("dispatch");
            commit();
            try
            {
                if (service.Dispatch(game, profile, mode == "resume", Current))
                    return result with { Status = "started", Close = game.CloseAppAfterGameLaunch };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            return result with { Status = "launchFailed" };
        }
    }

    // The same text as in v1.
    private static string MissingName(IMod mod)
    {
        var file = mod.DescriptorFile ?? string.Empty;
        var text = string.IsNullOrWhiteSpace(mod.Name) ? file : $"{mod.Name} ({file})";
        return text.Length <= 512 ? text : text[..(char.IsHighSurrogate(text[510]) ? 510 : 511)] + "…";
    }
}
