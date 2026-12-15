using System;
using System.IO;
using IronyModManager.Services.Common;

namespace IronyModManager.Application;

/// <summary>Application-wide navigation preference, independent of collection history.</summary>
public sealed class CollectionFocus(IAppStateService states)
{
    public bool ReadOrSet(bool? enabled, Action beginCommit)
    {
        var state = states.Get();
        if (enabled is bool value && state.CollectionJumpOnPositionChange != value)
        {
            state.CollectionJumpOnPositionChange = value;
            beginCommit();
            if (!states.Save(state)) throw new IOException("Could not save navigation preference.");
        }
        return state.CollectionJumpOnPositionChange;
    }
}
