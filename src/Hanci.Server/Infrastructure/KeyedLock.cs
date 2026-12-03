using System.Collections.Concurrent;

namespace Hanci.Server.Infrastructure;

/// <summary>
/// Aynı adisyon üzerindeki işlemleri sıraya sokar (iki garson aynı anda aynı masaya yazarsa
/// ikisi de kaydedilir, biri diğerini ezmez). Tek sunucu olduğu için bellek içi kilit yeterli;
/// veritabanındaki xmin sürüm kontrolü ikinci savunma hattıdır.
/// </summary>
public sealed class KeyedLock
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> AcquireAsync(Guid key, CancellationToken ct = default)
    {
        var semaphore = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);
        return new Releaser(semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) semaphore.Release();
        }
    }
}
