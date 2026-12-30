namespace EmberTrace.Internal.Buffering;

internal readonly struct SampleSlot(int index, int everyN)
{
    public readonly int Index = index;
    public readonly int EveryN = everyN;
}

internal sealed class SampleTicketPool
{
    public const int GlobalSlot = 0;
    private readonly long[] _issued;

    private readonly Dictionary<int, SampleSlot> _slotsById;

    public SampleTicketPool(IReadOnlyDictionary<int, int>? everyNById)
    {
        _slotsById = new Dictionary<int, SampleSlot>(everyNById?.Count ?? 0);

        if (everyNById is not null)
            foreach (var pair in everyNById.Where(pair => pair.Value > 1))
                _slotsById[pair.Key] = new SampleSlot(_slotsById.Count + 1, pair.Value);

        _issued = new long[_slotsById.Count + 1];
    }

    public int SlotCount => _issued.Length;

    public bool TryGetSlot(int id, out SampleSlot slot)
    {
        return _slotsById.TryGetValue(id, out slot);
    }

    // Ticket zero and every Nth ticket after it are retained. Deriving the
    // complement at snapshot time avoids a second shared write on each skip.
    public long CountSkipped(int globalEveryN)
    {
        var count = globalEveryN > 1 ? Skipped(GlobalSlot, globalEveryN) : 0;
        foreach (var slot in _slotsById.Values)
            count += Skipped(slot.Index, slot.EveryN);
        return count;
    }

    private long Skipped(int slot, int everyN)
    {
        var issued = Volatile.Read(ref _issued[slot]);
        return issued == 0 ? 0 : issued - 1 - (issued - 1) / everyN;
    }

    public long Next(int slot)
    {
        return Interlocked.Increment(ref _issued[slot]) - 1;
    }
}