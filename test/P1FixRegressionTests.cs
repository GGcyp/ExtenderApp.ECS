using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using ExtenderApp.ECS.Systems.Parallels;
using Xunit;

namespace ECSTest;

/// <summary>
/// P1 正确性修复回归测试：嵌套提交防护、SkipUnchanged 行对齐、Dispose 在途作业安全、
/// 异常聚合、回放期写入不丢失、更新期间生命周期防护、OnStart 失败重试。
/// </summary>
public sealed class P1FixRegressionTests
{
    private static readonly WorldOptions ManualBarriersOptions = new()
    {
        ParallelScheduling = WorldParallelSchedulingMode.ManualBarriers,
    };

    // A1：并行作业内嵌套提交必须在 worker 上被拒绝。
    private struct NestedJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<NestedJob>();
    }

    private struct SubmitNestedJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<NestedJob>();

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void A1_NestedSubmissionFromJob_ThrowsOnUpdate()
    {
        using var world = new World(ManualBarriersOptions);
        world.AddDefaultFrameSystem<SubmitNestedJobSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.CreateEntity(new TestPosition());

        // 作业内提交被拒绝：worker 上抛出并记录，组尾聚合为 AggregateException 重抛。
        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        string all = string.Join(" | ", ex.Flatten().InnerExceptions.Select(e => e.Message));
        Assert.Contains("嵌套提交", all);

        world.StopSystems();
        world.DestroySystems();
    }

    // A2：双列 SkipUnchanged——快照后新段的行必须成对产出，不发生列错位。
    [Fact]
    public void A2_SkipUnchanged_TwoColumns_RowsStayAligned()
    {
        using var world = new World();

        for (int i = 0; i < 16; i++)
            world.CreateEntity(new TestPosition { X = i, Y = 0 }, new TestVelocity { Dx = i, Dy = 0 });

        world.CreateEntity(new TestHealth { Value = 1 }); // 无关结构变更：抬高版本快照

        var query = world.Query<TestPosition, TestVelocity>().SkipUnchanged();

        world.CreateEntity(new TestPosition { X = 3, Y = 0 }, new TestVelocity { Dx = 3, Dy = 0 });
        world.CreateEntity(new TestPosition { X = 4, Y = 0 }, new TestVelocity { Dx = 4, Dy = 0 });

        var found = new List<(float X, float Dx)>();
        foreach (var row in query)
        {
            row.Deconstruct(out RefRW<TestPosition> pos, out RefRW<TestVelocity> vel);
            found.Add((pos.Value.X, vel.Value.Dx));
        }

        Assert.Equal(2, found.Count);
        Assert.Contains((3f, 3f), found);
        Assert.Contains((4f, 4f), found);
    }

    // A3：Dispose 时存在在途作业：排空后释放，共享池 worker 数量不变（不可再生资源不受损）。
    private struct SlowJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => Thread.Sleep(200);
    }

    private struct SubmitSlowJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<SlowJob>();

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void A3_DisposeWithInFlightJobs_KeepsSharedWorkersIntact()
    {
        int workersBefore = GlobalWorkerPool.WorkerCount;

        var world = new World(ManualBarriersOptions);
        world.AddDefaultFrameSystem<SubmitSlowJobSystem>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        world.Update(1f / 60f); // 提交慢作业后立即返回（ManualBarriers）

        // 作业仍在途时销毁：Dispose 先排空，不应抛异常，共享池 worker 不减少。
        world.Dispose();

        Assert.Equal(workersBefore, GlobalWorkerPool.WorkerCount);

        // 后续 World 仍能正常执行并行作业。
        using var world2 = new World();
        world2.CreateEntity(new TestPosition());
        Assert.True(world2.GetEntityCount() == 1);
    }

    // A4：系统异常与作业异常同时存在时，二者都必须出现在最终聚合异常中。
    private static class A4State
    {
        public static int ThrowingSystemRuns;
    }

    private struct ThrowingSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            A4State.ThrowingSystemRuns++;
            throw new InvalidOperationException("system-boom");
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    private struct ThrowingJob : IParallelSystem
    {
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => throw new InvalidOperationException("job-boom");
    }

    private struct SubmitThrowingJobSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<ThrowingJob>();

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void A4_SystemAndJobExceptions_BothAggregated()
    {
        using var world = new World(ManualBarriersOptions);
        world.AddDefaultFrameSystem<SubmitThrowingJobSystem>();
        world.AddDefaultFrameSystem<ThrowingSystem>();
        world.InitializeSystems();
        world.StartSystems();
        world.CreateEntity(new TestPosition());

        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));

        string all = string.Join(" | ", ex.Flatten().InnerExceptions.Select(e => e.Message));
        Assert.Contains("system-boom", all);
        Assert.Contains("job-boom", all);

        world.StopSystems();
        world.DestroySystems();
    }

    // A5：回放期间（销毁监听器回调）写入的命令不丢失，顺延下一轮回放。
    private sealed class SpawnOnDestroyListener : IEntityDestroyListener<TestPosition>
    {
        private readonly World _world;

        public SpawnOnDestroyListener(World world) => _world = world;

        public void OnEntityDestroyed(TestPosition component)
        {
            var virtualEntity = _world.CommandBuffer.CreateEntity();
            _world.CommandBuffer.AddComponent(virtualEntity, new TestPosition { X = 99, Y = 0 });
        }
    }

    [Fact]
    public void A5_CommandWrittenDuringPlayback_SurvivesToNextRound()
    {
        using var world = new World();
        world.RegisterDestroyListener<TestPosition, SpawnOnDestroyListener>(new SpawnOnDestroyListener(world));

        var entity = world.CreateEntity(new TestPosition { X = 1, Y = 0 });
        world.CommandBuffer.DestroyEntity(entity);

        // 本轮回放：销毁 + 监听器写入新命令（被冻结保护）
        world.PlaybackRecordedCommands();
        Assert.Equal(0, world.GetEntityCount());

        // 下一轮回放：监听器写入的命令执行
        world.PlaybackRecordedCommands();
        Assert.Equal(1, world.GetEntityCount());

        // 再一轮：已回放的旧段不得重复执行（否则会再次创建实体）
        world.PlaybackRecordedCommands();
        Assert.Equal(1, world.GetEntityCount());
    }

    // A6：更新期间禁止注册系统与 Stop/DestroySystems。
    private static class A6State
    {
        public static Exception? RegistrationException;
        public static Exception? StopException;
    }

    private struct ReentrantGuardSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        public void OnUpdate(ref SystemUpdateContext updateContext)
        {
            var world = updateContext.CurrentWorld;
            try
            {
                world.AddDefaultFrameSystem<ThrowingSystem>();
            }
            catch (Exception ex)
            {
                A6State.RegistrationException = ex;
            }

            try
            {
                world.StopSystems();
            }
            catch (Exception ex)
            {
                A6State.StopException = ex;
            }
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void A6_UpdateInProgress_RegistrationAndStop_Throw()
    {
        A6State.RegistrationException = null;
        A6State.StopException = null;

        using var world = new World();
        world.AddDefaultFrameSystem<ReentrantGuardSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.IsType<InvalidOperationException>(A6State.RegistrationException);
        Assert.IsType<InvalidOperationException>(A6State.StopException);

        world.StopSystems();
        world.DestroySystems();
    }

    // A6：OnStart 中途抛异常后重试，已启动的系统不重复 OnStart。
    private static class OnStartState
    {
        public static int OnStartCalls;
        public static int OnUpdateCalls;
        public static bool FailFirst;
    }

    private struct FlakyStartSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }

        public void OnStart()
        {
            OnStartState.OnStartCalls++;
            if (OnStartState.FailFirst)
            {
                OnStartState.FailFirst = false;
                throw new InvalidOperationException("start-boom");
            }
        }

        public void OnUpdate(ref SystemUpdateContext updateContext) => OnStartState.OnUpdateCalls++;
        public void OnStop() { }
        public void OnDestroy() { }
    }

    [Fact]
    public void A6_OnStartFailure_RetryDoesNotRestartAlreadyStarted()
    {
        OnStartState.OnStartCalls = 0;
        OnStartState.OnUpdateCalls = 0;
        OnStartState.FailFirst = true;

        using var world = new World();
        world.AddDefaultFrameSystem<FlakyStartSystem>();
        world.InitializeSystems();

        Assert.Throws<InvalidOperationException>(() => world.StartSystems());
        Assert.Equal(1, OnStartState.OnStartCalls);

        world.StartSystems(); // 重试：失败的系统再次 OnStart，且只调用一次

        Assert.Equal(2, OnStartState.OnStartCalls);

        world.Update(1f / 60f);
        Assert.True(OnStartState.OnUpdateCalls > 0);

        world.StopSystems();
        world.DestroySystems();
    }
}
