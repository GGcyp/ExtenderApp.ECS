namespace ExtenderApp.ECS.Entities
{
    /// <summary>
    /// 关系类型注册表。 负责为关系类型分配唯一索引并维护索引到类型缓存的映射。
    /// </summary>
    internal static class RelationTypeRegistry
    {
        private const int CurrentMaxRelationTypes = 64;

        /// <summary>
        /// 注册锁：不同泛型类型的静态构造可能在不同线程并发首次触发，注册列表的写入须串行化。
        /// </summary>
        private static readonly object RegisterLock = new();

        private static List<RelationTypeCache> relationTypes = new(CurrentMaxRelationTypes);

        /// <summary>
        /// 获取或创建关系类型 <typeparamref name="T" /> 对应的 <see cref="RelationType" />。
        /// </summary>
        public static RelationType RegisterRelationType<T>() where T : struct => new(RelationTypeCache<T>.Instance);

        /// <summary>
        /// 按索引获取关系类型（索引从 1 开始，0 为 <see cref="RelationType.Empty" />）。 索引越界时返回 <see cref="RelationType.Empty" />，避免损坏的打包值导致越界异常。
        /// </summary>
        public static RelationType GetRelationType(int index)
        {
            if (index <= 0 || index > relationTypes.Count)
                return new(RelationTypeCache.Empty);
            return new(relationTypes[index - 1]);
        }

        /// <summary>
        /// 关系类型缓存抽象基类。
        /// </summary>
        public abstract class RelationTypeCache
        {
            public static readonly RelationTypeCache Empty = new EmptyRelationTypeCache();

            public abstract ushort Index { get; }
            public abstract string Name { get; }
            public abstract Type RelationDataType { get; }

            // 由主线程登记和读取；null 表示未登记策略。
            internal RelationTargetDestroyPolicy? DestroyPolicy { get; set; }
        }

        /// <summary>
        /// 空关系类型缓存。
        /// </summary>
        public sealed class EmptyRelationTypeCache : RelationTypeCache
        {
            public override ushort Index => 0;
            public override string Name => "Empty";
            public override Type RelationDataType => typeof(void);
        }

        /// <summary>
        /// 泛型关系类型缓存。
        /// </summary>
        private sealed class RelationTypeCache<T> : RelationTypeCache where T : struct
        {
            public static readonly RelationTypeCache<T> Instance = new RelationTypeCache<T>();

            private readonly ushort index;

            public override ushort Index => index;
            public override string Name => typeof(T).Name;
            public override Type RelationDataType => typeof(T);

            public RelationTypeCache()
            {
                // 索引从 1 开始分配（0 保留给 Empty），与 ComponentRegistry 语义对齐； RelationMask 为 64 位位图，位 0..63 可用，因此真实类型最多 63 个（索引 1..63）。
                lock (RegisterLock)
                {
                    if (relationTypes.Count >= CurrentMaxRelationTypes - 1)
                        throw new InvalidOperationException($"关系类型数量已超出上限 {CurrentMaxRelationTypes - 1}，无法注册 {typeof(T).Name}。");

                    relationTypes.Add(this);
                    index = (ushort)relationTypes.Count;
                }
            }
        }
    }
}