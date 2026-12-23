using Aegis.Capture;
using Aegis.SharedContracts;

namespace Aegis.Inference;

public interface IContentClassifier
{
    bool IsModelReady { get; }
    Task<InferenceScore> ClassifyAsync(CapturedFrame frame, DateTimeOffset nowUtc, CancellationToken cancellationToken);
}

/// <summary>
/// Bounded queue enforcing drop-oldest backpressure so inference backlog never grows unbounded.
/// </summary>
public sealed class BoundedDropOldestQueue<T>
{
    private readonly Queue<T> _queue = new();
    private readonly int _capacity;
    private readonly Action<T>? _onDrop;
    private readonly object _gate = new();
    private long _droppedCount;

    public BoundedDropOldestQueue(int capacity, Action<T>? onDrop = null)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        _capacity = capacity;
        _onDrop = onDrop;
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate) return _queue.Count;
        }
    }

    public long DroppedCount
    {
        get
        {
            lock (_gate) return _droppedCount;
        }
    }

    /// <summary>
    /// Enqueues an item. If the queue is at capacity, drops and disposes the oldest item first.
    /// Returns true if an older item was dropped.
    /// </summary>
    public bool Enqueue(T item)
    {
        var dropped = false;
        T? droppedItem = default;

        lock (_gate)
        {
            if (_queue.Count >= _capacity)
            {
                droppedItem = _queue.Dequeue();
                _droppedCount++;
                dropped = true;
            }

            _queue.Enqueue(item);
        }

        if (dropped)
        {
            _onDrop?.Invoke(droppedItem!);
            if (droppedItem is IDisposable disposable)
                disposable.Dispose();
        }

        return dropped;
    }

    public bool TryDequeue(out T? item)
    {
        lock (_gate)
        {
            if (_queue.Count == 0)
            {
                item = default;
                return false;
            }

            item = _queue.Dequeue();
            return true;
        }
    }

    public int Clear()
    {
        List<T> cleared;
        lock (_gate)
        {
            cleared = _queue.ToList();
            _queue.Clear();
        }

        foreach (var item in cleared)
        {
            if (item is IDisposable disposable)
                disposable.Dispose();
        }

        return cleared.Count;
    }
}

/// <summary>
/// Default fail-closed classifier used when no verified, licensed local ONNX model is configured.
/// Never downloads or executes unverified weights. Always disposes input frame immediately.
/// </summary>
public sealed class FailClosedUnverifiedClassifier : IContentClassifier
{
    public bool IsModelReady => false;

    public Task<InferenceScore> ClassifyAsync(CapturedFrame frame, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var score = new InferenceScore(
                FrameId: frame.Metadata.FrameId,
                InstanceId: frame.Metadata.InstanceId,
                CapturedAtUtc: frame.Metadata.CapturedAtUtc,
                ScoredAtUtc: nowUtc,
                ConfidenceScore: 0.0,
                Status: ClassifierStatus.ModelUnavailable,
                OpaqueErrorCode: "MODEL_NOT_VERIFIED");

            return Task.FromResult(score);
        }
        finally
        {
            frame.Dispose();
        }
    }
}
