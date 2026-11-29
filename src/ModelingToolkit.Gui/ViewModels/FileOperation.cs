namespace ModelingToolkit.Gui.ViewModels;

/// <summary>
/// The reading or the writing of a file, one at a time: its progress, its cancellation, and the end of it, which the
/// window waits for before closing. A file being read can be cancelled; one being written is written to the end, so
/// that the saving is neither lost nor half done.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The operation going on is owned by the method that began it, which disposes it.")]
internal sealed class FileOperation
{
    private Running? _running;
    private TaskCompletionSource _idle = Completed();

    /// <summary>Whether a file is being read or written.</summary>
    public bool IsBusy => _running is not null;

    /// <summary>Raised when an operation begins or ends.</summary>
    public event EventHandler? BusyChanged;

    /// <summary>Raised, on the thread that began the operation, with the part of it done, from 0 to 1.</summary>
    public event EventHandler<double>? ProgressChanged;

    /// <summary>
    /// Begins an operation, which disposing the result ends; its token is cancelled by <see cref="Cancel"/>, and its
    /// progress reported on the thread that begins it, as <see cref="Progress{T}"/> does. One going on is cancelled.
    /// </summary>
    public Running Begin(bool saving)
    {
        if (_running is { } before)
        {
            before.Cancel();
            before.Dispose();
        }
        _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _running = new Running(this, saving);
        ProgressChanged?.Invoke(this, 0);
        BusyChanged?.Invoke(this, EventArgs.Empty);
        return _running;
    }

    /// <summary>Stops the operation going on.</summary>
    public void Cancel() => _running?.Cancel();

    /// <summary>Completes once no file is read or written: a reading is cancelled, a writing waited for.</summary>
    public Task WhenIdleAsync()
    {
        if (_running is { IsSaving: false } reading)
        {
            reading.Cancel();
        }
        return _idle.Task;
    }

    private void Ended(Running running)
    {
        if (!ReferenceEquals(_running, running))
        {
            return;
        }
        _running = null;
        _idle.TrySetResult();
        BusyChanged?.Invoke(this, EventArgs.Empty);
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }

    /// <summary>An operation going on, which disposing ends.</summary>
    public sealed class Running : IDisposable
    {
        private readonly FileOperation _owner;
        private readonly CancellationTokenSource _cancellation = new();
        private bool _ended;

        internal Running(FileOperation owner, bool saving)
        {
            _owner = owner;
            IsSaving = saving;
            Progress = new Progress<double>(done => owner.ProgressChanged?.Invoke(owner, done));
        }

        public bool IsSaving { get; }

        public CancellationToken Token => _cancellation.Token;

        /// <summary>Reports the part done on the thread that began the operation.</summary>
        public IProgress<double> Progress { get; }

        internal void Cancel()
        {
            if (!_ended)
            {
                _cancellation.Cancel();
            }
        }

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }
            _ended = true;
            _cancellation.Dispose();
            _owner.Ended(this);
        }
    }
}
