using System;
using System.IO;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

/// <summary>Search, order of the installed mods and the selected member. Null leaves a value unchanged.</summary>
public sealed record SearchTerms(string Installed, string Members, string Sort = null, bool? Descending = null, string Selected = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => !(Installed?.Length > 256 || Members?.Length > 256 || Selected?.Length > 4096) &&
        (Sort == null) == (Descending == null) && Sort is null or "name" or "version" or "selected";
}

/// <summary>Independent application-wide presentation values. Null leaves that panel unchanged.</summary>
public sealed class ModSearch(IAppStateService states)
{
    private const int Ascending = 1;
    private const int Descending = 2;

    public SearchTerms ReadOrSet(SearchTerms changes, Action beginCommit)
    {
        var state = states.Get();
        var installed = state.InstalledModsSearchTerm ?? string.Empty;
        var members = state.CollectionModsSearchTerm ?? string.Empty;
        var selected = state.CollectionModsSelectedMod ?? string.Empty;
        // The values of v1, so an imported profile keeps its order.
        var known = state.InstalledModsSortMode is Ascending or Descending;
        var sort = !known ? "name" : state.InstalledModsSortColumn switch { "modVersion" => "version", "modSelected" => "selected", _ => "name" };
        var descending = known && state.InstalledModsSortMode == Descending && !string.IsNullOrWhiteSpace(state.InstalledModsSortColumn);
        if (changes.Installed != null && changes.Installed != installed ||
            changes.Members != null && changes.Members != members ||
            changes.Selected != null && changes.Selected != selected ||
            changes.Sort != null && (changes.Sort != sort || changes.Descending != descending))
        {
            if (changes.Selected != null) state.CollectionModsSelectedMod = selected = changes.Selected;
            if (changes.Sort != null)
            {
                (sort, descending) = (changes.Sort, changes.Descending == true);
                state.InstalledModsSortColumn = sort switch { "version" => "modVersion", "selected" => "modSelected", _ => "modName" };
                state.InstalledModsSortMode = descending ? Descending : Ascending;
            }
            if (changes.Installed != null) state.InstalledModsSearchTerm = installed = changes.Installed;
            if (changes.Members != null) state.CollectionModsSearchTerm = members = changes.Members;
            beginCommit();
            if (!states.Save(state)) throw new IOException("Could not save search preferences.");
        }

        // Preserve longer imported text in the profile. Never execute a truncated query.
        return new(installed.Length <= 256 ? installed : null, members.Length <= 256 ? members : null,
            sort, descending, selected.Length <= 4096 ? selected : string.Empty);
    }
}
