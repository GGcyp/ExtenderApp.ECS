using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Components;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证原型销毁时实体段、组件句柄和池化数组的所有权。
/// </summary>
public sealed class ArchetypeSegmentDisposalTests
{
    /// <summary>
    /// 世界释放后旧查找器失效，后续世界即使复用实体编号也不能通过旧查找器访问。
    /// </summary>
    [Fact]
    public void DisposeWorld_InvalidatesLookupAcrossWorlds()
    {
        using var first = new World(WorldOptions.Lightweight);
        var e = first.CreateEntity(new TestPosition { X = 10 });
        var old = first.GetEntityComponentLookup(e);
        Assert.True(first.EManager.TryGetArchetype(e, out var original, out int row));
        Assert.True(original!.TryGetComponentHandle(row, out var handle));
        long generation = handle.Generation;
        first.Dispose();
        Assert.NotEqual(generation, handle.Generation);
        Assert.Empty(original.Entities);
        Assert.Equal(0, original.EntityCount);
        using var second = new World(WorldOptions.Lightweight);
        var next = second.CreateEntity(new TestPosition { X = 20 });
        var current = second.GetEntityComponentLookup(next);
        first.Dispose();
        original.Dispose();
        Assert.False(old.TryGetComponent<TestPosition>(out _));
        Assert.Throws<InvalidOperationException>(() => old.GetComponent<TestPosition>());
        Assert.Throws<InvalidOperationException>(() => old.SetComponent(new TestPosition { X = 30 }));
        Assert.Equal(20f, current.GetComponent<TestPosition>().X);
    }

    /// <summary>
    /// 单独移除原型并异步释放时只归还仍在段内的句柄，多次释放不重复归还。
    /// </summary>
    [Fact]
    public async Task DisposeDetachedArchetype_ReturnsLiveHandlesOnce()
    {
        using var world = new World(WorldOptions.Lightweight);
        ComponentMask mask = new();
        mask.Add<TestPosition>();
        var a = world.AManager.GetOrCreateArchetype(mask);
        a.AddEntityRange(new Entity[49], new int[49]);
        var pool = new ComponentHandlePool();
        var live = pool.Rent();
        var removed = pool.Rent();
        a.Entities.Span[0].GetOrCreateComponentHandles()[0] = live;
        a.Entities.Span[2].GetOrCreateComponentHandles()[0] = removed;
        Assert.True(a.TryRemoveEntity(48, out _));
        Assert.Equal(1L, removed.Generation);
        Assert.Equal(2, a.ChunkCount);
        Assert.True(world.AManager.RemoveArchetype(mask, default));
        await a.DisposeAsync();
        a.Dispose();
        await a.DisposeAsync();
        Assert.Equal(1L, live.Generation);
        Assert.Equal(1L, removed.Generation);
        Assert.Equal(2, pool.Count);
        Assert.Empty(a.Entities);
        Assert.Equal(0, a.EntityCount);
    }

    /// <summary>
    /// 交替销毁和创建世界，验证存活世界间没有共享实体或句柄数组。
    /// </summary>
    [Fact]
    public void RepeatedDispose_LeavesLiveWorldArraysDisjoint()
    {
        using var anchor = new World(WorldOptions.Lightweight);
        var stable = anchor.CreateEntity(new TestPosition { X = -1 });
        var lookup = anchor.GetEntityComponentLookup(stable);
        Assert.True(anchor.EManager.TryGetArchetype(stable, out var original, out _));
        for (int i = 0; i < 8; i++)
        {
            using var left = new World(WorldOptions.Lightweight);
            using var right = new World(WorldOptions.Lightweight);
            var x = left.CreateEntity(new TestPosition { X = i });
            var y = right.CreateEntity(new TestPosition { X = i + 100 });
            var previous = left.GetEntityComponentLookup(x);
            var current = right.GetEntityComponentLookup(y);
            Assert.True(left.EManager.TryGetArchetype(x, out var a, out _));
            Assert.True(right.EManager.TryGetArchetype(y, out var b, out _));
            Assert.NotSame(a!.Entities[0].Entities, b!.Entities[0].Entities);
            Assert.NotSame(a.Entities[0].ComponentHandles, b.Entities[0].ComponentHandles);
            Assert.NotSame(original!.Entities[0].Entities, a.Entities[0].Entities);
            Assert.NotSame(original.Entities[0].ComponentHandles, a.Entities[0].ComponentHandles);
            left.Dispose();
            left.Dispose();
            Assert.Empty(a.Entities);
            Assert.False(previous.TryGetComponent<TestPosition>(out _));
            Assert.Equal(i + 100f, current.GetComponent<TestPosition>().X);
            Assert.Equal(-1f, lookup.GetComponent<TestPosition>().X);
        }
    }

    /// <summary>
    /// 迁移并发生补位后销毁源原型，不得归还已经迁往目标原型的句柄。
    /// </summary>
    [Fact]
    public void DisposeSourceAfterMove_OnlyInvalidatesRemainingRows()
    {
        using var world = new World(WorldOptions.Lightweight);
        var e = world.CreateEntity(new TestPosition { X = 1 });
        var other = world.CreateEntity(new TestPosition { X = 2 });
        var moved = world.GetEntityComponentLookup(e);
        var swapped = world.GetEntityComponentLookup(other);
        Assert.True(world.EManager.TryGetArchetype(e, out var source, out _));
        world.AddComponent(e, new TestVelocity { Dx = 7 });
        Assert.Equal(2f, swapped.GetComponent<TestPosition>().X);
        Assert.True(world.AManager.RemoveArchetype(source!.ComponentMask, default, true));
        Assert.Empty(source.Entities);
        Assert.False(swapped.TryGetComponent<TestPosition>(out _));
        Assert.Equal(7f, moved.GetComponent<TestVelocity>().Dx);
        world.Dispose();
        Assert.False(moved.TryGetComponent<TestPosition>(out _));
    }
}
