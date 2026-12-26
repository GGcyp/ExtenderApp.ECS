namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 管理一次提交的依赖、待执行分片和完成结果。无作业类型的批次仅组合依赖。
    /// </summary>
    internal sealed class ParallelJobBatch
    {
        /// <summary>
        /// 所属世界的作业管理器。
        /// </summary>
        internal readonly ParallelJobManager Manager;

        /// <summary>
        /// 批次在本次组更新中的提交顺序。
        /// </summary>
        internal readonly int Index;

        /// <summary>
        /// 本次提交的并行系统类型。
        /// </summary>
        internal Type? JobType;

        /// <summary>
        /// 等待前置完成的分片，派发或取消后清空。
        /// </summary>
        internal readonly List<ParallelJobWorkItem> Items = new();

        /// <summary>
        /// 完成时需要通知的直接后继。
        /// </summary>
        internal readonly List<ParallelJobBatch> Successors = new();

        /// <summary>
        /// 仍未结束的不同前置批次数量。
        /// </summary>
        internal int Pending;

        /// <summary>
        /// 已经派发且尚未结束的分片数。
        /// </summary>
        internal int Remaining;

        /// <summary>
        /// 零表示未完成，一表示成功，负一表示失败或因前置失败取消。
        /// </summary>
        internal volatile int Status;

        /// <summary>
        /// 仅在失败时按来源批次和分片顺序保存原始异常。
        /// </summary>
        internal SortedDictionary<(int Batch, int Slice), Exception>? Errors;

        /// <summary>
        /// 来源批次最近交付的异常及其是否已传出系统回调，供组末按来源去重。
        /// </summary>
        internal (AggregateException? Error, bool Escaped) Delivery;

        /// <summary>
        /// 创建可在后续组更新复用的批次。
        /// </summary>
        /// <param name="manager">所属调度器。</param>
        /// <param name="index">批次在管理器中的序号。</param>
        internal ParallelJobBatch(ParallelJobManager manager, int index)
        {
            Manager = manager;
            Index = index;
        }

        /// <summary>
        /// 合并失败来源，多个依赖路径共享同一条原始异常。
        /// </summary>
        /// <param name="source">前置批次。</param>
        internal void InheritErrors(ParallelJobBatch source)
        {
            if (source.Errors == null)
                return;

            Errors ??= new();
            foreach (var error in source.Errors)
                Errors.TryAdd(error.Key, error.Value);
        }

        /// <summary>
        /// 归还尚未派发的分片。
        /// </summary>
        internal void ReturnItems()
        {
            foreach (var item in Items)
                item.Return();
            Items.Clear();
        }

        /// <summary>
        /// 释放本周期的执行结果和类型引用。
        /// </summary>
        internal void Reset()
        {
            JobType = null;
            Errors = null;
            Delivery = default;
            Status = 0;
        }
    }
}
