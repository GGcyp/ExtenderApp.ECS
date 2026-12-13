using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 已销毁实体上调用组件 API 时的稳定失败语义（钉死当前实现，便于回归）。
/// 解析 Archetype 失败时由 <c>EntityComponentOperation.TryGetArchetype</c> 抛出，文案为「无法获取实体组件原型」。
/// </summary>
public sealed class WorldEntityInvalidOperationTests
{
    [Fact]
    public void GetComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        var ex = Assert.Throws<InvalidOperationException>(() => world.GetComponent<TestPosition>(e));
        Assert.StartsWith("无法获取实体组件原型", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            world.SetComponent(e, new TestPosition { X = 1, Y = 1 }));
        Assert.StartsWith("无法获取实体组件原型", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddComponent_AfterDestroy_ThrowsInvalidOperation()
    {
        using var world = new World();
        var e = world.CreateEntity(new TestPosition());
        world.DestroyEntity(e);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            world.AddComponent(e, new TestVelocity()));
        Assert.StartsWith("无法获取实体组件原型", ex.Message, StringComparison.Ordinal);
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
