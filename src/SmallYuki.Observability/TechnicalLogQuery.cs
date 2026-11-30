namespace SmallYuki.Observability;

internal sealed record TechnicalLogQuery(int Limit, string? JournalEpoch, long? After, long? Before)
{
    public bool Forward => After is not null;

    /// <summary>Checks the captured durable window before any event file is opened.</summary>
    public bool IsCurrent(TechnicalLogStatus status)
    {
        var sequence = After ?? Before;
        if (sequence is null) return true;
        if (JournalEpoch != status.JournalEpoch) return false;
        return sequence >= TechnicalLogJson.Sequence(status.OldestSequence) - 1 && sequence <= TechnicalLogJson.Sequence(status.LatestSequence);
    }
}
