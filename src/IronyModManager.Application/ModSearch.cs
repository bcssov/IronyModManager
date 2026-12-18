using System;
using System.IO;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

public sealed record SearchTerms(string Installed, string Members);

/// <summary>Independent application-wide presentation values. Null leaves that panel unchanged.</summary>
public sealed class ModSearch(IAppStateService states)
{
    public SearchTerms ReadOrSet(SearchTerms changes, Action beginCommit)
    {
        var state = states.Get();
        var installed = state.InstalledModsSearchTerm ?? string.Empty;
        var members = state.CollectionModsSearchTerm ?? string.Empty;
        if (changes.Installed != null && changes.Installed != installed ||
            changes.Members != null && changes.Members != members)
        {
            if (changes.Installed != null) state.InstalledModsSearchTerm = installed = changes.Installed;
            if (changes.Members != null) state.CollectionModsSearchTerm = members = changes.Members;
            beginCommit();
            if (!states.Save(state)) throw new IOException("Could not save search preferences.");
        }

        // Preserve longer imported text in the profile. Never execute a truncated query.
        return new(installed.Length <= 256 ? installed : null, members.Length <= 256 ? members : null);
    }
}
