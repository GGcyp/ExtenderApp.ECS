using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证原型迁移时共有组件、空标签、关系与组件句柄的列归属。
/// </summary>
public sealed class ComponentIntersectionTests
{
    /// <summary>
    /// 验证源表与目标表各有独占列时，共有值、引用及补位句柄仍指向正确实体。
    /// </summary>
    [Fact]
    public void PartialIntersection_PreservesManagedValuesAndBothHandles()
    {
        using var world = new World(WorldOptions.Lightweight);
        var target = world.CreateEntity();
        var source = world.CreateEntity(new TestPosition { X = 11 });
        var tail = world.CreateEntity(new TestPosition { X = 22 });
        var context = new TestEcsContext { Name = "迁移行" };
        var other = new TestEcsContext { Name = "补位行" };
        foreach (var entity in new[] { source, tail })
        {
            world.AddComponent<ValueTuple>(entity);
            world.AddComponent(entity, new TestVelocity { Dx = entity.Id });
            world.AddComponent(entity, entity == source ? context : other);
            world.AddComponent(entity, new ValueTuple<TestEcsContext>(entity == source ? context : other));
            world.AddRelation<TestChildOf>(entity, target);
        }
        var moved = world.GetEntityComponentLookup(source);
        var swapped = world.GetEntityComponentLookup(tail);
        var mask = new ComponentMask();
        mask.Add<ValueTuple>();
        mask.Add<TestPosition>();
        mask.Add<TestEcsContext>();
        mask.Add<ValueTuple<TestEcsContext>>();
        mask.Add<TestHealth>();
        world.EManager.ChangeMask(world, source, mask);

        Assert.True(world.GetEntityComponentOperation(source).HasComponent<ValueTuple>());
        Assert.False(moved.TryGetComponent<TestVelocity>(out _));
        Assert.Same(context, moved.GetComponent<TestEcsContext>());
        Assert.Same(context, moved.GetComponent<ValueTuple<TestEcsContext>>().Item1);
        Assert.Same(other, swapped.GetComponent<TestEcsContext>());
        Assert.Same(other, swapped.GetComponent<ValueTuple<TestEcsContext>>().Item1);
        Assert.Equal((float)tail.Id, swapped.GetComponent<TestVelocity>().Dx);
        Assert.Equal(11f, moved.GetComponent<TestPosition>().X);
        Assert.Equal(22f, swapped.GetComponent<TestPosition>().X);
        moved.SetComponent(new TestHealth { Value = 37 });
        Assert.Equal(37, world.GetComponent<TestHealth>(source).Value);
        Assert.True(world.TryGetRelationTarget<TestChildOf>(source, out var parent));
        Assert.Equal(target, parent);
        world.DestroyEntity(tail);
        Assert.False(swapped.TryGetComponent<TestPosition>(out _));
        Assert.Same(context, moved.GetComponent<TestEcsContext>());
    }

    /// <summary>
    /// 验证仅共享空标签时可以迁移到无共有数据列的原型。
    /// </summary>
    [Fact]
    public void SharedTagOnly_SkipsDataCopy()
    {
        using var world = new World(WorldOptions.Lightweight);
        var entity = world.CreateEntity(new TestPosition { X = 1 });
        world.AddComponent<ValueTuple>(entity);
        var lookup = world.GetEntityComponentLookup(entity);
        var mask = new ComponentMask();
        mask.Add<ValueTuple>();
        mask.Add<TestVelocity>();
        world.EManager.ChangeMask(world, entity, mask);
        Assert.True(world.GetEntityComponentOperation(entity).HasComponent<ValueTuple>());
        Assert.False(lookup.TryGetComponent<TestPosition>(out _));
        lookup.SetComponent(new TestVelocity { Dx = 12 });
        world.RemoveComponent<ValueTuple>(entity);
        Assert.Equal(12f, lookup.GetComponent<TestVelocity>().Dx);
        Assert.False(world.GetEntityComponentOperation(entity).HasComponent<ValueTuple>());
    }
}
