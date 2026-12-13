namespace ExtenderApp.ECS
{
    /// <summary>
    /// 控制 <see cref="World" /> 构造时的可选行为（并行调度、后续可扩展其它开关）。
    /// </summary>
    public sealed class WorldOptions
    {
        /// <summary>
        /// 默认选项：所有 World 共用进程级 worker 池，并采用安全的同步提交边界。
        /// </summary>
        public static WorldOptions Default { get; } = new();

        /// <summary>
        /// 轻量 World：不创建并行作业后台线程，适合单元测试或极小场景。 此时若调用 <see cref="Abstract.SystemUpdateContext" /> 上的并行调度 API，将抛出 <see
        /// cref="System.InvalidOperationException" />。
        /// </summary>
        public static WorldOptions Lightweight { get; } = new() { ParallelJobs = WorldParallelJobsMode.Disabled };

        /// <summary>
        /// 并行作业 worker 的所有权策略。默认使用进程级共享池；仅显式选择 <see cref="WorldParallelJobsMode.PerWorldWorkers" /> 时才为该 World 创建独立 worker。
        /// </summary>
        public WorldParallelJobsMode ParallelJobs { get; init; } = WorldParallelJobsMode.GlobalSharedWorkers;

        /// <summary>
        /// 并行作业调度策略。默认在每次 AddParallelSystem 调用返回前完成本次作业；手动屏障模式保留异步提交行为。
        /// </summary>
        public WorldParallelSchedulingMode ParallelScheduling { get; init; } = WorldParallelSchedulingMode.SafeSynchronous;
    }

    /// <summary>
    /// World 级并行作业策略。
    /// </summary>
    public enum WorldParallelJobsMode
    {
        /// <summary>
        /// 不启动后台 worker，避免小 World 的线程与调度开销。
        /// </summary>
        Disabled,

        /// <summary>
        /// 每个 World 独立一组 worker（历史默认行为，多 World 场景线程数随 World 数量增长）。
        /// </summary>
        PerWorldWorkers,

        /// <summary>
        /// 全部 World 共享进程级 worker 池：worker 数固定为 <c>Settings.MaxParallelProcessorCount</c>，多 World 场景线程总数不再膨胀。
        /// </summary>
        GlobalSharedWorkers,
    }

    /// <summary>
    /// 并行作业的系统级调度策略。
    /// </summary>
    public enum WorldParallelSchedulingMode
    {
        /// <summary>
        /// 每次 AddParallelSystem 调用均等待本次分片作业完成后再返回。分片内部仍并行执行。
        /// </summary>
        SafeSynchronous,

        /// <summary>
        /// 异步提交作业，由调用方使用屏障安排依赖并保证并发访问安全。
        /// </summary>
        ManualBarriers,
    }
}
