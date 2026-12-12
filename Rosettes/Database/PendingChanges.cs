namespace Rosettes.Database;

internal sealed class PendingChanges
{
    private int _dirty;

    public void Mark() => Volatile.Write(ref _dirty, 1);

    public async Task SaveAsync<T>(T item, Func<T, Task<bool>> save)
    {
        // Claim only changes made before this write.
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;

        bool saved = false;
        try
        {
            saved = await save(item);
        }
        finally
        {
            if (!saved) Mark();
        }
    }
}
