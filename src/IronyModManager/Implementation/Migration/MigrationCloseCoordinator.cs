using System;
using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using IronyModManager.Common;
using IronyModManager.Implementation.Actions;
using IronyModManager.Localization;
using IronyModManager.Shared;
using IronyModManager.Views;
using MessageBox.Avalonia.Enums;

namespace IronyModManager.Implementation.Migration;

internal sealed class MigrationCloseCoordinator(ILocalizationManager localization, Action<Exception> onFailure)
{
    internal sealed record Status(string RequestId, string Outcome, [property: JsonIgnore] long StartedAt);
    private static readonly TimeSpan ConsentTimeout = TimeSpan.FromSeconds(90);
    private Status status;

    public Status Current
    {
        get
        {
            var current = Volatile.Read(ref status);
            return HasExpired(current) ? current with { Outcome = "cancelled" } : current;
        }
    }

    private bool HasExpired(Status current) => current?.Outcome == "awaitingConsent"
        && Stopwatch.GetElapsedTime(current.StartedAt) >= ConsentTimeout;

    public string Request(string requestId, CancellationToken stopping)
    {
        var current = Volatile.Read(ref status);
        var expired = HasExpired(current);
        if (current?.RequestId == requestId)
        {
            return expired ? "cancelled" : current.Outcome;
        }
        if (current?.Outcome == "closingUnconfirmed" || (current?.Outcome == "awaitingConsent" && !expired))
        {
            return "busy";
        }

        var pending = new Status(requestId, "awaitingConsent", Stopwatch.GetTimestamp());
        if (Interlocked.CompareExchange(ref status, pending, current) != current)
        {
            return "busy";
        }

        Dispatcher.UIThread.Post(() => _ = ConfirmAndCloseAsync(pending, stopping));
        return pending.Outcome;
    }

    private async Task ConfirmAndCloseAsync(Status pending, CancellationToken stopping)
    {
        var outcome = "unavailable";
        var expected = pending;
        try
        {
            var remaining = ConsentTimeout - Stopwatch.GetElapsedTime(pending.StartedAt);
            if (remaining <= TimeSpan.Zero || !ReferenceEquals(Volatile.Read(ref status), pending))
            {
                outcome = "cancelled";
                return;
            }
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop
                || desktop.MainWindow is not MainWindow window)
            {
                return;
            }
            if (!window.CanCloseForMigration)
            {
                outcome = "busy";
                return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(remaining);
            timeout.Token.ThrowIfCancellationRequested();
            var title = Localized(LocalizationResources.Compatibility.MigrationCloseTitle);
            var prompt = MessageBoxes.CreatePromptWindow(title, title,
                Localized(LocalizationResources.Compatibility.MigrationClosePrompt), Icon.Warning, PromptType.YesNo);
            using var dismiss = timeout.Token.Register(() => Dispatcher.UIThread.Post(prompt.Dismiss));
            timeout.Token.ThrowIfCancellationRequested();
            var answer = await prompt.ShowDialog(window);
            timeout.Token.ThrowIfCancellationRequested();
            if (answer != ButtonResult.Yes)
            {
                outcome = "declined";
                return;
            }

            // This is the ordinary desktop close path. Its return value cannot certify all v1 writers.
            var closing = pending with { Outcome = "closingUnconfirmed" };
            if (HasExpired(pending) || !ReferenceEquals(Interlocked.CompareExchange(ref status, closing, pending), pending))
            {
                outcome = "cancelled";
                return;
            }
            expected = closing;
            outcome = window.TryCloseForMigration(onFailure);
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
        }
        catch (Exception ex)
        {
            outcome = expected.Outcome == "closingUnconfirmed" ? "persistenceFailure" : "unavailable";
            onFailure(ex);
        }
        finally
        {
            Interlocked.CompareExchange(ref status, pending with { Outcome = outcome }, expected);
        }
    }

    private string Localized(string key) => localization.GetResource(key) ?? localization.GetResource("en", key);
}
