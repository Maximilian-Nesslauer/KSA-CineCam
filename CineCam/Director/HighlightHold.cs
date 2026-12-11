namespace CineCam.Director;

/// <summary>
/// Clears highlight values for the frames of a clean picture and gives them back after it. A window of the game sets
/// such a value only when its hover changes, so a value that the mod clears does not come back by itself.
/// </summary>
public sealed class HighlightHold<TItem, TValue> where TItem : class
{
    private readonly List<(TItem Item, TValue Value)> _held = [];
    private readonly Func<TItem, TValue> _get;
    private readonly Action<TItem, TValue> _set;
    private readonly TValue _cleared;

    public HighlightHold(Func<TItem, TValue> get, Action<TItem, TValue> set, TValue cleared)
    {
        _get = get;
        _set = set;
        _cleared = cleared;
    }

    public int Count => _held.Count;

    /// <summary>Clears the value of the item when it is not the cleared value, and keeps the old value.</summary>
    public void Clear(TItem item)
    {
        TValue value = _get(item);
        if (EqualityComparer<TValue>.Default.Equals(value, _cleared))
            return;
        _held.Add((item, value));
        _set(item, _cleared);
    }

    /// <summary>
    /// Forgets the held values. The windows of the game keep their own lists of the items they coloured and skip an
    /// item that has the value already, so a value given back after the game cleared its list would stay for good.
    /// </summary>
    public void Discard() => _held.Clear();

    /// <summary>
    /// Gives each held item its old value back, but only while it still has the cleared value, because a value that the
    /// game set in the meantime is newer.
    /// </summary>
    public void Restore()
    {
        foreach ((TItem item, TValue value) in _held)
        {
            if (EqualityComparer<TValue>.Default.Equals(_get(item), _cleared))
                _set(item, value);
        }
        _held.Clear();
    }
}
