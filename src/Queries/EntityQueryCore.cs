using System.Runtime.CompilerServices;
using ExtenderApp.ECS.Accessors;
using ExtenderApp.ECS.Archetypes;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 根据筛选条件增量维护匹配的原型，供不同返回列和版本快照的查询共享。
    /// </summary>
    internal sealed class EntityQueryCore
    {
        /// <summary>
        /// 当前世界的查询管理器，负责复用派生查询。
        /// </summary>
        private readonly EntityQueryManager _manager;

        /// <summary>
        /// 共享的原型筛选条件。
        /// </summary>
        private readonly EntityQueryDesc _desc;

        /// <summary>
        /// 匹配原型链表的首节点。
        /// </summary>
        private ArchetypeSegment? head;

        /// <summary>
        /// 用于增量追加原型的尾节点。
        /// </summary>
        private ArchetypeSegment? tail;

        /// <summary>
        /// 已完成匹配的仓库版本。
        /// </summary>
        private volatile int _lastRepositoryVersion;

        /// <summary>
        /// 同一时刻只允许一个作业刷新匹配结果。
        /// </summary>
        private readonly Lock _matchLock = new();

        /// <summary>
        /// 已匹配的原型数量。
        /// </summary>
        private int _archetypeCount;

        /// <summary>
        /// 上次匹配时的仓库修订号，用于识别原型移除或替换。
        /// </summary>
        private int _revision;

        /// <summary>
        /// 下次增量扫描的首个原型下标。
        /// </summary>
        private int _matchedThrough;

        /// <summary>
        /// 获取当前查询是否仍可访问原型仓库。
        /// </summary>
        internal bool IsValid => !_manager.Repository.IsDisposed;

        /// <summary>
        /// 获取当前查询的原型筛选条件。
        /// </summary>
        internal ref readonly EntityQueryDesc QueryDesc => ref _desc;

        /// <summary>
        /// 获取匹配的原型数量，包括暂时没有实体的原型。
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
        /// 创建由当前世界管理的查询核心。
        /// </summary>
        /// <param name="manager">查询所属的管理器。</param>
        /// <param name="desc">匹配原型的筛选条件。</param>
        internal EntityQueryCore(EntityQueryManager manager, EntityQueryDesc desc)
        {
            _manager = manager;
            _desc = desc;
        }

        #region 查询归属与派生

        /// <summary>
        /// 判断查询是否来自指定世界的原型仓库。
        /// </summary>
        /// <param name="repository">待比较的原型仓库。</param>
        /// <returns>查询属于该仓库时返回真。</returns>
        internal bool BelongsTo(ArchetypeRepository repository) => ReferenceEquals(_manager.Repository, repository);

        /// <summary>
        /// 追加一个排除条件并复用当前世界的查询缓存。
        /// </summary>
        /// <param name="excluded">要排除的组件或标签。</param>
        /// <returns>包含新排除条件的查询核心。</returns>
        internal EntityQueryCore WithNone(ComponentType excluded)
        {
            var none = _desc.None;
            none.Add(excluded);
            return _manager.GetOrCreateCore(new(_desc.All, _desc.Any, none, _desc.Relation));
        }

        /// <summary>
        /// 校验查询生命周期并按需捕获结构版本快照。
        /// </summary>
        /// <param name="skip">是否跳过快照后未发生变化的实体段。</param>
        /// <returns>当前结构版本，关闭过滤时返回零。</returns>
        internal ulong CaptureVersion(bool skip)
        {
            ObjectDisposedException.ThrowIf(!IsValid, _manager.Repository);
            return skip ? _manager.StructureVersion : 0;
        }

        #endregion

        #region 结果统计与遍历

        /// <summary>
        /// 统计查询实际返回的行数。没有版本过滤时直接累加原型计数。
        /// </summary>
        /// <param name="version">结构版本快照，零表示不筛选。</param>
        /// <returns>与按行遍历一致的实体数量。</returns>
        internal int GetEntityCount(ulong version)
        {
            var first = GetArchetypeSegmentHead();
            int count = 0;
            if (version == 0)
            {
                for (var node = first; node != null; node = node.Next)
                    count += node.Archetype.EntityCount;
                return count;
            }

            var archetypes = new ArchetypeEntityAccessorEnumerator(first, version);
            while (archetypes.MoveNext())
            {
                foreach (var segment in archetypes.Current)
                    count += segment.Count;
            }
            return count;
        }

        /// <summary>
        /// 获取按匹配原型遍历的组件列枚举器。
        /// </summary>
        /// <typeparam name="T">要访问的组件类型。</typeparam>
        /// <param name="version">结构版本快照，零表示不筛选。</param>
        /// <returns>经过版本过滤的组件列枚举器。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal GlobalQueryEnumerator<T> GetArchetypeEnumerator<T>(ulong version)
            => new(new ArchetypeAccessorEnumerator<T>(GetArchetypeSegmentHead(), version));

        /// <summary>
        /// 获取与组件列使用相同版本规则的实体枚举器。
        /// </summary>
        /// <param name="version">结构版本快照，零表示不筛选。</param>
        /// <returns>经过版本过滤的实体枚举器。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal GlobalQueryEntityEnumerator GetArchetypeEntityEnumerator(ulong version)
            => new(new ArchetypeEntityAccessorEnumerator(GetArchetypeSegmentHead(), version));

        #endregion

        #region 原型匹配

        /// <summary>
        /// 刷新原型匹配结果并获取首节点。
        /// </summary>
        /// <returns>首个匹配节点，没有匹配时返回空引用。</returns>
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
            ObjectDisposedException.ThrowIf(!IsValid, _manager.Repository);
            if (_lastRepositoryVersion != _manager.Repository.Version)
                RefreshMatches();
        }

        /// <summary>
        /// 多个作业首次访问同一版本的查询时，只更新一次匹配结果。
        /// </summary>
        private void RefreshMatches()
        {
            var repository = _manager.Repository;
            lock (_matchLock)
            {
                if (_lastRepositoryVersion == repository.Version)
                    return;

                if (_revision != repository.Revision)
                {
                    head = tail = null;
                    _archetypeCount = 0;
                    _matchedThrough = 0;
                    _revision = repository.Revision;
                }

                foreach (var archetype in repository.GetArchetypeSpan(_matchedThrough))
                {
                    if (MatchArchetype(archetype))
                    {
                        AppendSegment(archetype);
                        _archetypeCount++;
                    }
                }

                _matchedThrough = repository.Count;
                _lastRepositoryVersion = repository.Version;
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
        /// 判断原型是否满足组件和关系筛选条件。
        /// </summary>
        /// <param name="archetype">要判断的 Archetype。</param>
        /// <returns>满足返回 true，否则返回 false。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool MatchArchetype(Archetype archetype)
        {
            if (!archetype.ComponentMask.All(_desc.All))
                return false;

            if (!_desc.Any.IsEmpty && !archetype.ComponentMask.Any(_desc.Any))
                return false;

            if (!archetype.ComponentMask.None(_desc.None))
                return false;

            if (!_desc.Relation.IsEmpty && !archetype.RelationTypes.On(_desc.Relation))
                return false;

            return true;
        }

        #endregion
    }
}
