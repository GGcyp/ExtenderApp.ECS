using System.Collections.Concurrent;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Worlds;

namespace ExtenderApp.ECS.Queries
{
    /// <summary>
    /// 在同一世界内按筛选条件共享原型匹配结果。
    /// </summary>
    internal sealed class EntityQueryManager
    {
        /// <summary>
        /// 记录世界结构变化的版本管理器。
        /// </summary>
        private readonly StructureVersionManager _structureVersionManager;

        /// <summary>
        /// 按筛选条件复用查询核心，允许多个作业同时获取查询。
        /// </summary>
        private readonly ConcurrentDictionary<EntityQueryDesc, EntityQueryCore> _queries = new();

        /// <summary>
        /// 当前世界的原型仓库。
        /// </summary>
        internal ArchetypeRepository Repository { get; }

        /// <summary>
        /// 获取查询捕获快照时的世界结构版本。
        /// </summary>
        internal ulong StructureVersion => _structureVersionManager.StructureVersion;

        /// <summary>
        /// 为指定世界创建查询管理器。
        /// </summary>
        /// <param name="archetypeRepository">当前世界的原型仓库。</param>
        /// <param name="structureVersionManager">当前世界的结构版本管理器。</param>
        internal EntityQueryManager(ArchetypeRepository archetypeRepository, StructureVersionManager structureVersionManager)
        {
            Repository = archetypeRepository;
            _structureVersionManager = structureVersionManager;
        }

        /// <summary>
        /// 获取或创建指定筛选条件对应的核心。
        /// </summary>
        /// <param name="desc">需要匹配的原型条件。</param>
        /// <returns>当前世界中相同条件共享的查询核心。</returns>
        internal EntityQueryCore GetOrCreateCore(EntityQueryDesc desc)
        {
            ObjectDisposedException.ThrowIf(Repository.IsDisposed, Repository);
            return _queries.GetOrAdd(desc, static (filter, manager) => new EntityQueryCore(manager, filter), this);
        }
    }
}
