namespace PersonaStudio.Worker;

/// <summary>
/// When the worker last used the database. Housekeeping runs while it's awake anyway, so an idle app lets the
/// serverless database auto-pause (it pauses after an hour without queries).
/// </summary>
public sealed class DatabaseActivity
{
    private long _lastTicks = DateTimeOffset.MinValue.UtcTicks;

    public DateTimeOffset LastActiveAt => new(Interlocked.Read(ref _lastTicks), TimeSpan.Zero);

    public void Touch(DateTimeOffset at) => Interlocked.Exchange(ref _lastTicks, at.UtcTicks);
}
