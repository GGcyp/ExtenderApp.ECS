using System.Diagnostics;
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

    // FaultWorld 下，作业异常经「屏障等待」抛出时也必须让世界进入故障状态。
    private struct WaitBarrier { }

    private struct ThrowingJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => throw new InvalidOperationException("wait-job-boom");
    }

    private struct SubmitJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<ThrowingJob, WaitBarrier>();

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

    [Fact]
    public void FaultWorld_BarrierWaitException_SetsFaultedState()
    {
        using var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.Pipelined,
            OnSystemException = SystemExceptionPolicy.FaultWorld,
        });

        world.AddDefaultFrameSystem<SubmitJobSystem>();
        world.AddDefaultFrameSystem<WaitBarrierSystem, WaitBarrier>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        // 作业异常在等待系统的屏障等待处抛出
        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        Assert.Contains("wait-job-boom", string.Join(" | ", ex.Flatten().InnerExceptions.Select(e => e.Message)));

        // 等待异常也应触发故障状态：后续更新被拒
        Assert.Throws<InvalidOperationException>(() => world.Update(1f / 60f));

        world.ResetAfterFault();
    }

    // Dispose 顺序：在途作业先排空，OnStop/OnDestroy 后于作业完成执行。
    private static class DisposeOrderState
    {
        public static long JobCompletedAt;
        public static long OnStopAt;
        public static long OnDestroyAt;
    }

    private struct SlowJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
        {
            Thread.Sleep(100);
            DisposeOrderState.JobCompletedAt = Stopwatch.GetTimestamp();
        }
    }

    private struct SelfDisposeSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            updateContext.AddParallelSystem<SlowJob>(); // 作业在途
            updateContext.CurrentWorld.Dispose();       // 在途作业下销毁：应先排空再停系统
        }

        public void OnStop() { DisposeOrderState.OnStopAt = Stopwatch.GetTimestamp(); }
        public void OnDestroy() { DisposeOrderState.OnDestroyAt = Stopwatch.GetTimestamp(); }
    }

    [Fact]
    public void Dispose_DrainsJobsBeforeSystemCallbacks()
    {
        DisposeOrderState.JobCompletedAt = 0;
        DisposeOrderState.OnStopAt = 0;
        DisposeOrderState.OnDestroyAt = 0;

        var world = new World(new WorldOptions
        {
            ParallelScheduling = WorldParallelSchedulingMode.Pipelined,
        });

        world.AddDefaultFrameSystem<SelfDisposeSystem>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        world.Update(1f / 60f); // 系统内在途作业下销毁世界

        Assert.True(DisposeOrderState.JobCompletedAt > 0, "作业应已完成。");
        Assert.True(DisposeOrderState.JobCompletedAt <= DisposeOrderState.OnStopAt,
            "OnStop 必须发生在作业完成之后。");
        Assert.True(DisposeOrderState.OnStopAt <= DisposeOrderState.OnDestroyAt,
            "OnDestroy 必须发生在 OnStop 之后。");
    }
}
