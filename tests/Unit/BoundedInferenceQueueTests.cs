using Aegis.Inference;
using Xunit;

namespace Aegis.UnitTests;

public sealed class BoundedInferenceQueueTests
{
    [Fact]
    public void DropOldest_CapsDepth_AndTracksDrops()
    {
        var queue = new BoundedDropOldestQueue<int>(capacity: 3);

        Assert.False(queue.Enqueue(1));
        Assert.False(queue.Enqueue(2));
        Assert.False(queue.Enqueue(3));
        Assert.True(queue.Enqueue(4));
        Assert.True(queue.Enqueue(5));

        Assert.Equal(3, queue.Count);
        Assert.Equal(2, queue.DroppedCount);

        Assert.True(queue.TryDequeue(out var first));
        Assert.Equal(3, first);
        Assert.True(queue.TryDequeue(out var second));
        Assert.Equal(4, second);
        Assert.True(queue.TryDequeue(out var third));
        Assert.Equal(5, third);
        Assert.False(queue.TryDequeue(out _));
    }
}
