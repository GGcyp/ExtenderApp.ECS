namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 实体销毁监听器（按组件类型参数化）。 登记到 World 后，每当包含指定组件类型的实体被销毁时，
    /// 会在实体行移除之前收到该组件销毁前的当前值。
    /// 回调仅携带组件自身，不携带实体句柄与其它组件。
    /// 回调中再次销毁同一实体会被忽略。监听异常在清理完成后汇总报告。
    /// </summary>
    /// <typeparam name="TComponent">被监听销毁的组件类型。 无任何泛型约束：结构体组件与类组件均支持。</typeparam>
    public interface IEntityDestroyListener<TComponent>
    {
        /// <summary>
        /// 实体销毁回调。 在主线程同步执行，实现方不应长时间阻塞。
        /// </summary>
        /// <param name="component">实体销毁前的组件快照值。</param>
        void OnEntityDestroyed(TComponent component);
    }
}
