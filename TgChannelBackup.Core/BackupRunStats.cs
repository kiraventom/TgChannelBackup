namespace TgChannelBackup.Core;

/// <summary>
/// Thread-safe counters of a single backup run. Registered as a singleton so the CLI can use them
/// to build the process exit code after the host stops.
/// </summary>
public class BackupRunStats
{
    private int _processed;
    private int _written;
    private int _mismatches;
    private int _errors;
    private int _retriedSuccess;
    private int _pendingRetries;
    private int _pendingRecovered;

    public int Processed => Volatile.Read(ref _processed);
    public int Written => Volatile.Read(ref _written);
    public int Mismatches => Volatile.Read(ref _mismatches);
    public int Errors => Volatile.Read(ref _errors);
    public int RetriedSuccess => Volatile.Read(ref _retriedSuccess);
    public int PendingRetries => Volatile.Read(ref _pendingRetries);
    public int PendingRecovered => Volatile.Read(ref _pendingRecovered);

    public void AddProcessed() => Interlocked.Increment(ref _processed);
    public void AddWritten() => Interlocked.Increment(ref _written);
    public void AddMismatches() => Interlocked.Increment(ref _mismatches);
    public void AddErrors() => Interlocked.Increment(ref _errors);
    public void AddRetriedSuccess() => Interlocked.Increment(ref _retriedSuccess);
    public void AddPendingRetries() => Interlocked.Increment(ref _pendingRetries);
    public void AddPendingRecovered() => Interlocked.Increment(ref _pendingRecovered);
}
