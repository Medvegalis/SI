namespace SImulator.ViewModel.ButtonManagers.Esp;

/// <summary>
/// Rejects duplicate press events by remembering recently seen (player, eventId) pairs.
/// Not thread-safe; intended for use on a single thread (the UI dispatch thread).
/// </summary>
public sealed class EspPressDeduplicator
{
    private readonly int _capacity;
    private readonly HashSet<(int Player, long EventId)> _recent;
    private readonly Queue<(int Player, long EventId)> _order;

    public EspPressDeduplicator(int capacity = 128)
    {
        _capacity = capacity;
        _recent = new HashSet<(int, long)>();
        _order = new Queue<(int, long)>();
    }

    /// <summary>
    /// Returns true when the (player, eventId) pair was already seen recently.
    /// </summary>
    public bool IsDuplicate(int player, long eventId)
    {
        var key = (player, eventId);

        if (!_recent.Add(key))
        {
            return true;
        }

        _order.Enqueue(key);

        while (_order.Count > _capacity)
        {
            _recent.Remove(_order.Dequeue());
        }

        return false;
    }
}
