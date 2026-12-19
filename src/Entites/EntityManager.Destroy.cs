namespace ExtenderApp.ECS.Entities
{
    internal partial class EntityManager
    {
        private const int DestroyingInitialCapacity = 32;

        /// <summary>
        /// 本轮正在销毁及等待级联销毁的实体，用于防止重复处理。
        /// </summary>
        // World 创建时预留容量，避免第一批销毁在热路径分配集合存储。
        private readonly HashSet<Entity> _destroyingEntities = new(DestroyingInitialCapacity);

        /// <summary>
        /// 每个管理器复用一条待删列表，嵌套销毁仅处理自己的尾段。
        /// </summary>
        private readonly List<Entity> _destroyQueue = new();

        /// <summary>
        /// 是否正在处理实体销毁或派发销毁通知。
        /// </summary>
        internal bool IsDestroying => _destroyingEntities.Count != 0;

        /// <summary>
        /// 销毁实体及需要级联的来源；完成销毁后报告首个监听器异常。
        /// </summary>
        internal void Destroy(World world, ReadOnlySpan<Entity> entities, bool cascade)
        {
            world.ThrowIfStructuralChangeForbidden();
            Exception? firstError = null;
            foreach (var entity in entities)
            {
                if (entity.IsEmpty || !_destroyingEntities.Add(entity))
                    continue;

                // 回调中的嵌套销毁也从当前尾部开始，不改动外层已经排队的实体。
                int start = _destroyQueue.Count;
                try
                {
                    DestroyOne(world, entity, cascade, ref firstError);
                    for (int i = start; i < _destroyQueue.Count; i++)
                        DestroyOne(world, _destroyQueue[i], cascade, ref firstError);
                }
                finally
                {
                    _destroyingEntities.Remove(entity);
                    int end = _destroyQueue.Count;
                    for (int i = start; i < end; i++)
                        _destroyingEntities.Remove(_destroyQueue[i]);
                    _destroyQueue.RemoveRange(start, end - start);
                }
            }
            if (firstError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(firstError);
        }

        /// <summary>
        /// 按关系策略处理入边、通知监听器并释放目标；级联来源留待队列处理。
        /// </summary>
        private void DestroyOne(World world, Entity target, bool cascade, ref Exception? firstError)
        {
            if (!IsAlive(target))
                return;
            // 解绑可能删除当前槽位；倒序遍历不会跳过仍待处理的前一项。
            foreach (var (source, types) in GetIncoming(target, reverse: true))
            {
                if (_destroyingEntities.Contains(source))
                    continue;
                ulong detachTypes = 0;
                bool destroySource = false;
                for (ulong remaining = types; remaining != 0; remaining &= remaining - 1)
                {
                    int typeIndex = System.Numerics.BitOperations.TrailingZeroCount(remaining);
                    var policy = RelationType.GetCommandType(typeIndex).DestroyPolicy
                        ?? (cascade ? RelationTargetDestroyPolicy.CascadeDestroy : RelationTargetDestroyPolicy.RemoveRelation);
                    if (policy == RelationTargetDestroyPolicy.CascadeDestroy)
                    {
                        destroySource = true;
                        break;
                    }
                    if (policy == RelationTargetDestroyPolicy.RemoveRelation)
                        detachTypes |= 1UL << typeIndex;
                }

                if (destroySource)
                {
                    _destroyingEntities.Add(source);
                    _destroyQueue.Add(source);
                }
                else if (detachTypes != 0)
                {
                    DetachRelationsOnTargetDestroy(world, source, target, detachTypes);
                }
            }

            var current = GetLocation(target, out int index);
            if (current is not null)
                world.DestroyListenerManager.NotifyDestroyed(current, index, ref firstError);
            Release(target);
        }
    }
}