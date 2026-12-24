using ECSTest.Components;
using ExtenderApp.ECS;
using Xunit;

namespace ECSTest;

/// <summary>
/// 覆盖世界中世界组件的注册、读取与移除。
/// </summary>
public sealed class WorldComponentTests
{
    /// <summary>
    /// 验证设置世界组件后可读回对应值。
    /// </summary>
    [Fact]
    public void SetWorldComponent_TryGet_RoundTrip()
    {
        using var world = new World();
        world.SetWorldComponent(new TestSharedConfig { Seed = 42 });

        Assert.True(world.TryGetWorldComponent<TestSharedConfig>(out var cfg));
        Assert.Equal(42, cfg.Seed);
    }

    /// <summary>
    /// 验证不存在的世界组件无法直接读取。
    /// </summary>
    [Fact]
    public void GetWorldComponent_WhenMissing_ThrowsKeyNotFound()
    {
        using var world = new World();
        Assert.False(world.HasWorldComponent<TestSharedConfig>());
        Assert.False(world.TryGetWorldComponent<TestSharedConfig>(out var missing));
        Assert.Equal(default(TestSharedConfig), missing);
        Assert.Throws<KeyNotFoundException>(() => world.GetWorldComponent<TestSharedConfig>());
    }

    /// <summary>
    /// 验证重复添加世界组件时覆盖已有值。
    /// </summary>
    [Fact]
    public void AddWorldComponent_WhenExists_UpdatesValue()
    {
        using var world = new World();
        world.AddWorldComponent(new TestSharedConfig { Seed = 1 });
        world.AddWorldComponent(new TestSharedConfig { Seed = 2 });
        Assert.Equal(2, world.GetWorldComponent<TestSharedConfig>().Seed);
    }

    /// <summary>
    /// 验证移除世界组件后查询和重复移除均反映组件不存在。
    /// </summary>
    [Fact]
    public void RemoveWorldComponent_WhenPresent_ReturnsTrue()
    {
        using var world = new World();
        world.SetWorldComponent(new TestSharedConfig { Seed = 7 });
        Assert.True(world.RemoveWorldComponent<TestSharedConfig>());
        Assert.False(world.HasWorldComponent<TestSharedConfig>());
        Assert.False(world.TryGetWorldComponent<TestSharedConfig>(out var removed));
        Assert.Equal(default(TestSharedConfig), removed);
        Assert.False(world.RemoveWorldComponent<TestSharedConfig>());
    }

    /// <summary>
    /// 验证只允许更新已存在的世界组件，并且缺失更新不产生组件。
    /// </summary>
    [Fact]
    public void UpdateWorldComponent_WhenMissing_DoesNotCreate()
    {
        using var world = new World();
        Assert.False(world.TryUpdateWorldComponent(new TestSharedConfig { Seed = 1 }));
        Assert.Throws<KeyNotFoundException>(() => world.UpdateWorldComponent(new TestSharedConfig { Seed = 1 }));
        Assert.False(world.HasWorldComponent<TestSharedConfig>());

        world.SetWorldComponent(new TestSharedConfig { Seed = 2 });
        Assert.True(world.TryUpdateWorldComponent(new TestSharedConfig { Seed = 3 }));
        Assert.Equal(3, world.GetWorldComponent<TestSharedConfig>().Seed);
        world.UpdateWorldComponent(new TestSharedConfig { Seed = 4 });
        Assert.Equal(4, world.GetWorldComponent<TestSharedConfig>().Seed);
    }

    /// <summary>
    /// 验证不同世界中的同类型组件相互独立。
    /// </summary>
    [Fact]
    public void WorldComponents_AreIsolatedBetweenWorlds()
    {
        using var first = new World();
        using var second = new World();
        first.SetWorldComponent(new TestSharedConfig { Seed = 1 });
        Assert.False(second.HasWorldComponent<TestSharedConfig>());

        second.SetWorldComponent(new TestSharedConfig { Seed = 2 });
        Assert.Equal(1, first.GetWorldComponent<TestSharedConfig>().Seed);
        Assert.True(first.RemoveWorldComponent<TestSharedConfig>());
        Assert.False(first.HasWorldComponent<TestSharedConfig>());
        Assert.Equal(2, second.GetWorldComponent<TestSharedConfig>().Seed);
    }
}
