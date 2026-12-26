using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Archetypes;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证原型全局行号在预设区和固定区的定位与回收行为。
/// </summary>
public sealed class ArchetypeRowLocationTests
{
    /// <summary>
    /// 以逐段追加时返回的实际位置为基准，逐行验证所有预设段、三个固定段及未分配行。
    /// </summary>
    [Fact]
    public void Locate_AllRowsAcrossPresetAndFixedSegments()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        try
        {
            Assert.False(list.TryFindLocalIndexForGlobalIndex(0, out _, out _));
            int[] capacities = [16, 32, 64, 128, 256, 512, 1024, 2048, 2048, 2048];
            int start = 0;
            for (int segment = 0; segment < capacities.Length; segment++)
            {
                int size = capacities[segment];
                var indices = new int[size];
                int actual = list.AddToSegmentRange(new Entity[size], indices, default, out int first, out int added);
                Assert.Equal(segment, actual);
                Assert.Equal(0, first);
                Assert.Equal(size, added);
                Assert.Equal(size, list[segment].Entities.Length);
                for (int row = 0; row < size; row++)
                {
                    Assert.Equal(start + row, indices[row]);
                    Assert.True(list.TryFindLocalIndexForGlobalIndex(indices[row], out int local, out int chunk));
                    Assert.Equal(segment, chunk);
                    Assert.Equal(row, local);
                }
                start += size;
                Assert.False(list.TryFindLocalIndexForGlobalIndex(start, out _, out _));
            }
            foreach (int invalid in new[] { int.MinValue, -1, start, int.MaxValue })
                Assert.False(list.TryFindLocalIndexForGlobalIndex(invalid, out _, out _));
        }
        finally
        {
            list.ReturnAllSegments();
        }
    }

    /// <summary>
    /// 清空中间固定段后核对后续段的起点，回收连续空尾段后重新追加。
    /// </summary>
    [Fact]
    public void Locate_EmptyMiddleAndRecycledTail()
    {
        var list = new ArchetypeEntitySegmentInfoList(1);
        try
        {
            for (int i = 0; i <= 4080; i++)
                list.AddToSegment(new Entity(i + 1, 1), null, out _, out _);
            for (int i = 4079; i >= 2032; i--)
                Assert.True(list.TryRemoveFromSegment(i, out _, out _, out _, out _, out _));
            Assert.False(list.TryFindLocalIndexForGlobalIndex(2032, out _, out _));
            Assert.False(list.TryFindLocalIndexForGlobalIndex(4079, out _, out _));
            Assert.True(list.TryFindLocalIndexForGlobalIndex(4080, out int local, out int segment));
            Assert.Equal(8, segment);
            Assert.Equal(0, local);
            Assert.True(list.TryRemoveFromSegment(4080, out _, out _, out _, out _, out _));
            Assert.Equal(7, list.Count);
            Assert.False(list.TryFindLocalIndexForGlobalIndex(4080, out _, out _));
            for (int i = 2032; i <= 4080; i++)
            {
                list.AddToSegment(new Entity(i + 1, 2), null, out int index, out _);
                Assert.Equal(i, index);
                Assert.True(list.TryFindLocalIndexForGlobalIndex(i, out local, out segment));
                Assert.Equal(new Entity(i + 1, 2), list[segment].Entities[local]);
            }
            Assert.False(list.TryFindLocalIndexForGlobalIndex(4081, out _, out _));
        }
        finally
        {
            list.ReturnAllSegments();
        }
    }

    /// <summary>
    /// 在边界行迁移并补位，核对源句柄、补位句柄和回收后的旧句柄。
    /// </summary>
    /// <param name="start">待迁移段的首行号。</param>
    /// <param name="end">同段最后一个有效行号。</param>
    [Theory]
    [InlineData(1008, 2031)]
    [InlineData(2032, 4079)]
    [InlineData(4080, 4082)]
    public void MoveAcrossBoundary_HandlesFollowSwap(int start, int end)
    {
        using var world = new World(WorldOptions.Lightweight);
        var entities = new Entity[end + 1];
        for (int i = 0; i <= end; i++)
            entities[i] = world.CreateEntity(new TestPosition { X = i });
        var previous = world.GetEntityComponentLookup(entities[start - 1]);
        var source = world.GetEntityComponentLookup(entities[start]);
        var tail = world.GetEntityComponentLookup(entities[end]);
        world.AddComponent(entities[start], new TestVelocity { Dx = 9 });
        Assert.True(world.EManager.TryGetArchetype(entities[end], out var table, out int index));
        Assert.Equal(start, index);
        Assert.False(table!.Entities.TryFindLocalIndexForGlobalIndex(end, out _, out _));
        Assert.Equal((float)end, tail.GetComponent<TestPosition>().X);
        Assert.Equal(9f, source.GetComponent<TestVelocity>().Dx);
        world.RemoveComponent<TestVelocity>(entities[start]);
        Assert.Equal((float)start, source.GetComponent<TestPosition>().X);
        Assert.False(source.TryGetComponent<TestVelocity>(out _));
        world.DestroyEntity(entities[end]);
        Assert.False(tail.TryGetComponent<TestPosition>(out _));
        Assert.Equal((float)start, source.GetComponent<TestPosition>().X);
        Assert.Equal((float)(start - 1), previous.GetComponent<TestPosition>().X);
    }
}
