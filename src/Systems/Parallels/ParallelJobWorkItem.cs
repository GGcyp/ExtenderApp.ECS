namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 多线程并行任务项（ParallelJobWorkItem）：每个并行任务的输入数据和执行逻辑封装在一个 ParallelJobWorkItem 实例中，由调度器分发到工作线程执行。
    /// </summary>
    internal abstract class ParallelJobWorkItem
    {
        /// <summary>
        /// 所属作业屏障状态；为 null 时表示作业不参与任何屏障，仅在调度组末尾统一等待。
        /// </summary>
        internal ParallelBarrierState? BarrierState;

        /// <summary>
        /// 提交本作业的作业管理器：执行完成后由执行线程回调其 <c>CompleteWorkItem</c> 更新计数，异常路径回调 <c>RecordException</c>。提交时由管理器赋值。
        /// </summary>
        internal ParallelJobManager Manager = null!;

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