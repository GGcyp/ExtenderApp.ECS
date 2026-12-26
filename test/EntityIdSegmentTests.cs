using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 核对实体编号跨段定位、槽位复用及原型行补位。
/// </summary>
public sealed class EntityIdSegmentTests
{
    /// <summary>
    /// 验证前三段的边界编号、未分配槽位、非法编号与错误版本。
    /// </summary>
    [Fact]
    public void Lookup_ChecksBoundariesAndRejectsInvalidHandles()
    {
        using var world = new World();
        var entities = new Entity[8193];
        world.CreateEntity(entities);
        foreach (int id in new[] { 1, 4095, 4096, 4097, 8192, 8193 })
        {
            var entity = entities[id - 1];
            Assert.Equal(id, entity.Id);
            world.AddComponent(entity, new TestPosition { X = id });
            Assert.True(world.IsAlive(entity));
            Assert.Equal((float)id, world.GetComponent<TestPosition>(entity).X);
            var stale = new Entity(id, entity.Version + 1);
            Assert.False(world.EManager.TryGetArchetype(stale, out _, out _));
            Assert.False(world.EManager.TryChangedArchetypeIndex(stale, 999));
            Assert.Equal((float)id, world.GetComponent<TestPosition>(entity).X);
        }

        foreach (int id in new[] { int.MinValue, -1, 0, 8194, 12289, int.MaxValue })
        {
            var invalid = new Entity(id, 1);
            Assert.False(world.EManager.IsAlive(invalid));
            Assert.False(world.EManager.TryGetArchetype(invalid, out _, out _));
        }
    }

    /// <summary>
    /// 验证中间段清空时尾段仍可定位，随后回收两段并复用编号不会复活旧句柄。
    /// </summary>
    [Fact]
    public void EmptyMiddleThenTail_ReuseRejectsRetiredVersions()
    {
        using var world = new World();
        var entities = new Entity[8193];
        world.CreateEntity(entities);
        var tail = entities[^1];
        world.AddComponent(tail, new TestPosition { X = 17 });
        world.DestroyEntity(entities.AsSpan(4096, 4096));
        Assert.True(world.IsAlive(entities[4095]));
        Assert.False(world.IsAlive(entities[4096]));
        Assert.Equal(17f, world.GetComponent<TestPosition>(tail).X);
        world.DestroyEntity(tail);
        Assert.False(world.IsAlive(tail));

        var reused = new Entity[4097];
        world.CreateEntity(reused);
        foreach (var current in reused)
        {
            Assert.InRange(current.Id, 4097, 8193);
            var old = entities[current.Id - 1];
            Assert.NotEqual(old.Version, current.Version);
            Assert.False(world.IsAlive(old));
            Assert.False(world.EManager.TryChangedArchetype(old, null, -1));
            Assert.True(world.IsAlive(current));
        }
        Assert.Equal(4097, reused.Distinct().Count());
        Assert.Equal(8193, world.GetEntityCount());
    }

    /// <summary>
    /// 验证同一原型行段内来自不同实体编号段的实体在迁移和销毁补位后仍能访问各自的数据。
    /// </summary>
    [Fact]
    public void SwapRemove_UpdatesRowsAcrossEntityIdSegments()
    {
        using var world = new World();
        var entities = new Entity[8193];
        world.CreateEntity(entities);
        var first = entities[4095];
        var middle = entities[4096];
        var last = entities[8192];
        foreach (var entity in new[] { first, middle, last })
            world.AddComponent(entity, new TestPosition { X = entity.Id });

        world.AddComponent(first, new TestVelocity { Dx = 7 });
        Assert.True(world.EManager.TryGetArchetype(last, out _, out int moved));
        Assert.Equal(0, moved);
        Assert.Equal(8193f, world.GetComponent<TestPosition>(last).X);
        world.DestroyEntity(last);
        Assert.True(world.EManager.TryGetArchetype(middle, out _, out int survivor));
        Assert.Equal(0, survivor);
        Assert.Equal(4097f, world.GetComponent<TestPosition>(middle).X);
        Assert.Equal(7f, world.GetComponent<TestVelocity>(first).Dx);
        world.RemoveComponent<TestVelocity>(first);
        Assert.Equal(4096f, world.GetComponent<TestPosition>(first).X);
    }
}
