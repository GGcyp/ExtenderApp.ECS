namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 承载一个作业批次内的分片。
    /// </summary>
    internal abstract class ParallelJobWorkItem
    {
        /// <summary>
        /// 当前分片所属的作业批次。
        /// </summary>
        internal ParallelJobBatch Batch = null!;

        /// <summary>
        /// 分片在所属批次中的顺序。
        /// </summary>
        internal int SliceIndex;

        /// <summary>
        /// 执行并行任务的核心方法。
        /// </summary>
        public abstract void Execute();

        /// <summary>
        /// 回收当前 ParallelJobWorkItem 实例所占用的资源（归还对象池）。
        /// </summary>
        public abstract void Return();
    }
}
