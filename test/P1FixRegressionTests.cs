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
    /// <summary>
    /// 启用显式依赖调度的世界选项。
    /// </summary>
    private static readonly WorldOptions DependencyScheduledOptions = new()
    {
        ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled,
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

    /// <summary>
    /// 组末应交付一次作业内嵌套调用产生的状态异常。
    /// </summary>
    [Fact]
    public void A1_NestedSubmissionFromJob_ThrowsOnUpdate()
    {
        using var world = new World(DependencyScheduledOptions);
        world.AddDefaultFrameSystem<SubmitNestedJobSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.CreateEntity(new TestPosition());

        // 作业内提交被拒绝：worker 上抛出并记录，组尾聚合为 AggregateException 重抛。
        var ex = Assert.Throws<AggregateException>(() => world.Update(1f / 60f));
        var error = Assert.IsType<InvalidOperationException>(Assert.Single(ex.InnerExceptions));
        Assert.Contains("禁止在作业内嵌套调用", error.Message);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 验证双列版本快照返回新实体的正确组件数据，不发生列错位。
    /// </summary>
    [Fact]
    public void A2_SkipUnchanged_TwoColumns_RowsStayAligned()
    {
        using var world = new World();

        for (int i = 0; i < 16; i++)
            world.CreateEntity(new TestPosition { X = i, Y = 0 }, new TestVelocity { Dx = 100 + i, Dy = 0 });

        world.CreateEntity(new TestHealth { Value = 1 }); // 无关结构变更：抬高版本快照

        var query = world.Query<TestPosition, TestVelocity>().SkipUnchanged();

        var first = world.CreateEntity(new TestPosition { X = 30, Y = 0 }, new TestVelocity { Dx = -300, Dy = 0 });
        var second = world.CreateEntity(new TestPosition { X = 40, Y = 0 }, new TestVelocity { Dx = -400, Dy = 0 });

        var found = new List<(Entity Entity, float X, float Dx)>();
        foreach (var row in query)
        {
            row.Deconstruct(out RefRW<TestPosition> pos, out RefRW<TestVelocity> vel, out Entity entity);
            found.Add((entity, pos.Value.X, vel.Value.Dx));
        }

        Assert.Equal(2, found.Count);
        Assert.Contains((first, 30f, -300f), found);
        Assert.Contains((second, 40f, -400f), found);
    }

    /// <summary>
    /// 通过修改组件数据验证共享工作线程实际执行了作业。
    /// </summary>
    private struct WorkerProbeJob : IParallelSystem
    {
        /// <summary>
        /// 为作业覆盖的实体位置增加固定值。
        /// </summary>
        /// <param name="queryResult">作业覆盖的实体查询结果。</param>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext)
            => queryResult.ForEach<TestPosition>((ref TestPosition position) => position.X += 1);
    }

    /// <summary>
    /// 在更新时提交共享工作线程验证作业。
    /// </summary>
    private struct SubmitWorkerProbeSystem : ISystem
    {
        /// <summary>
        /// 创建系统。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) { }

        /// <summary>
        /// 启动系统。
        /// </summary>
        public void OnStart() { }

        /// <summary>
        /// 提交验证作业。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.AddParallelSystem<WorkerProbeJob>();

        /// <summary>
        /// 停止系统。
        /// </summary>
        public void OnStop() { }

        /// <summary>
        /// 销毁系统。
        /// </summary>
        public void OnDestroy() { }
    }

    /// <summary>
    /// 验证已完成作业的世界释放后，共享工作线程数量不变并仍能执行后续作业。
    /// </summary>
    [Fact]
    public void A3_DisposeAfterJobsCompleted_KeepsSharedWorkersIntact()
    {
        using var world = new World(DependencyScheduledOptions);
        world.AddDefaultFrameSystem<SubmitWorkerProbeSystem>();
        world.InitializeSystems();
        world.StartSystems();
        var first = world.CreateEntity(new TestPosition { X = 1 });

        // 系统组结束前排空作业，更新返回后不再有在途作业。
        world.Update(1f / 60f);
        Assert.Equal(2f, world.GetComponent<TestPosition>(first).X);
        Assert.Equal(0, world.PJManager.OutstandingJobs);
        int workersBefore = GlobalWorkerPool.WorkerCount;

        world.Dispose();

        Assert.Equal(workersBefore, GlobalWorkerPool.WorkerCount);

        // 在途销毁顺序由 FixRound2Tests 覆盖，这里验证下一世界仍可执行作业。
        using var world2 = new World(DependencyScheduledOptions);
        world2.AddDefaultFrameSystem<SubmitWorkerProbeSystem>();
        world2.InitializeSystems();
        world2.StartSystems();
        var second = world2.CreateEntity(new TestPosition { X = 5 });

        world2.Update(1f / 60f);
        Assert.Equal(6f, world2.GetComponent<TestPosition>(second).X);
        Assert.Equal(0, world2.PJManager.OutstandingJobs);
        Assert.Equal(workersBefore, GlobalWorkerPool.WorkerCount);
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

    /// <summary>
    /// 验证同组的系统异常和异步作业异常均交付给调用方。
    /// </summary>
    [Fact]
    public void A4_SystemAndJobExceptions_BothAggregated()
    {
        using var world = new World(DependencyScheduledOptions);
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

    /// <summary>
    /// 验证回放期间写入的命令在下一轮完整执行且不重复回放。
    /// </summary>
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
        Assert.False(world.IsAlive(entity));

        // 下一轮回放：监听器写入的命令及组件数据完整执行
        world.PlaybackRecordedCommands();
        Assert.Equal(1, world.GetEntityCount());
        var rows = world.Query<TestPosition>().GetEnumerator();
        Assert.True(rows.MoveNext());
        rows.Current.Deconstruct(out RefRW<TestPosition> position, out Entity spawned);
        Assert.Equal(99f, position.Value.X);
        Assert.False(rows.MoveNext());

        // 再一轮：旧命令不再执行，已创建实体及数据不变
        world.PlaybackRecordedCommands();
        Assert.Equal(1, world.GetEntityCount());
        Assert.False(world.IsAlive(entity));
        Assert.True(world.IsAlive(spawned));
        Assert.Equal(99f, world.GetComponent<TestPosition>(spawned).X);
    }

    /// <summary>
    /// 保存更新期间各生命周期重入操作的异常。
    /// </summary>
    private static class A6State
    {
        public static Exception? RegistrationException;
        public static Exception? StopException;

        /// <summary>
        /// 销毁系统操作触发的异常。
        /// </summary>
        public static Exception? DestroyException;
    }

    /// <summary>
    /// 验证系统更新中的生命周期重入保护。
    /// </summary>
    private struct ReentrantGuardSystem : ISystem
    {
        public void OnCreate(ref SystemCreateContext createContext) { }
        public void OnStart() { }

        /// <summary>
        /// 尝试更新期间禁止的注册、停止及销毁系统操作并记录异常。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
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

            try
            {
                world.DestroySystems();
            }
            catch (Exception ex)
            {
                A6State.DestroyException = ex;
            }
        }

        public void OnStop() { }
        public void OnDestroy() { }
    }

    /// <summary>
    /// 验证更新期间注册、停止和销毁系统均被拒绝。
    /// </summary>
    [Fact]
    public void A6_UpdateInProgress_RegistrationStopAndDestroy_Throw()
    {
        A6State.RegistrationException = null;
        A6State.StopException = null;
        A6State.DestroyException = null;

        using var world = new World();
        world.AddDefaultFrameSystem<ReentrantGuardSystem>();
        world.InitializeSystems();
        world.StartSystems();

        world.Update(1f / 60f);

        Assert.IsType<InvalidOperationException>(A6State.RegistrationException);
        Assert.IsType<InvalidOperationException>(A6State.StopException);
        Assert.IsType<InvalidOperationException>(A6State.DestroyException);

        world.StopSystems();
        world.DestroySystems();
    }

    /// <summary>
    /// 保存系统启动失败重试期间的调用次数。
    /// </summary>
    private static class OnStartState
    {
        public static int OnStartCalls;
        public static int OnUpdateCalls;
        public static bool FailFirst;

        /// <summary>
        /// 在失败系统之前成功启动的系统的启动次数。
        /// </summary>
        public static int SuccessfulStartCalls;
    }

    /// <summary>
    /// 在首次启动时即成功的系统。
    /// </summary>
    private struct SuccessfulStartSystem : ISystem
    {
        /// <summary>
        /// 创建系统。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) { }

        /// <summary>
        /// 记录成功启动次数。
        /// </summary>
        public void OnStart() => OnStartState.SuccessfulStartCalls++;

        /// <summary>
        /// 更新系统。
        /// </summary>
        /// <param name="updateContext">系统更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext) { }

        /// <summary>
        /// 停止系统。
        /// </summary>
        public void OnStop() { }

        /// <summary>
        /// 销毁系统。
        /// </summary>
        public void OnDestroy() { }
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

    /// <summary>
    /// 验证系统启动中途失败后，只重试未成功启动的系统。
    /// </summary>
    [Fact]
    public void A6_OnStartFailure_RetryDoesNotRestartAlreadyStarted()
    {
        OnStartState.OnStartCalls = 0;
        OnStartState.OnUpdateCalls = 0;
        OnStartState.SuccessfulStartCalls = 0;
        OnStartState.FailFirst = true;

        using var world = new World();
        world.AddDefaultFrameSystem<SuccessfulStartSystem>();
        world.AddDefaultFrameSystem<FlakyStartSystem>();
        world.InitializeSystems();

        Assert.Throws<InvalidOperationException>(() => world.StartSystems());
        Assert.Equal(1, OnStartState.OnStartCalls);
        Assert.Equal(1, OnStartState.SuccessfulStartCalls);

        world.StartSystems();

        Assert.Equal(2, OnStartState.OnStartCalls);
        Assert.Equal(1, OnStartState.SuccessfulStartCalls);

        world.Update(1f / 60f);
        Assert.True(OnStartState.OnUpdateCalls > 0);

        world.StopSystems();
        world.DestroySystems();
    }
}
