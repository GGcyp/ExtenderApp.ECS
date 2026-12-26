using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Archetypes;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证不同注册顺序下世界组件与实体组件的存储隔离和块复用。
/// </summary>
public sealed class ChunkProviderAuditTests
{
    /// <summary>
    /// 空结构体的默认值也占用世界组件槽位，移除后不再存在。
    /// </summary>
    [Fact]
    public void EmptyWorldValueUsesSlotPresence()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.SetWorldComponent(default(ValueTuple));
        Assert.True(world.HasWorldComponent<ValueTuple>());
        Assert.True(world.TryGetWorldComponent<ValueTuple>(out _));
        Assert.True(world.RemoveWorldComponent<ValueTuple>());
        Assert.False(world.HasWorldComponent<ValueTuple>());
        Assert.False(world.TryUpdateWorldComponent(default(ValueTuple)));
    }

    /// <summary>
    /// 专用于实体组件先注册的场景，避免其他用例影响首次注册顺序。
    /// </summary>
    private struct EntityFirstValue
    {
        public int Number;
    }

    /// <summary>
    /// 实体组件先注册时，添加和移除标签均应保留两行数据及世界组件值。
    /// </summary>
    [Fact]
    public void MigrateAfterEntityFirstRegistration()
    {
        using var world = new World(WorldOptions.Lightweight);
        var a = world.CreateEntity(new EntityFirstValue { Number = 1 });
        var b = world.CreateEntity(new EntityFirstValue { Number = 2 });
        world.SetWorldComponent(new EntityFirstValue { Number = 7 });
        world.AddComponent(a, new TestTag { Value = 3 });
        Assert.Equal(1, world.GetComponent<EntityFirstValue>(a).Number);
        Assert.Equal(2, world.GetComponent<EntityFirstValue>(b).Number);
        Assert.Equal(7, world.GetWorldComponent<EntityFirstValue>().Number);
        world.RemoveComponent<TestTag>(a);
        Assert.Equal(1, world.GetComponent<EntityFirstValue>(a).Number);
        Assert.Equal(2, world.GetComponent<EntityFirstValue>(b).Number);
        Assert.Equal(7, world.GetWorldComponent<EntityFirstValue>().Number);
    }

    /// <summary>
    /// 专用于观察跨世界租还的组件，避免其他用例占用同一对象池。
    /// </summary>
    private struct PoolValue
    {
        public int Number;
    }

    /// <summary>
    /// 验证实体块跨世界复用，世界组件的创建、更新和移除不占用实体块。
    /// </summary>
    [Fact]
    public void ReusesEntityBlockIndependentlyOfWorldComponents()
    {
        using (var first = new World(WorldOptions.Lightweight))
        {
            var entity = first.CreateEntity(new PoolValue { Number = 10 });
            first.SetWorldComponent(new PoolValue { Number = 20 });
            first.DestroyEntity(entity);
            Assert.Equal(20, first.GetWorldComponent<PoolValue>().Number);
        }

        var rows = Assert.IsType<ArchetypeChunkProvider<PoolValue>>(
            ArchetypeChunkProvider.GetOrCreate(typeof(PoolValue)));
        Assert.Equal(1, rows.Count);
        var rowBlock = rows.Rent();
        Assert.IsType<UnmanagedArchetypeChunk<PoolValue>>(rowBlock);
        rows.Return(rowBlock);

        using (var second = new World(WorldOptions.Lightweight))
        {
            Assert.False(second.HasWorldComponent<PoolValue>());
            second.SetWorldComponent(new PoolValue { Number = 7 });
            Assert.False(rowBlock.IsActive);
            Assert.Equal(1, rows.Count);
            var a = second.CreateEntity(new PoolValue { Number = 1 });
            var b = second.CreateEntity(new PoolValue { Number = 2 });
            Assert.Equal(0, rows.Count);
            Assert.True(rowBlock.IsActive);
            Assert.Equal(1, second.GetComponent<PoolValue>(a).Number);
            Assert.Equal(2, second.GetComponent<PoolValue>(b).Number);
            Assert.Equal(7, second.GetWorldComponent<PoolValue>().Number);
            second.SetComponent(a, new PoolValue { Number = 11 });
            Assert.Equal(7, second.GetWorldComponent<PoolValue>().Number);
            second.SetWorldComponent(new PoolValue { Number = 8 });
            Assert.Equal(11, second.GetComponent<PoolValue>(a).Number);
            Assert.True(second.RemoveWorldComponent<PoolValue>());
            Assert.False(second.HasWorldComponent<PoolValue>());
            Assert.True(rowBlock.IsActive);
            Assert.Equal(0, rows.Count);
            Assert.Equal(11, second.GetComponent<PoolValue>(a).Number);
            Assert.Equal(2, second.GetComponent<PoolValue>(b).Number);
            second.SetWorldComponent(new PoolValue { Number = 9 });
            second.DestroyEntity(a);
            second.DestroyEntity(b);
            Assert.False(rowBlock.IsActive);
            Assert.Equal(9, second.GetWorldComponent<PoolValue>().Number);
            Assert.Equal(1, rows.Count);
        }
        Assert.False(rowBlock.IsActive);
        Assert.Equal(1, rows.Count);
    }

    /// <summary>
    /// 移除或释放世界组件时，同类型的独立实体对象和另一世界的组件仍可使用。
    /// </summary>
    [Fact]
    public void DisposeWorldComponentOnlyReleasesItsOwnInstance()
    {
        using var other = new World(WorldOptions.Lightweight);
        using var otherValue = new MemoryStream();
        using var overwritten = new MemoryStream();
        using var removed = new MemoryStream();
        using var replacement = new MemoryStream();
        using var entityValue = new MemoryStream();
        other.SetWorldComponent(otherValue);
        var survivor = other.CreateEntity(entityValue);
        using (var world = new World(WorldOptions.Lightweight))
        {
            world.SetWorldComponent(overwritten);
            world.SetWorldComponent(removed);
            Assert.True(overwritten.CanRead);
            var entity = world.CreateEntity(entityValue);
            Assert.True(world.RemoveWorldComponent<MemoryStream>());
            Assert.False(removed.CanRead);
            Assert.Same(entityValue, world.GetComponent<MemoryStream>(entity));
            Assert.True(entityValue.CanRead);
            world.SetWorldComponent(replacement);
            Assert.True(replacement.CanRead);
        }
        Assert.False(replacement.CanRead);
        Assert.True(overwritten.CanRead);
        Assert.Same(otherValue, other.GetWorldComponent<MemoryStream>());
        Assert.True(otherValue.CanRead);
        Assert.Same(entityValue, other.GetComponent<MemoryStream>(survivor));
        Assert.True(entityValue.CanRead);
    }

    /// <summary>
    /// 用于跨世界双行写入的组件。
    /// </summary>
    private struct PairValue
    {
        public int Number;
    }

    /// <summary>
    /// 用于单实体迁移的组件。
    /// </summary>
    private struct MoveValue
    {
        public int Number;
    }

    /// <summary>
    /// 前一世界释放后，下一世界的普通组件应支持两行独立数据。
    /// </summary>
    [Fact]
    public void SecondRowAfterWorldComponent()
    {
        using (var previous = new World(WorldOptions.Lightweight))
            previous.SetWorldComponent(new PairValue { Number = 7 });
        using var world = new World(WorldOptions.Lightweight);
        var a = world.CreateEntity(new PairValue { Number = 1 });
        var b = world.CreateEntity(new PairValue { Number = 2 });
        Assert.Equal(1, world.GetComponent<PairValue>(a).Number);
        Assert.Equal(2, world.GetComponent<PairValue>(b).Number);
    }

    /// <summary>
    /// 一次添加组件引起的迁移应保留原值和世界组件值。
    /// </summary>
    [Fact]
    public void MigrateAfterWorldComponent()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.SetWorldComponent(new MoveValue { Number = 7 });
        var e = world.CreateEntity(new MoveValue { Number = 1 });
        world.AddComponent(e, new TestTag { Value = 2 });
        Assert.Equal(1, world.GetComponent<MoveValue>(e).Number);
        Assert.Equal(7, world.GetWorldComponent<MoveValue>().Number);
    }
}
