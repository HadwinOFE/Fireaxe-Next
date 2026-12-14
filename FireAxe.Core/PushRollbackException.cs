namespace FireAxe;

public sealed class PushRollbackException(bool restored, Exception cause)
    : IOException(restored ? "Push failed. Previous links restored." : "Push failed. Recovery incomplete.", cause)
{
    public bool Restored { get; } = restored;
}
