using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Worlds;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 查询核心对象。
    ///
    /// 职责：
    /// - 持有查询描述 ( <see cref="EntityQueryDesc" />)；
    /// - 基于全局 Archetype 列表匹配出符合查询条件的 Archetype 集合；
    /// - 增量匹配新增原型，移除或替换原型时重新匹配。
    ///
    /// 说明：组件列的位置不会在此处固定缓存（以避免不同 Archetype 上列位置差异）， 组件列的动态解析由访问器层（如 <see cref="ArchetypeAccessor{T}" />）在运行时完成。 此类型只负责匹配与维护匹配集合的生命周期与版本检测。
    /// </summary>
    internal sealed class EntityQueryCore
    {
        /// <summary>
        /// 所有已注册的 Archetype 仓库引用（用于遍历并进行匹配扫描）。
        /// </summary>
        private readonly ArchetypeRepository _repository;

        /// <summary>
        /// 结构版本管理器，用于获取当前结构版本以支持跳过未变化的块的优化逻辑。
        /// </summary>
        private readonly StructureVersionManager _structureVersionManager;

        /// <summary>
        /// 查询描述，包含 Query/All/Any/None/Relation 等筛选条件。
        /// </summary>
        private readonly EntityQueryDesc _desc;

        /// <summary>
        /// 基于描述创建（或复用）新查询核心的工厂；由 <see cref="EntityQueryManager" /> 注入，供 <see cref="WithNone" /> 链式衍生走缓存。
        /// </summary>
        private readonly Func<EntityQueryDesc, EntityQueryCore>? _createCore;

        /// <summary>
        /// 匹配到的 Archetype 链表头。
        /// </summary>
        private ArchetypeSegment? head;

        /// <summary>
        /// 匹配到的 Archetype 链表尾（便于追加）。
        /// </summary>
        private ArchetypeSegment? tail;

        /// <summary>
        /// 上次匹配扫描时的仓库结构版本，用于快速判断是否需要重建匹配列表。
        /// </summary>
        private volatile int _lastRepositoryVersion;
        private readonly Lock _matchLock = new();
        private int _archetypeCount;
        private int _revision;
        private int _matchedThrough;

        /// <summary>判断查询是否来自指定世界的原型仓库。</summary>
        internal bool BelongsTo(ArchetypeRepository repository) => ReferenceEquals(_repository, repository);

        /// <summary>
        /// 获取当前查询匹配的实体总数。该属性会遍历匹配的 Archetype 链表并累加每个 Archetype 中的实体数量。
        /// </summary>
        public int EntityCount
        {
            get
            {
                EnsureMatches();
                int count = 0;
                var current = head;
                while (current != null)
                {
                    count += current.Archetype.EntityCount;
                    current = current.Next;
                }
                return count;
            }
        }

        /// <summary>
        /// 获取当前匹配的原型数量，包括暂时没有实体的原型。
        /// </summary>
        public int ArchetypeCount
        {
            get
            {
                EnsureMatches();
                return _archetypeCount;
            }
        }

        /// <summary>
        /// 获取当前查询的描述信息。返回值为只读引用以避免外部修改。
        /// </summary>
        internal ref readonly EntityQueryDesc QueryDesc => ref _desc;

        /// <summary>
        /// 使用必要上下文创建 <see cref="EntityQueryCore" /> 实例。
        /// </summary>
        /// <param name="allArchetypeList">全局 Archetype 仓库引用，用于匹配扫描。</param>
        /// <param name="desc">查询描述，包含筛选条件。</param>
        /// <param name="structureVersionManager">结构版本管理器，用于版本检测与跳过未变化块的优化。</param>
        internal EntityQueryCore(ArchetypeRepository allArchetypeList, EntityQueryDesc desc, StructureVersionManager structureVersionManager, Func<EntityQueryDesc, EntityQueryCore>? createCore = null)
        {
            _structureVersionManager = structureVersionManager;
            _repository = allArchetypeList;
            _desc = desc;
            _createCore = createCore;
        }

        /// <summary>
        /// 派生一个追加了 None 掩码的新查询核心（走创建工厂缓存）。None 与 Query/All 重叠时抛出，避免静默产生空查询。
        /// </summary>
        internal EntityQueryCore WithNone(in ComponentMask noneMask)
        {
            if (_createCore is null)
                throw new InvalidOperationException("当前查询核心缺少创建工厂，无法链式剔除。");

            var none = _desc.None;
            none.SetComponents(noneMask);
            if (_desc.Query.Any(none) || _desc.All.Any(none))
                throw new ArgumentException("Without 组件与 Query/All 掩码存在重叠，该查询永远不会匹配任何实体。");

            return _createCore(new EntityQueryDesc(_desc.Query, _desc.All, _desc.Any, none, _desc.Relation));
        }

        /// <summary>
        /// 为指定组件类型创建按 Archetype 聚合的访问器。 返回的 <see cref="ArchetypeAccessor{T}" /> 可用于跨匹配 Archetype 遍历该组件的列数据。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <param name="version">用于跳过旧版本块的快照版本号（0 表示不跳过）。</param>
        /// <returns>相应类型的 <see cref="ArchetypeAccessor{T}" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal GlobalQueryEnumerator<T> GetArchetypeEnumerator<T>(ulong version) => new(GetArchetypeAccessor<T>(version));

        /// <summary>
        /// 获取当前世界的结构版本快照，供 <c>SkipUnchanged</c> 在创建查询包装时捕获。
        /// </summary>
        internal ulong GetStructureVersion() => _structureVersionManager.StructureVersion;

        /// <summary>
        /// 获取实体枚举器（按匹配的 Archetype 遍历实体句柄）。 该枚举器可与组件访问器配合使用以生成按行的查询结果。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal GlobalQueryEntityEnumerator GetArchetypeEntityEnumerator() => new(GetArchetypeEntityAccessorEnumerator());

        /// <summary>
        /// 获取实体枚举器（按匹配的 Archetype 遍历实体句柄），并按版本跳过未变化的段（0 表示不跳过）。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal GlobalQueryEntityEnumerator GetArchetypeEntityEnumerator(ulong version) => new(GetArchetypeEntityAccessorEnumerator(version));

        /// <summary>
        /// 获取原型访问器枚举器。该访问器枚举器会根据当前匹配的 Archetype 链表和版本参数进行初始化，以支持跨 Archetype 的组件列访问。 版本参数的值由 <see cref="GetVersion(bool)" /> 方法根据是否启用跳过未变化块的优化逻辑动态确定。
        /// </summary>
        /// <typeparam name="T">组件类型。</typeparam>
        /// <returns>返回相应类型的 <see cref="ArchetypeAccessorEnumerator{T}" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ArchetypeAccessorEnumerator<T> GetArchetypeAccessor<T>(ulong version) => new(GetArchetypeSegmentHead(), version);

        /// <summary>
        /// 获取原型实体访问器枚举器。该枚举器会根据当前匹配的 Archetype 链表进行初始化，以支持跨 Archetype 的实体句柄访问。 由于实体访问器不涉及版本检测，因此不需要传入版本参数。
        /// </summary>
        /// <returns>返回相应类型的 <see cref="ArchetypeEntityAccessorEnumerator" />。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ArchetypeEntityAccessorEnumerator GetArchetypeEntityAccessorEnumerator() => new(GetArchetypeSegmentHead());

        /// <summary>
        /// 获取原型实体访问器枚举器（带跳过版本）。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ArchetypeEntityAccessorEnumerator GetArchetypeEntityAccessorEnumerator(ulong version) => new(GetArchetypeSegmentHead(), version);

        /// <summary>
        /// 返回当前缓存的匹配 Archetype 链表头。在返回前会确保匹配结果为最新（必要时触发重建）。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ArchetypeSegment? GetArchetypeSegmentHead()
        {
            EnsureMatches();
            return head;
        }

        /// <summary>
        /// 补充新增原型的匹配结果，移除或替换原型后重新匹配。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EnsureMatches()
        {
            if (_lastRepositoryVersion != _repository.Version)
                RefreshMatches();
        }

        /// <summary>多个作业首次访问同一版本的查询时，只更新一次匹配结果。</summary>
        private void RefreshMatches()
        {
            lock (_matchLock)
            {
                if (_lastRepositoryVersion == _repository.Version)
                    return;

                if (_revision != _repository.Revision)
                {
                    head = tail = null;
                    _archetypeCount = 0;
                    _matchedThrough = 0;
                    _revision = _repository.Revision;
                }

                foreach (var archetype in _repository.GetArchetypeSpan(_matchedThrough))
                {
                    if (MatchArchetype(archetype))
                    {
                        AppendSegment(archetype);
                        _archetypeCount++;
                    }
                }

                _matchedThrough = _repository.Count;
                _lastRepositoryVersion = _repository.Version;
            }
        }

        /// <summary>
        /// 将满足查询条件的 Archetype 包装成 <see cref="ArchetypeSegment" /> 并追加到匹配链表的末尾。
        /// </summary>
        /// <param name="archetype">指定要添加的原型</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendSegment(Archetype archetype)
        {
            ArchetypeSegment segment = new(archetype);
            if (head == null)
            {
                head = tail = segment;
            }
            else
            {
                tail!.Next = segment;
                tail = segment;
            }
        }

        /// <summary>
        /// 判断给定 Archetype 是否满足当前查询描述的所有筛选条件（Query/All/Any/None/Relation）。
        /// </summary>
        /// <param name="archetype">要判断的 Archetype。</param>
        /// <returns>满足返回 true，否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MatchArchetype(Archetype archetype)
        {
            if (!archetype.ComponentMask.All(_desc.Query))
                return false;

            if (_desc.HasAll && !archetype.ComponentMask.All(_desc.All))
                return false;

            if (_desc.HasAny && !archetype.ComponentMask.Any(_desc.Any))
                return false;

            if (_desc.HasNone && !archetype.ComponentMask.None(_desc.None))
                return false;

            if (_desc.HasRelation && !archetype.RelationTypes.On(_desc.Relation))
                return false;

            return true;
        }

    }
}
