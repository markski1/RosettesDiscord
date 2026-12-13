namespace Rosettes.Core;

// A fixed pool keeps per-ID serialization bounded even when IDs are never reused.
internal sealed class StripedLocks
{
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 128).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public SemaphoreSlim this[ulong id] => _locks[(uint)HashCode.Combine(id) % _locks.Length];
}
