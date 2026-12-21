using System.Buffers;

namespace ExtenderApp.ECS.Queries
{
    internal static class EntityQueryExpansion
    {
        /// <summary>
        /// 按调用时的有效查询结果销毁实体，监听器和级联删除引起的迁移不会改变待删集合。
        /// </summary>
        /// <param name="world">执行销毁操作的世界。</param>
        /// <param name="query">指定待销毁实体的查询。</param>
        internal static void DestroyEntitiesForQuery(World world, in EntityQuery query)
        {
            world.ThrowIfStructuralChangeForbidden();
            if (query.IsEmpty)
                return;
            if (!query.Core.BelongsTo(world.ArchetypeRepository))
                throw new ArgumentException("查询不属于当前世界。", nameof(query));

            int capacity = query.Count;
            if (capacity == 0)
                return;

            var snapshot = ArrayPool<Entity>.Shared.Rent(capacity);
            try
            {
                int count = 0;
                foreach (var entity in query)
                    snapshot[count++] = entity;
                world.DestroyEntity(snapshot.AsSpan(0, count));
            }
            finally
            {
                ArrayPool<Entity>.Shared.Return(snapshot);
            }
        }
    }
}
