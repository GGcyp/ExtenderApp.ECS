using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Abstract
{
    /// <summary>
    /// 并行系统接口：在并行作业上下文中执行，通过 <see cref="JobEntityQuery"/> 遍历实体，
    /// 组件访问使用 <see cref="JobEntityQuery.ForEach{TDelegate}(TDelegate)" />（组件类型由委托签名决定）。
    /// 线程约定：实现中不得使用 <see cref="EntityQueryManager"/> 或任意依赖主线程一致性的查询构建 API；
    /// 结构性变更须写入 <see cref="SystemUpdateContext.CommandBuffer"/>，由主线程在回放阶段统一应用；
    /// 禁止在并行回调内嵌套提交或等待作业。
    /// </summary>
    public interface IParallelSystem
    {
        void OnUpdate(JobEntityQuery queryResult, ref SystemUpdateContext updateContext);
    }
}
