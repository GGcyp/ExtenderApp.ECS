using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 批量创建与批量销毁实体与查询计数的一致性。
/// </summary>
public sealed class WorldBatchEntityTests
{
    [Fact]
    public void CreateEntity_SpanBatch_CreatesDistinctAliveEntities()
    {
        using var world = new World();
        Span<Entity> batch = stackalloc Entity[4];
        world.CreateEntity(batch);

        foreach (var e in batch)
        {
            Assert.True(world.EManager.IsAlive(e));
        }

        var distinct = new HashSet<Entity>();
        foreach (var e in batch)
            Assert.True(distinct.Add(e));
    }

    [Fact]
    public void CreateEntity_ArrayOverload_CreatesBatchNotComponent()
    {
        using var world = new World();
        var batch = new Entity[3];
        world.CreateEntity(batch);

        Assert.Equal(3, world.GetEntityCount());
        foreach (var e in batch)
            Assert.True(world.EManager.IsAlive(e));
    }

    [Fact]
    public void CreateEntity_BatchPlusSingles_QueryCountMatches()
    {
        using var world = new World();
        Span<Entity> emptyBatch = stackalloc Entity[5];
        world.CreateEntity(emptyBatch);

        world.CreateEntity(new TestPosition { X = 1, Y = 0 });
        world.CreateEntity(new TestPosition { X = 2, Y = 0 });

        Assert.Equal(2, world.Query<TestPosition>().Count);
    }

    /// <summary>
    /// 验证跨实体段批量创建及尾段回收后，复用编号不会使旧句柄重新生效。
    /// </summary>
    [Fact]
    public void CreateEntity_BatchAcrossSegments_ReusedTailRejectsStaleHandle()
    {
        using var world = new World();
        // 当前实体段容量为 4096，额外一项触发尾段分配。
        var entities = new Entity[4097];
        world.CreateEntity(entities.AsSpan());

        Assert.Equal(entities.Length, world.GetEntityCount());
        var distinct = new HashSet<Entity>();
        foreach (var entity in entities)
        {
            Assert.True(world.IsAlive(entity));
            Assert.True(distinct.Add(entity));
        }

        var oldTail = entities[^1];
        world.DestroyEntity(oldTail);
        Assert.False(world.IsAlive(oldTail));
        Assert.Equal(entities.Length - 1, world.GetEntityCount());

        var newTail = world.CreateEntity(new TestPosition { X = 6, Y = 8 });
        Assert.Equal(oldTail.Id, newTail.Id);
        Assert.NotEqual(oldTail.Version, newTail.Version);
        Assert.False(world.IsAlive(oldTail));
        Assert.True(world.IsAlive(newTail));

        world.DestroyEntity(oldTail);
        Assert.True(world.IsAlive(newTail));
        Assert.Equal(entities.Length, world.GetEntityCount());
        Assert.Equal(1, world.Query<TestPosition>().Count);
        Assert.Equal(6f, world.GetComponent<TestPosition>(newTail).X);
        for (int i = 0; i < entities.Length - 1; i++)
            Assert.True(world.IsAlive(entities[i]));
    }

    /// <summary>
    /// 验证批量销毁只处理有效且未重复销毁的实体。
    /// </summary>
    [Fact]
    public void DestroyEntity_BatchWithDuplicatesAndInvalidHandles_PreservesSurvivor()
    {
        using var world = new World();
        var stale = world.CreateEntity(new TestPosition());
        world.DestroyEntity(stale);

        var survivor = world.CreateEntity(new TestPosition { X = 11, Y = 12 });
        var first = world.CreateEntity(new TestPosition());
        var second = world.CreateEntity(new TestPosition());
        ReadOnlySpan<Entity> toKill = stackalloc Entity[]
        {
            first, Entity.Empty, stale, first, second, second
        };

        world.DestroyEntity(toKill);

        Assert.False(world.IsAlive(first));
        Assert.False(world.IsAlive(second));
        Assert.False(world.IsAlive(stale));
        Assert.True(world.IsAlive(survivor));
        Assert.Equal(1, world.GetEntityCount());
        Assert.Equal(1, world.Query<TestPosition>().Count);
        Assert.Equal(11f, world.GetComponent<TestPosition>(survivor).X);
        Assert.Equal(12f, world.GetComponent<TestPosition>(survivor).Y);
    }

    [Fact]
    public void DestroyEntity_ReadOnlySpan_RemovesAllFromQuery()
    {
        using var world = new World();
        var a = world.CreateEntity(new TestPosition());
        var b = world.CreateEntity(new TestPosition());
        var c = world.CreateEntity(new TestPosition());
        Assert.Equal(3, world.Query<TestPosition>().Count);

        ReadOnlySpan<Entity> toKill = stackalloc Entity[] { a, b, c };
        world.DestroyEntity(toKill);

        Assert.Equal(0, world.Query<TestPosition>().Count);
        Assert.False(world.EManager.IsAlive(a));
        Assert.False(world.EManager.IsAlive(b));
        Assert.False(world.EManager.IsAlive(c));
    }
}
