namespace RestrictionRemover;

/// <summary>Values changed by one option, and how to put them back.</summary>
internal sealed class Changes
{
    private readonly List<Action> _undo = [];

    public void Set<T>(T before, T after, Action<T> set)
    {
        if (!EqualityComparer<T>.Default.Equals(before, after))
        {
            set(after);
            _undo.Add(() => set(before));
        }
    }

    public void Undo()
    {
        // Last one first, in case something was changed twice.
        for (var i = _undo.Count - 1; i >= 0; i--)
        {
            _undo[i]();
        }

        _undo.Clear();
    }
}
