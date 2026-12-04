using System.Security.Cryptography;
using System.Text;

namespace AiNetDecompiler.Output;

/// <summary>Machine-wide lock that keeps two exports from resetting the same output directory concurrently.</summary>
internal static class RunLock
{
    internal static IDisposable Acquire(string outputDirectory)
    {
        var canonicalOutput = Path.GetFullPath(outputDirectory).ToUpperInvariant();
        var mutexName = "AiNetDecompiler." + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalOutput)));
        var lease = new Lease(mutexName, out var acquired, out var failure);
        if (failure is not null)
        {
            lease.Dispose();
            throw new InvalidOperationException("Could not acquire the output run lock.", failure);
        }
        if (!acquired)
        {
            lease.Dispose();
            throw new InvalidOperationException("Another AiNetDecompiler run already owns this output directory.");
        }
        return lease;
    }

    // A Mutex belongs to the thread that acquired it, but the async run continues on arbitrary pool threads.
    // A dedicated thread therefore owns the mutex for the lifetime of the lease and releases it on Dispose.
    private sealed class Lease : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private readonly Thread _ownerThread;
        private bool _disposed;

        internal Lease(string mutexName, out bool acquired, out Exception? failure)
        {
            using var ready = new ManualResetEventSlim(false);
            var ownsMutex = false;
            Exception? lockFailure = null;
            _ownerThread = new Thread(() =>
            {
                try
                {
                    using var mutex = new Mutex(initiallyOwned: false, name: mutexName);
                    try { ownsMutex = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { ownsMutex = true; }
                    ready.Set();
                    if (!ownsMutex) return;
                    _release.Wait();
                    mutex.ReleaseMutex();
                }
                catch (Exception exception)
                {
                    lockFailure = exception;
                    ready.Set();
                }
            }) { IsBackground = true };
            _ownerThread.Start();
            ready.Wait();
            acquired = ownsMutex;
            failure = lockFailure;
            if (!acquired) _ownerThread.Join();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _release.Set();
            _ownerThread.Join();
            _release.Dispose();
        }
    }
}
