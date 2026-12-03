using System.Collections.Concurrent;
using DictaKey.Diagnostics;

namespace DictaKey.Core;

/// <summary>
/// Runs actions (activate Claude, send shortcuts, wait) one after another on a background thread,
/// so the UI thread that hosts the keyboard hook never blocks.
/// </summary>
internal sealed class ActionWorker : IDisposable
{
    private readonly BlockingCollection<(string Name, Action Action)> _queue = [];
    private readonly Thread _thread;

    public ActionWorker()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "DictaKey worker" };
        _thread.Start();
    }

    private int _pending;

    /// <summary>True when no action is queued or running.</summary>
    public bool IsIdle => Volatile.Read(ref _pending) == 0;

    public void Enqueue(string name, Action action)
    {
        if (!_queue.IsAddingCompleted)
        {
            Interlocked.Increment(ref _pending);
            _queue.Add((name, action));
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(2000);
        _queue.Dispose();
    }

    private void Run()
    {
        foreach ((string name, Action action) in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Log.Error($"Action '{name}' failed", ex);
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        }
    }
}
