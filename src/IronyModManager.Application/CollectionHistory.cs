using System.Collections.Generic;
using System.Linq;
using IronyModManager.Models.Common;

namespace IronyModManager.Application;

// Owned by the workspace selection lock. Committed slots are detached and never mutated in place.
internal sealed class CollectionHistory
{
    private sealed record Delta(int Start, StoredMember[] Before, StoredMember[] After);
    private readonly Stack<Delta> past = new();
    private readonly Stack<Delta> future = new();

    public bool CanUndo => past.Count != 0;
    public bool CanRedo => future.Count != 0;

    public void Clear()
    {
        past.Clear();
        future.Clear();
    }

    public List<StoredMember> Preview(bool undo, List<StoredMember> current)
    {
        if (!(undo ? past : future).TryPeek(out var delta)) return null;
        var expected = undo ? delta.After : delta.Before;
        if (!current.Skip(delta.Start).Take(expected.Length).SequenceEqual(expected, StoredMember.ContentComparer))
            return null;
        var next = current.ToList();
        next.RemoveRange(delta.Start, expected.Length);
        next.InsertRange(delta.Start, undo ? delta.Before : delta.After);
        return next;
    }

    public void Committed(string operation, List<StoredMember> before, List<StoredMember> after)
    {
        if (operation == "undo") future.Push(past.Pop());
        else if (operation == "redo") past.Push(future.Pop());
        else
        {
            var comparer = StoredMember.ContentComparer;
            var start = 0;
            var end = 0;
            var n = System.Math.Min(before.Count, after.Count);
            while (start < n && comparer.Equals(before[start], after[start])) start++;
            while (end < n - start && comparer.Equals(before[before.Count - end - 1], after[after.Count - end - 1])) end++;
            StoredMember[] Slice(List<StoredMember> list) => list.Skip(start).Take(list.Count - start - end).ToArray();
            past.Push(new(start, Slice(before), Slice(after)));
            future.Clear();
        }
    }
}
