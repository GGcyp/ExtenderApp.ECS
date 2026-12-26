namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 表示所属世界当前系统组更新中的一次作业提交或组合依赖。
    /// </summary>
    public readonly struct JobHandle
    {
        /// <summary>
        /// 句柄对应的批次。
        /// </summary>
        internal readonly ParallelJobBatch Batch;

        /// <summary>
        /// 提交时的系统组更新版本。
        /// </summary>
        internal readonly long Version;

        /// <summary>
        /// 绑定本次更新中的批次。
        /// </summary>
        /// <param name="batch">已登记的批次。</param>
        internal JobHandle(ParallelJobBatch batch)
        {
            Batch = batch;
            Version = batch.Manager.Version;
        }

        /// <summary>
        /// 获取批次是否已成功、失败或取消。
        /// </summary>
        public bool IsCompleted => Status != 0;

        /// <summary>
        /// 获取批次及全部前置是否成功完成。
        /// </summary>
        public bool IsCompletedSuccessfully => Status == 1;

        /// <summary>
        /// 读取本次更新中的完成状态。
        /// </summary>
        private int Status => Batch is null
            ? throw new ArgumentException("不能查询默认作业句柄。")
            : Batch.Manager.GetStatus(this);
    }
}
