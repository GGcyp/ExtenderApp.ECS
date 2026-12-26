using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 第二批修复回归测试：FixedDeltaTime 校验、等待异常下 FaultWorld 置位、Dispose 排空先于系统回调。
/// （回放不重复执行由 P1FixRegressionTests.A5_CommandWrittenDuringPlayback_SurvivesToNextRound 覆盖）
/// </summary>
public sealed class FixRound2Tests
{
    [Fact]
    public void FixedDeltaTime_ZeroOrNegative_ThrowsOnWorldConstruction()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new World(new WorldOptions { FixedDeltaTime = 0f }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new World(new WorldOptions { FixedDeltaTime = -0.1f }));
    }

    // FaultWorld 下，作业异常经「依赖等待」抛出时也必须让世界进入故障状态。

    private struct ThrowingJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => throw new InvalidOperationException("wait-job-boom");
    }

    /// <summary>
    /// 在消费者运行前提交会失败的作业。
    /// </summary>
    private struct SubmitJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        /// <summary>
        /// 提交用于验证故障传播的作业。
        /// </summary>
        /// <param name="updateContext">当前系统组的更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<ThrowingJob>();

        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct WaitBarrierSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }
        public void OnUpdate(ref SystemUpdateContext updateContext) { }
        public void OnStop() { }
        public void OnDestroy() { }
    }

    /// <summary>
    /// 已提交作业失败时，两种依赖均应交付各分片的异常并使世界进入故障状态。
    /// </summary>
    /// <param name="optional">是否按可选依赖注册消费者。</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FaultWorld_BarrierWaitException_SetsFaultedState(bool optional)
    {
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
            OnSystemException = SystemExceptionPolicy.FaultWorld,
        });

        world.AddDefaultFrameSystem<SubmitJobSystem>();
        var consumer = world.AddDefaultFrameSystem<WaitBarrierSystem>();
        if (optional)
            consumer.DependsOnIfSubmitted<ThrowingJob>();
        else
            consumer.DependsOn<ThrowingJob>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        // 两个原型各含一个分片，同一消息的失败也要分别交付。
        world.CreateEntity(new TestVelocity());
        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.NotSame(ex.InnerExceptions[0], ex.InnerExceptions[1]);
        Assert.All(ex.InnerExceptions, error =>
            Assert.Equal("wait-job-boom", Assert.IsType<InvalidOperationException>(error).Message));

        // 等待异常也应触发故障状态：后续更新被拒
        Assert.Throws<InvalidOperationException>(() => world.Update(1f / 60f));

        world.ResetAfterFault();
    }

    /// <summary>
    /// 保存世界销毁阶段的作业和系统回调顺序。
    /// </summary>
    private static class DisposeOrderState
    {
        /// <summary>
        /// 当前回调顺序号。
        /// </summary>
        public static int Sequence;

        /// <summary>
        /// 作业完成顺序号。
        /// </summary>
        public static int JobCompletedAt;

        /// <summary>
        /// 系统停止顺序号。
        /// </summary>
        public static int OnStopAt;

        /// <summary>
        /// 系统销毁顺序号。
        /// </summary>
        public static int OnDestroyAt;

        /// <summary>
        /// 允许在途作业继续执行的信号。
        /// </summary>
        public static ManualResetEventSlim? DisposeRequested;
    }

    /// <summary>
    /// 在销毁请求前保持未完成的并行作业。
    /// </summary>
    private struct SlowJob : IParallelSystem
    {
        /// <summary>
        /// 等待销毁请求信号后完成作业并记录顺序。
        /// </summary>
        /// <param name="queryResult">作业覆盖的实体查询结果。</param>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            if (!DisposeOrderState.DisposeRequested!.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("作业等待销毁请求超时。");

            Thread.Sleep(100);
            DisposeOrderState.JobCompletedAt = Interlocked.Increment(ref DisposeOrderState.Sequence);
        }
    }

    /// <summary>
    /// 在系统更新中请求销毁世界并记录停止和销毁回调顺序。
    /// </summary>
    private struct SelfDisposeSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        /// <summary>
        /// 确认存在未完成作业后立即请求销毁世界。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<SlowJob>();
            try
            {
                Assert.True(updateContext.CurrentWorld.PJManager.OutstandingJobs > 0,
                    "销毁请求前应有未完成的作业。");
            }
            finally
            {
                DisposeOrderState.DisposeRequested!.Set();
            }

            updateContext.CurrentWorld.Dispose();
        }

        /// <summary>
        /// 记录系统停止回调顺序。
        /// </summary>
        public void OnStop() => DisposeOrderState.OnStopAt = Interlocked.Increment(ref DisposeOrderState.Sequence);

        /// <summary>
        /// 记录系统销毁回调顺序。
        /// </summary>
        public void OnDestroy() => DisposeOrderState.OnDestroyAt = Interlocked.Increment(ref DisposeOrderState.Sequence);
    }

    /// <summary>
    /// 验证更新中的在途作业完成早于世界销毁时的系统生命周期回调。
    /// </summary>
    [Fact]
    public void Dispose_DrainsJobsBeforeSystemCallbacks()
    {
        using var disposeRequested = new ManualResetEventSlim(false);
        DisposeOrderState.DisposeRequested = disposeRequested;
        DisposeOrderState.Sequence = 0;
        DisposeOrderState.JobCompletedAt = 0;
        DisposeOrderState.OnStopAt = 0;
        DisposeOrderState.OnDestroyAt = 0;

        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
        });

        world.AddDefaultFrameSystem<SelfDisposeSystem>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        world.Update(1f / 60f); // 系统内在途作业下销毁世界

        Assert.True(world.IsDisposed);
        Assert.Equal(1, DisposeOrderState.JobCompletedAt);
        Assert.Equal(2, DisposeOrderState.OnStopAt);
        Assert.Equal(3, DisposeOrderState.OnDestroyAt);
    }
}
