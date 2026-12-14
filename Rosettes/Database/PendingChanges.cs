namespace Rosettes.Database;

internal sealed class PendingChanges
{
    private int _dirty;

    public void Mark()
    {
        Volatile.Write(ref _dirty, 1);
    }

    private bool Claim()
    {
        return Interlocked.Exchange(ref _dirty, 0) != 0;
    }

    public static async Task SaveAsync<T>(IEnumerable<T> items, Func<T, PendingChanges> changes, Func<T[], Task<bool>> save)
    {
        // Claim each batch immediately before writing it.
        var dirty = items.Where(item => changes(item).Claim());
        string? failure = null;
        foreach (var batch in dirty.Chunk(50))
        {
            bool saved = false;
            try
            {
                saved = await save(batch);
            }
            catch (Exception ex)
            {
                failure ??= ex.Message;
            }

            if (saved) continue;
            foreach (var item in batch) changes(item).Mark();
            failure ??= "Some rows were missing during synchronization.";
        }

        if (failure is not null) throw new InvalidOperationException(failure);
    }
}
