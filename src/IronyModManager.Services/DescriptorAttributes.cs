using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using IronyModManager.IO.Common;
using IronyModManager.IO.Common.Readers;
using IronyModManager.Models.Common;
using IronyModManager.Services.Common;
using IronyModManager.Shared;

namespace IronyModManager.Services;

public partial class ModService
{
    public bool AllowsAttribute(IGame game, IMod mod)
    {
        if (!game.HasDescriptorFiles || mod == null || mod.IsVirtual || mod.Game != game.Type || string.IsNullOrWhiteSpace(mod.DescriptorFile) ||
            IsPatchModInternal(mod.Name)) return false;
        var path = mod.FullPath ?? "";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool Local(string root) => !string.IsNullOrWhiteSpace(root) && path.StartsWith(root, comparison);
        return mod.Source != ModSource.Local ||
            !(path.EndsWith(Shared.Constants.ZipExtension, StringComparison.OrdinalIgnoreCase) ||
              path.EndsWith(Shared.Constants.BinExtension, StringComparison.OrdinalIgnoreCase)) ||
            !(Local(game.UserDirectory) || Local(game.CustomModDirectory));
    }

    public DescriptorEffect[] ChangeAttributes(IGame game, ISourceCensus scan, IMod[] rows, bool locked,
        Func<bool> current, CancellationToken cancellation)
    {
        var results = rows.Select(m => new DescriptorEffect(m, AllowsAttribute(game, m) ? "refused" : "ineligible")).ToArray();
        if (scan is not SourceCensus census || rows.Any(m => m.IsVirtual)) return results;
        var plan = Enumerable.Range(0, rows.Length).Where(i => results[i].Status == "refused").ToArray();
        if (plan.Length == 0) return results;
        var pins = new Dictionary<int, DescriptorPin>();
        var guard = new PatchCompatibility();
        bool Allowed() => current() && !gameStateSafetyService.IsLocked(game) && census.RootsCurrent(game);
        bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or PatchCompatibilityException;
        void Validate(IMod mod, string path)
        {
            if (!Allowed() || mod.IsValid && !census.IsCurrent(mod)) throw new PatchCompatibilityException();
            guard.VerifyDescriptorEntry(path);
            guard.VerifyAttributeSource(mod.FullPath);
        }

        try
        {
            if (!Allowed()) return results;
            var targets = GetDescriptorPatchTargets(game, plan.Select(i => rows[i])).ToList();
            var json = game.ModDescriptorType != ModDescriptorType.DescriptorMod;
            if (json)
                targets.AddRange(GuardStoredPatchLeaves(plan.Select(i => new PatchTarget(
                    Path.Combine(game.UserDirectory, Shared.Constants.JsonModDirectory),
                    Path.GetFileNameWithoutExtension(rows[i].DescriptorFile), GameData: game.UserDirectory))));
            if (targets.Any(t => t.RequireAbsent)) return results;

            using var lease = guard.AcquireDescriptorRoots(targets, cancellation);
            foreach (var parent in targets.Select(t => t.Root).Distinct())
                guard.VerifyDescriptorSource(parent);
            try
            {
                // Review every candidate before the first write. A missing or unsafe target
                // remains an explicit outcome, never an implicit success.
                foreach (var i in plan)
                {
                    if (cancellation.IsCancellationRequested) break;
                    var mod = rows[i];
                    try
                    {
                        if (!census.Proofs.TryGetValue(mod, out var proof)) continue;
                        var path = ResolveRefreshDescriptor(game, mod);
                        if (!Path.GetExtension(path).Equals(json ? Shared.Constants.JsonExtension : Shared.Constants.ModExtension,
                            StringComparison.OrdinalIgnoreCase)) continue;
                        File.GetAttributes(path);
                        Validate(mod, path);
                        pins.Add(i, proof.Pin(path));
                    }
                    catch (Exception ex) when (Expected(ex))
                    {
                        results[i] = new(mod, ex is FileNotFoundException or DirectoryNotFoundException ? "missing" :
                            ex is UnauthorizedAccessException ? "failed" : "refused");
                    }
                }

                foreach (var i in plan)
                {
                    var mod = rows[i];
                    if (cancellation.IsCancellationRequested) { results[i] = new(mod, "cancelled"); continue; }
                    if (!pins.TryGetValue(i, out var pin)) continue;
                    try
                    {
                        Validate(mod, ResolveRefreshDescriptor(game, mod));
                        if (cancellation.IsCancellationRequested) { results[i] = new(mod, "cancelled"); continue; }
                        var (status, observed) = pin.Apply(locked);
                        results[i] = new(mod, status, observed);
                    }
                    catch (Exception ex) when (Expected(ex))
                    {
                        results[i] = new(mod, ex is FileNotFoundException or DirectoryNotFoundException ? "missing" : "refused");
                    }
                }
            }
            finally
            {
                foreach (var pin in pins.Values) pin.Dispose();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            foreach (var i in plan) results[i] = new(rows[i], "cancelled");
        }
        catch (Exception ex) when (Expected(ex)) { /* Preserve completed effects and refuse the remainder. */ }
        return results;
    }
}
