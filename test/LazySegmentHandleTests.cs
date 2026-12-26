using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Components;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证实体段按需租用句柄数组时的行归属和回收行为。
/// </summary>
public sealed class LazySegmentHandleTests
{
    /// <summary>
    /// 全空句柄跨度不触发租用，后续首次写入仅在当前段建立数组。
    /// </summary>
    [Fact]
    public void ExplicitRange_OnlyMaterializesSegmentWithHandle()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        list.AddToSegmentRange(new Entity[16], new int[16], new ComponentHandle?[16], out _, out _);
        var handle = new ComponentHandlePool().Rent();
        list.AddToSegmentRange(new Entity[2], new int[2], new ComponentHandle?[] { null, handle }, out _, out _);
        Assert.Null(list[0].ComponentHandles);
        var handles = list[1].ComponentHandles;
        Assert.NotNull(handles);
        Assert.Null(handles[0]);
        Assert.Same(handle, handles[1]);
        Assert.True(list.TryRemoveFromSegment(17, out _, out _, out var removed, out _, out _));
        Assert.Same(handle, removed);
        removed!.Return();
        list.AddToSegment(default, null, out _, out _);
        Assert.Same(handles, list[1].ComponentHandles);
        Assert.All(handles, slot => Assert.Null(slot));
        for (int i = 17; i >= 0; i--)
            Assert.True(list.TryRemoveFromSegment(i, out _, out _, out _, out _, out _));
        Assert.Equal(1L, handle.Generation);
    }

    /// <summary>
    /// 段列表保持稳定时，并发首次请求只能发布同一份已清空的数组。
    /// </summary>
    [Fact]
    public void FirstRent_PublishesOneArray()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        list.AddToSegment(default, null, out _, out _);
        var results = new ComponentHandle?[32][];
        Parallel.For(0, results.Length, i => results[i] = list.Span[0].GetOrCreateComponentHandles());
        Assert.All(results, array => Assert.Same(list[0].ComponentHandles, array));
        Assert.All(results[0], slot => Assert.Null(slot));
        Assert.True(list.TryRemoveFromSegment(0, out _, out _, out _, out _, out _));
    }

    /// <summary>
    /// 无句柄的连续追加和空段重租均不应分配句柄数组。
    /// </summary>
    [Fact]
    public void NoHandles_AppendRemoveAndReuse_KeepStorageAbsent()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        list.AddToSegmentRange(new Entity[16], new int[16], default, out _, out int added);
        Assert.Equal(16, added);
        list.AddToSegment(default, null, out int last, out _);
        Assert.Equal(16, last);
        Assert.All(list, segment => Assert.Null(segment.ComponentHandles));
        Assert.True(list.TryRemoveFromSegment(0, out _, out _, out var removed, out _, out var changed));
        Assert.Null(removed);
        Assert.Null(changed);
        list.AddToSegment(default, null, out int filled, out _);
        Assert.Equal(15, filled);
        for (int i = last; i >= 0; i--)
            Assert.True(list.TryRemoveFromSegment(i, out _, out _, out _, out _, out _));
        Assert.Empty(list);
        list.AddToSegment(default, null, out _, out _);
        Assert.Null(list[0].ComponentHandles);
    }

    /// <summary>
    /// 混合批量追加后，补位句柄随行移动，删除和空段回收不重复归还。
    /// </summary>
    [Fact]
    public void MixedRange_SwapAndRecycle_PreserveHandleOwnership()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        var pool = new ComponentHandlePool();
        var first = pool.Rent();
        var tail = pool.Rent();
        list.AddToSegment(default, first, out _, out _);
        list.AddToSegmentRange(new Entity[2], new int[2], new ComponentHandle?[] { null, tail }, out _, out _);
        Assert.True(list.TryRemoveFromSegment(0, out _, out _, out var removed, out _, out var moved));
        Assert.Same(first, removed);
        Assert.Same(tail, moved);
        Assert.Equal(0, tail.GlobalIndex);
        Assert.Null(list[0].ComponentHandles![2]);
        removed!.Return();
        Assert.True(list.TryRemoveFromSegmentRange(new[] { 1, 0 }, new int[2], new int[2], new Entity[2], new ComponentHandle?[2]));
        Assert.Empty(list);
        Assert.Equal(1L, first.Generation);
        Assert.Equal(1L, tail.Generation);
        Assert.Equal(2, pool.Count);
        list.AddToSegment(default, null, out _, out _);
        Assert.Null(list[0].ComponentHandles);
    }

    /// <summary>
    /// 跨段迁移时验证有无句柄的源行、补位行以及已分配句柄数组的目标段。
    /// </summary>
    /// <param name="withSource">是否提前取得迁移实体的句柄。</param>
    /// <param name="withTail">是否提前取得段尾实体的句柄。</param>
    /// <param name="withTarget">目标段是否已有句柄。</param>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void MoveAndSwap_KeepLookupsValid(bool withSource, bool withTail, bool withTarget)
    {
        using var world = new World(WorldOptions.Lightweight);
        var target = world.CreateEntity(new TestPosition { X = -1 }, new TestVelocity());
        var destination = withTarget ? world.GetEntityComponentLookup(target) : default;
        var entities = new Entity[48];
        for (int i = 0; i < entities.Length; i++)
            entities[i] = world.CreateEntity(new TestPosition { X = i });
        var source = withSource ? world.GetEntityComponentLookup(entities[16]) : default;
        var tail = withTail ? world.GetEntityComponentLookup(entities[47]) : default;
        world.AddComponent(entities[16], new TestVelocity { Dx = 9 });
        if (!withSource) source = world.GetEntityComponentLookup(entities[16]);
        if (!withTail) tail = world.GetEntityComponentLookup(entities[47]);
        Assert.Equal(9f, source.GetComponent<TestVelocity>().Dx);
        Assert.Equal(16f, source.GetComponent<TestPosition>().X);
        Assert.Equal(47f, tail.GetComponent<TestPosition>().X);
        if (withTarget) Assert.Equal(-1f, destination.GetComponent<TestPosition>().X);
        world.RemoveComponent<TestVelocity>(entities[16]);
        Assert.False(source.TryGetComponent<TestVelocity>(out _));
        source.SetComponent(new TestPosition { X = 77 });
        Assert.Equal(77f, world.GetEntityComponentLookup(entities[16]).GetComponent<TestPosition>().X);
        world.DestroyEntity(entities[47]);
        Assert.False(tail.TryGetComponent<TestPosition>(out _));
        Assert.Equal(77f, source.GetComponent<TestPosition>().X);
        world.DestroyEntity(entities[16]);
        var replacement = world.CreateEntity(new TestPosition { X = 123 });
        Assert.Equal(123f, world.GetEntityComponentLookup(replacement).GetComponent<TestPosition>().X);
        Assert.False(source.TryGetComponent<TestPosition>(out _));
    }
}
