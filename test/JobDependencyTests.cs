using ECSTest.Components;
using ExtenderApp.ECS;
using ExtenderApp.ECS.Abstract;
using ExtenderApp.ECS.Queries;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 在真实系统组更新中验证作业依赖和异常交付。
/// </summary>
public sealed class JobDependencyTests
{
    #region 依赖与有效期

    /// <summary>
    /// 禁用工作线程时允许空提交，拒绝有匹配实体的作业且不登记失败的提交。
    /// </summary>
    [Fact]
    public void DisabledWorkersRejectOnlyNonemptySubmissions()
    {
        using var world = new World(WorldOptions.Lightweight);
        world.SetWorldComponent<Action<SystemUpdateContext>>(context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.AddParallelSystem<Probe>());
            Assert.Throws<InvalidOperationException>(() => context.GetDependency<Probe>());
            var empty = context.AddParallelSystem<Probe>(context.QueryBuilder().WithAll<TestTag>());
            Assert.True(empty.IsCompletedSuccessfully);
        });
        world.CreateEntity(new TestPosition());
        world.AddDefaultFrameSystem<Driver>();
        world.InitializeSystems();
        world.StartSystems();
        world.Update(1f / 60f);
    }

    /// <summary>
    /// 同类型的第二次提交可独立完成，类型依赖仍需交付首次提交的失败。
    /// </summary>
    [Fact]
    public void TypeDependencyIncludesEarlierFailure()
    {
        Run(context =>
        {
            var failure = new InvalidOperationException("首次提交失败");
            var first = context.AddParallelSystem(new Probe(() => throw failure));
            var second = context.AddParallelSystem(new Probe(() => { }));
            context.Complete(second);
            Assert.True(second.IsCompletedSuccessfully);
            var snapshot = context.GetDependency<Probe>();
            var error = Assert.Throws<AggregateException>(() => context.Complete(snapshot));
            Assert.Same(failure, Assert.Single(error.InnerExceptions));
            Assert.True(first.IsCompleted);
            Assert.False(first.IsCompletedSuccessfully);
        });
    }

    /// <summary>
    /// 空查询在无前置时立即成功，按类型取得的依赖也必须包含仍在等待的空批次。
    /// </summary>
    [Fact]
    public void EmptyBatchRemainsVisibleByType()
    {
        using var gate = new ManualResetEventSlim();
        Run(context =>
        {
            var filter = context.QueryBuilder().WithAll<TestTag>();
            Assert.True(context.AddParallelSystem<Probe>(filter).IsCompletedSuccessfully);
            Assert.True(context.GetDependency<Probe>().IsCompletedSuccessfully);
            try
            {
                var parent = context.AddParallelSystem(new Probe(() => Assert.True(gate.Wait(5000))));
                var empty = context.AddParallelSystem<Probe>(filter, parent);
                var snapshot = context.GetDependency<Probe>();
                Assert.False(empty.IsCompleted);
                Assert.False(snapshot.IsCompleted);
                gate.Set();
                context.Complete(snapshot);
                Assert.True(empty.IsCompletedSuccessfully);
            }
            finally
            {
                gate.Set();
            }
        });
    }

    /// <summary>
    /// 在更新回调内释放世界，组末仍应交付原始失败，释放后句柄不可查询。
    /// </summary>
    [Fact]
    public void DisposeDuringUpdatePreservesOriginalFailure()
    {
        JobHandle handle = default;
        var failure = new InvalidOperationException("释放前作业失败");
        var error = Assert.Throws<AggregateException>(() => Run(context =>
        {
            handle = context.AddParallelSystem(new Probe(() => throw failure));
            context.CurrentWorld.Dispose();
        }));
        Assert.Same(failure, Assert.Single(error.Flatten().InnerExceptions));
        Assert.Throws<ObjectDisposedException>(() => handle.IsCompleted);
    }

    /// <summary>
    /// 同一前置激活两个独立分支，空查询和重复依赖均须保留完成条件。
    /// </summary>
    [Fact]
    public void ForkAndJoinThroughEmptyBatch()
    {
        using var gate = new ManualResetEventSlim();
        int left = 0, right = 0, joined = 0;
        Run(context =>
        {
            try
            {
                var root = context.AddParallelSystem(new Probe(() =>
                    Assert.True(gate.Wait(5000))));
                var empty = context.AddParallelSystem<Probe>(context.QueryBuilder().WithAll<TestTag>(), root);
                var a = context.AddParallelSystem(new Probe(() => Interlocked.Increment(ref left)), empty);
                var b = context.AddParallelSystem(new Probe(() => Interlocked.Increment(ref right)), root);
                var both = context.CombineDependencies(a, b, a);
                var end = context.AddParallelSystem(new Probe(() =>
                {
                    Assert.Equal(1, left);
                    Assert.Equal(1, right);
                    Interlocked.Increment(ref joined);
                }), both, b);
                Assert.False(empty.IsCompleted);
                Assert.False(both.IsCompleted);
                Assert.False(end.IsCompleted);
                gate.Set();
                context.Complete(end);
                Assert.True(end.IsCompletedSuccessfully);
                Assert.Equal(1, joined);
            }
            finally
            {
                gate.Set();
            }
        });
    }

    /// <summary>
    /// 类型快照只包含此前的同类型批次，后续失败不能污染早期结果。
    /// </summary>
    [Fact]
    public void SnapshotAndHandleLifetime()
    {
        JobHandle previous = default;
        Run(context =>
        {
            Assert.Throws<InvalidOperationException>(() => context.GetDependency<Probe>());
            Assert.True(context.CombineDependencies().IsCompletedSuccessfully);
            previous = context.AddParallelSystem(new Probe(() => { }));
            var snapshot = context.GetDependency<Probe>();
            Assert.Throws<ArgumentException>(() => context.CombineDependencies(previous, default(JobHandle)));
            var failure = new InvalidOperationException("后续批次");
            var later = context.AddParallelSystem(new Probe(() => throw failure));
            context.Complete(snapshot);
            Assert.True(previous.IsCompletedSuccessfully);
            var all = context.GetDependency<Probe>();
            var error = Assert.Throws<AggregateException>(() => context.Complete(all));
            Assert.Same(failure, Assert.Single(error.InnerExceptions));
            Assert.True(later.IsCompleted);
            Assert.False(later.IsCompletedSuccessfully);
            Run(other => Assert.Throws<ArgumentException>(() => other.Complete(previous)));
        }, afterUpdate: () =>
            Assert.Throws<InvalidOperationException>(() => previous.IsCompleted));
    }

    #endregion

    #region 异常交付

    /// <summary>
    /// 按批次提交顺序交付原始异常，重复路径去重且重复等待保留失败。
    /// </summary>
    [Fact]
    public void FailedParentsCancelDescendantsAndPreserveOrder()
    {
        int cancelledRuns = 0;
        var first = new InvalidOperationException("同一消息");
        var second = new InvalidOperationException("同一消息");
        Run(context =>
        {
            var a = context.AddParallelSystem(new Probe(() => throw first));
            var b = context.AddParallelSystem(new Probe(() => throw second));
            var empty = context.AddParallelSystem<Probe>(context.QueryBuilder().WithAll<TestTag>(), a);
            var child = context.AddParallelSystem(new Probe(() => Interlocked.Increment(ref cancelledRuns)), b, empty);
            var combined = context.CombineDependencies(child, a, b, child);
            var error = Assert.Throws<AggregateException>(() => context.Complete(combined));
            Assert.Equal(new Exception[] { first, second }, error.InnerExceptions);
            Assert.True(child.IsCompleted);
            Assert.False(child.IsCompletedSuccessfully);
            Assert.True(empty.IsCompleted);
            Assert.False(empty.IsCompletedSuccessfully);
            var repeated = Assert.Throws<AggregateException>(() => context.Complete(b, child, a));
            Assert.Equal(new Exception[] { first, second }, repeated.InnerExceptions);
            Assert.Equal(0, cancelledRuns);
        });
    }

    /// <summary>
    /// 等待异常无论是否被捕获，组末都只向外报告未处理的来源。
    /// </summary>
    /// <param name="handled">是否在系统内部处理第一项失败。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GroupReportsOutstandingFailuresOnce(bool handled)
    {
        var first = new InvalidOperationException("第一项");
        var second = new InvalidOperationException("第二项");
        var group = Assert.Throws<AggregateException>(() => Run(context =>
        {
            var a = context.AddParallelSystem(new Probe(() => throw first));
            context.AddParallelSystem(new Probe(() => throw second));
            if (handled)
            {
                var caught = Assert.Throws<AggregateException>(() => context.Complete(a));
                Assert.Same(first, Assert.Single(caught.InnerExceptions));
            }
            else
                context.Complete(a);
        }));
        if (handled)
            Assert.Same(second, Assert.Single(group.InnerExceptions));
        else
            Assert.Equal(new Exception[] { first, second }, group.InnerExceptions);
    }

    #endregion

    #region 测试调度

    /// <summary>
    /// 创建一个仅含一个实体的世界，每次作业提交只有一个分片。
    /// </summary>
    /// <param name="action">系统更新时执行的测试逻辑。</param>
    /// <param name="afterUpdate">系统组结束后的断言。</param>
    private static void Run(Action<SystemUpdateContext> action, Action? afterUpdate = null)
    {
        using var world = new World(new WorldOptions { ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled });
        world.SetWorldComponent(action);
        world.CreateEntity(new TestPosition());
        world.AddDefaultFrameSystem<Driver>();
        world.InitializeSystems();
        world.StartSystems();
        world.Update(1f / 60f);
        afterUpdate?.Invoke();
    }

    /// <summary>
    /// 在工作线程执行一次指定操作。
    /// </summary>
    /// <param name="action">当前分片的操作。</param>
    private readonly struct Probe(Action action) : IParallelSystem
    {
        /// <summary>
        /// 执行分片并将异常交给调度器。
        /// </summary>
        /// <param name="queryResult">当前查询分区。</param>
        /// <param name="updateContext">作业更新上下文。</param>
        public void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext) => action();
    }

    /// <summary>
    /// 从当前世界取得独立的测试回调。
    /// </summary>
    private struct Driver : ISystem
    {
        /// <summary>
        /// 创建测试系统，无额外初始化。
        /// </summary>
        /// <param name="createContext">系统创建上下文。</param>
        public void OnCreate(ref SystemCreateContext createContext) { }

        /// <summary>
        /// 启动测试系统。
        /// </summary>
        public void OnStart() { }

        /// <summary>
        /// 在有效的组更新周期内执行测试。
        /// </summary>
        /// <param name="updateContext">当前组更新上下文。</param>
        public void OnUpdate(ref SystemUpdateContext updateContext)
            => updateContext.GetWorldComponent<Action<SystemUpdateContext>>()(updateContext);

        /// <summary>
        /// 停止测试系统。
        /// </summary>
        public void OnStop() { }

        /// <summary>
        /// 结束测试系统的生命周期。
        /// </summary>
        public void OnDestroy() { }
    }

    #endregion
}
