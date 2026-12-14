namespace ExtenderApp.ECS.Systems
{
    /// <summary>
    /// 并行作业屏障句柄（值类型）：Pipelined（ManualBarriers）模式下提交作业后返回，
    /// 主线程可调用 <see cref="Abstract.SystemUpdateContext.Complete(in BarrierHandle)"/>
    /// 等待对应屏障上的作业全部完成，等效 Unity JobHandle.Complete 的运行时同步语义。
    /// </summary>
    public readonly struct BarrierHandle
    {
        internal readonly ParallelJobManager Manager;
        internal readonly Type BarrierType;

        internal BarrierHandle(ParallelJobManager manager, Type barrierType)
        {
            Manager = manager;
            BarrierType = barrierType;
        }
    }
}
