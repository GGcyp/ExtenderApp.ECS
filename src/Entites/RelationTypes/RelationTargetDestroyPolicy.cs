namespace ExtenderApp.ECS
{
    /// <summary>
    /// 关系目标销毁时对源实体的处理方式。
    /// </summary>
    public enum RelationTargetDestroyPolicy
    {
        /// <summary>
        /// 解除关系，保留源实体及其组件。
        /// </summary>
        RemoveRelation,

        /// <summary>
        /// 同时销毁源实体。
        /// </summary>
        CascadeDestroy,

        /// <summary>
        /// 保留旧目标句柄，读取时由调用方检查存活状态。
        /// </summary>
        KeepDangling
    }
}