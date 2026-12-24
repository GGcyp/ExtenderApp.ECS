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
        /// <summary>
        /// 待重入的世界，为空时不执行重入。
        /// </summary>
        public static World? Target;

        /// <summary>
        /// 系统实际进入更新的次数。
        /// </summary>
        public static int Runs;

        public void OnCreate(ref SystemCreateContext createContext)
        {
        }

        public void OnStart()
        {
        }

        /// <summary>
        /// 记录更新次数，并在设置目标时尝试重入世界更新。
        /// </summary>
        /// <param name="updateContext">当前系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            Runs++;
            Target?.Update(1f / 60f);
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

    /// <summary>
    /// 验证重入被拒绝后，下一次非重入更新能够正常运行。
    /// </summary>
    [Fact]
    public void Update_ReentrantCall_ThrowsAndResetsGuard()
    {
        using var world = new World();
        ReentrantSystem.Runs = 0;
        ReentrantSystem.Target = world;
        try
        {
            world.AddDefaultFrameSystem<ReentrantSystem>();
            world.InitializeSystems();
            world.StartSystems();

            var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
            Assert.Contains(ex.InnerExceptions, e => e is InvalidOperationException && e.Message.Contains("重入"));
            Assert.Equal(1, ReentrantSystem.Runs);

            ReentrantSystem.Target = null;
            world.Update(1f / 60f);
            Assert.Equal(2, ReentrantSystem.Runs);
        }
        finally
        {
            ReentrantSystem.Target = null;
            ReentrantSystem.Runs = 0;
        }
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
