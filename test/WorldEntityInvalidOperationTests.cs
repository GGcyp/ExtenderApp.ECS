using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证已销毁实体调用组件 API 时的异常及实体状态隔离行为。
/// </summary>
public sealed class WorldEntityInvalidOperationTests
{
    /// <summary>
    /// 验证读取已销毁实体的组件时抛出无效操作异常。
    /// </summary>
    [Fact]
    public void GetComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        Assert.Throws<InvalidOperationException>(() => world.GetComponent<TestPosition>(e));
        Assert.False(world.IsAlive(e));
        Assert.Equal(0, world.GetEntityCount());
    }

    /// <summary>
    /// 验证写入已销毁实体的组件时抛出无效操作异常。
    /// </summary>
    [Fact]
    public void SetComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        Assert.Throws<InvalidOperationException>(() =>
            world.SetComponent(e, new TestPosition { X = 1, Y = 1 }));
        Assert.False(world.IsAlive(e));
        Assert.Equal(0, world.GetEntityCount());
    }

    /// <summary>
    /// 验证为已销毁实体添加组件时抛出无效操作异常。
    /// </summary>
    [Fact]
    public void AddComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        Assert.Throws<InvalidOperationException>(() =>
            world.AddComponent(e, new TestVelocity()));
        Assert.False(world.IsAlive(e));
        Assert.Equal(0, world.GetEntityCount());
    }

    /// <summary>
    /// 验证实体编号复用后，旧句柄无法读取或修改新实体的组件。
    /// </summary>
    [Fact]
    public void ComponentOperations_AfterIdReuse_RejectStaleHandle()
    {
        using var world = new World();
        var stale = world.CreateEntity(new TestPosition());
        world.DestroyEntity(stale);
        var replacement = world.CreateEntity(new TestPosition { X = 13, Y = 17 });

        Assert.Equal(stale.Id, replacement.Id);
        Assert.NotEqual(stale.Version, replacement.Version);
        Assert.Throws<InvalidOperationException>(() => world.GetComponent<TestPosition>(stale));
        Assert.Throws<InvalidOperationException>(() =>
            world.SetComponent(stale, new TestPosition { X = 99, Y = 99 }));
        Assert.Throws<InvalidOperationException>(() => world.AddComponent(stale, new TestVelocity()));

        Assert.False(world.IsAlive(stale));
        Assert.True(world.IsAlive(replacement));
        Assert.Equal(1, world.GetEntityCount());
        Assert.Equal(0, world.Query<TestVelocity>().Count);
        var position = world.GetComponent<TestPosition>(replacement);
        Assert.Equal(13f, position.X);
        Assert.Equal(17f, position.Y);
    }

    /// <summary>
    /// 64 字节无引用字段块，用于拼出超过单元素上限的大组件。
    /// </summary>
#pragma warning disable CS0649 // 测试桩组件仅用于撑大小，字段从不赋值
    private struct Block64
    {
        public long A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 256 字节组件（4 × 64 字节），超过 <c>Chunk.MaxElementSize</c>（128）。
    /// </summary>
    private struct OversizeComponent
    {
        public Block64 B0, B1, B2, B3;
    }
#pragma warning restore CS0649

    /// <summary>
    /// 超过 128 字节上限的结构体组件在创建实体时被拒绝，避免交换操作的 stackalloc 栈溢出。
    /// </summary>
    [Fact]
    public void CreateEntity_WithComponentLargerThan128Bytes_ThrowsInvalidOperation()
    {
        using var world = new World();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            world.CreateEntity(default(OversizeComponent)));
        Assert.StartsWith("组件 OversizeComponent 大小为 256 字节", ex.Message, StringComparison.Ordinal);
    }
}
