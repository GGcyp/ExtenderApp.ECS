using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 覆盖世界中世界组件的注册、读取与移除。
/// </summary>
public sealed class WorldComponentTests
{
    [Fact]
    public void SetWorldComponent_TryGet_RoundTrip()
    {
        using var world = new World();
        world.SetWorldComponent(new TestSharedConfig { Seed = 42 });

        Assert.True(world.TryGetWorldComponent<TestSharedConfig>(out var cfg));
        Assert.Equal(42, cfg.Seed);
    }

    [Fact]
    public void GetWorldComponent_WhenMissing_ThrowsKeyNotFound()
    {
        using var world = new World();
        Assert.Throws<KeyNotFoundException>(() => world.GetWorldComponent<TestSharedConfig>());
    }

    [Fact]
    public void TryAddWorldComponent_WhenExists_UpdatesValue()
    {
        using var world = new World();
        Assert.True(world.TryAddWorldComponent(new TestSharedConfig { Seed = 1 }));
        // 已存在时语义为覆盖写入（与内部 TrySet 一致），返回 true。
        Assert.True(world.TryAddWorldComponent(new TestSharedConfig { Seed = 2 }));
        Assert.Equal(2, world.GetWorldComponent<TestSharedConfig>().Seed);
    }

    [Fact]
    public void RemoveWorldComponent_WhenPresent_ReturnsTrue()
    {
        using var world = new World();
        world.SetWorldComponent(new TestSharedConfig { Seed = 7 });
        Assert.True(world.RemoveWorldComponent<TestSharedConfig>());
        Assert.False(world.HasWorldComponent<TestSharedConfig>());
    }
}
