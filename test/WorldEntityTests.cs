using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 覆盖 <see cref="World"/> 的实体创建、组件读写与销毁行为。
/// </summary>
public sealed class WorldEntityTests
{
    [Fact]
    public void CreateEntity_Empty_IsAlive()
    {
        using var world = new World();
        var e = world.CreateEntity();
        Assert.True(world.EManager.IsAlive(e));
    }

    [Fact]
    public void CreateEntity_WithSingleComponent_RoundTripsGetComponent()
    {
        using var world = new World();
        var p = new TestPosition { X = 1, Y = 2 };
        var e = world.CreateEntity(p);

        var read = world.GetComponent<TestPosition>(e);
        Assert.Equal(1f, read.X);
        Assert.Equal(2f, read.Y);
    }

    [Fact]
    public void SetComponent_UpdatesValue()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 0, Y = 0 });
        world.SetComponent(e, new TestPosition { X = 10, Y = 20 });

        var read = world.GetComponent<TestPosition>(e);
        Assert.Equal(10f, read.X);
        Assert.Equal(20f, read.Y);
    }

    /// <summary>
    /// 验证两个组件的初始数据均能完整读取。
    /// </summary>
    [Fact]
    public void CreateEntity_TwoComponents_BothReadable()
    {
        using var world = new World();
        var e = world.CreateEntity(
            new TestPosition { X = 3, Y = 4 },
            new TestVelocity { Dx = 1, Dy = -1 });

        var p = world.GetComponent<TestPosition>(e);
        var v = world.GetComponent<TestVelocity>(e);
        Assert.Equal(3f, p.X);
        Assert.Equal(4f, p.Y);
        Assert.Equal(1f, v.Dx);
        Assert.Equal(-1f, v.Dy);
    }

    /// <summary>
    /// 验证新增组件触发原型迁移后仍保留原有组件数据。
    /// </summary>
    [Fact]
    public void AddComponent_MigratesArchetype()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition { X = 1, Y = 4 });
        world.AddComponent(e, new TestVelocity { Dx = 2, Dy = 3 });

        Assert.True(world.IsAlive(e));
        Assert.Equal(1, world.GetEntityCount());
        var p = world.GetComponent<TestPosition>(e);
        var v = world.GetComponent<TestVelocity>(e);
        Assert.Equal(1f, p.X);
        Assert.Equal(4f, p.Y);
        Assert.Equal(2f, v.Dx);
        Assert.Equal(3f, v.Dy);
    }

    /// <summary>
    /// 验证移除组件后其不再匹配查询，同时保留其余组件数据。
    /// </summary>
    [Fact]
    public void RemoveComponent_DropsComponent()
    {
        using var world = new World();
        var e = world.CreateEntity(
            new TestPosition { X = 5, Y = 9 },
            new TestVelocity { Dx = 1, Dy = 0 });
        world.RemoveComponent<TestVelocity>(e);

        Assert.True(world.IsAlive(e));
        Assert.Equal(1, world.GetEntityCount());
        Assert.Equal(1, world.Query<TestPosition>().Count);
        Assert.Equal(0, world.Query<TestVelocity>().Count);
        Assert.False(world.GetEntityComponentOperation(e).HasComponent<TestVelocity>());
        var position = world.GetComponent<TestPosition>(e);
        Assert.Equal(5f, position.X);
        Assert.Equal(9f, position.Y);
    }

    [Fact]
    public void DestroyEntity_NoLongerAlive()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);
        Assert.False(world.EManager.IsAlive(e));
    }

    [Fact]
    public void CreateEntity_EmptyMask_Throws()
    {
        using var world = new World();
        Assert.Throws<ArgumentException>(() => world.CreateEntity(ComponentMask.Empty));
    }

    [Fact]
    public void GetEntityCount_TracksCreateAndDestroy()
    {
        using var world = new World();
        Assert.Equal(0, world.GetEntityCount());

        var a = world.CreateEntity();
        var b = world.CreateEntity(new TestPosition());
        Assert.Equal(2, world.GetEntityCount());

        world.DestroyEntity(a);
        Assert.Equal(1, world.GetEntityCount());

        world.DestroyEntity(b);
        Assert.Equal(0, world.GetEntityCount());
    }

    [Fact]
    public void GetEntityCount_InvalidDestroy_DoesNotChange()
    {
        using var world = new World();
        world.CreateEntity(new TestPosition());
        Assert.Equal(1, world.GetEntityCount());

        world.DestroyEntity(Entity.Empty);
        Assert.Equal(1, world.GetEntityCount());
    }
}
