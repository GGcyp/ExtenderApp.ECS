using ExtenderApp.ECS;
using ExtenderApp.ECS.Systems;
using Xunit;

namespace ECSTest;

/// <summary>
/// 验证后台作业超过等待期限后的写入限制和恢复流程。
/// </summary>
public sealed class JobTimeoutAuditTests
{
    /// <summary>
    /// 验证等待超时不取消在途作业，恢复后可在新组内提交。
    /// </summary>
    [Fact]
    public void TimeoutBlocksSubmissionUntilReset()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var world = new World(new WorldOptions
        {
            JobTimeoutMs = 100,
            ParallelScheduling = WorldParallelSchedulingMode.DependencyScheduled
        });
        var manager = world.PJManager;
        var job = new WaitingJob(started, release);
        manager.BeginGroup();
        try
        {
            manager.CheckSubmission();
            var batch = manager.Prepare(typeof(WaitingJob), []);
            batch.Items.Add(job);
            var handle = manager.Submit(batch, []);
            Assert.True(started.Wait(5000, TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => world.CreateEntity());
            Assert.Throws<TimeoutException>(() => manager.Complete([handle]));
            Assert.False(handle.IsCompleted);
            Assert.True(manager.HasTimedOut);
            Assert.Equal(1, manager.OutstandingJobs);
            Assert.Throws<InvalidOperationException>(() => manager.CheckSubmission());
        }
        finally
        {
            manager.EndGroup();
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => manager.OutstandingJobs == 0, 5000));
        }
        Assert.Equal(1, job.Returns);
        Assert.Throws<InvalidOperationException>(() => world.CreateEntity());
        world.ResetAfterFault();
        Assert.False(manager.HasTimedOut);
        manager.BeginGroup();
        try
        {
            manager.CheckSubmission();
            var next = manager.Submit(manager.Prepare(typeof(WaitingJob), []), []);
            Assert.True(next.IsCompletedSuccessfully);
        }
        finally
        {
            manager.EndGroup();
        }
        Assert.True(world.IsAlive(world.CreateEntity()));
    }

    /// <summary>
    /// 在测试线程允许之前保持作业在途。
    /// </summary>
    /// <param name="started">作业开始信号。</param>
    /// <param name="release">作业结束许可。</param>
    private sealed class WaitingJob(ManualResetEventSlim started, ManualResetEventSlim release) : ParallelJobWorkItem
    {
        internal int Returns;

        /// <summary>
        /// 通知主线程后等待释放。
        /// </summary>
        public override void Execute()
        {
            started.Set();
            if (!release.Wait(10000))
                throw new TimeoutException("未收到测试释放信号。");
        }

        /// <summary>
        /// 统计调度器归还作业的次数。
        /// </summary>
        public override void Return() => Interlocked.Increment(ref Returns);
    }
}

