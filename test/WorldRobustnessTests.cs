using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 更新循环重入防护与系统异常聚合策略回归。
/// </summary>
public sealed class WorldRobustnessTests
{
    /// <summary>
    /// OnUpdate 内重入 World 更新循环的系统。
    /// </summary>
    private struct ReentrantSystem : ISystem
    {
        public static World? Target;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Target!.Update(1f / 60f);
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// OnUpdate 抛异常的系统。
    /// </summary>
    private struct ThrowingSystem : ISystem
    {
        public static bool Threw;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Threw = true;
            throw new InvalidOperationException("boom");
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    /// <summary>
    /// 位于抛异常系统之后的系统，验证异常不中断后续系统。
    /// </summary>
    private struct TrailingSystem : ISystem
    {
        public static int Runs;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
        }

        public void OnStop()
        {
        }

        public void OnDestroy()
        {
        }
    }

    [Fact]
    public void Update_ReentrantCall_ThrowsAndResetsGuard()
    {
        ReentrantSystem.Target = null;
        using var world = new World();
        ReentrantSystem.Target = world;
        world.AddDefaultFrameSystem<ReentrantSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        Assert.Contains(ex.InnerExceptions, e => e is InvalidOperationException);
        ReentrantSystem.Target = null;
    }

    [Fact]
    public void Update_SystemThrows_TrailingSystemsStillRun_ThenAggregateThrown()
    {
        ThrowingSystem.Threw = false;
        TrailingSystem.Runs = 0;
        using var world = new World();
        world.AddDefaultFrameSystem<ThrowingSystem>();
        world.AddDefaultFrameSystem<TrailingSystem>();
        world.InitializeSystems();
        world.StartSystems();

        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        Assert.True(ThrowingSystem.Threw);
        Assert.Equal(1, TrailingSystem.Runs);
        Assert.Contains(ex.InnerExceptions, e => e is InvalidOperationException { Message: "boom" });
    }
}
