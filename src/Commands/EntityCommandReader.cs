using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExtenderApp.ECS.Archetypes;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Commands
{
    /// <summary>
    /// 命令回放器：负责将线程安全的命令缓冲区中的命令按时间顺序回放到主线程的实体系统中。 /// 设计要点：
    /// - 命令由工作线程写入为二进制 chunk，回放在主线程执行以保证实体/原型操作的线程安全性；
    /// - 支持 "虚拟实体"（负 id）的映射：回放过程中会将虚拟实体映射为真实实体并维护映射表；
    /// - 在回放迁移时通过先在目标 Archetype 分配槽位、复制组件数据、再更新 EntityManager 映射的顺序，保证不会留下残留槽位或错位索引；
    /// - 若拷贝并移除失败，则回退为仅从旧原型移除该行（与主线程 <c>EntityComponentOperation.ChangedArchetype</c> 一致），再更新映射；
    /// - 对于并发产生的命令流，回放应尽量容错（忽略已删除的虚拟实体、跳过不完整命令）。
    /// </summary>
    internal class EntityCommandReader
    {
        // 最大单个命令数据长度（用于 ParseChunk 时的读取边界检查)
        private const int MaxCommandDataSize = 2048; // 可根据实际需求调整

        // Entity/Archetype 管理入口
        private readonly EntityManager _entityManager;

        private readonly ArchetypeManager _archetypeManager;
        private readonly EntityQueryManager _entityQueryManager;
        private readonly EntityCommandStorage _storage;

        /// <summary>
        /// 所属世界（用于回放关系命令时复用主线程公共 API 路径）。
        /// </summary>
        private readonly World _world;

        // 用于临时收集待回放的 chunk
        private readonly List<CommandBufferChunk> _tempList;

        // 虚拟实体 -> 真实实体 映射表（仅在一轮回放内有效）
        private readonly SortedList<Entity, Entity> _virtualToRealities;

        /// <summary>
        /// 构造一个命令回放器实例。
        /// </summary>
        /// <param name="storage">命令缓冲存储（线程安全写入端）。</param>
        /// <param name="entityManager">实体管理器。</param>
        /// <param name="archetypeManager">Archetype 管理器。</param>
        /// <param name="entityQueryManager">查询管理器。</param>
        /// <param name="world">所属世界（关系命令回放复用其公共 API 路径）。</param>
        public EntityCommandReader(EntityCommandStorage storage, EntityManager entityManager, ArchetypeManager archetypeManager, EntityQueryManager entityQueryManager, World world)
        {
            _storage = storage;
            _entityManager = entityManager;
            _archetypeManager = archetypeManager;
            _entityQueryManager = entityQueryManager;
            _world = world;

            _tempList = new(MaxCommandDataSize);
            _virtualToRealities = new(MaxCommandDataSize);
        }

        /// <summary>
        /// 从命令缓冲读取并回放所有已封存的命令。该方法必须在主线程上执行。 回放流程：收集 chunk -&gt; 反向解析（恢复写入时间顺序）-&gt; 逐条执行命令 -&gt; 清理临时状态。
        /// </summary>
        public void ReadCommands()
        {
            _storage.FreezeForPlayback();
            try
            {
                _tempList.Clear();
                while (_storage.TryPopChunk(out var chunk))
                {
                    _tempList.Add(chunk);
                }

                var current = _storage.CurrentChunk;
                bool hasCurrent = false;

                // sealed 是栈结构，反向解析以恢复时间顺序
                for (int i = _tempList.Count - 1; i >= 0; i--)
                {
                    var c = _tempList[i];
                    if (ReferenceEquals(c, current))
                    {
                        hasCurrent = true;
                        continue;
                    }

                    ParseChunk(c, c.UsedBytes);
                }

                // current 最后解析
                if (hasCurrent)
                {
                    ParseChunk(current, current.UsedBytes);
                }

                // 释放 sealed，重置 current
                bool resetCurrent = false;
                for (int i = 0; i < _tempList.Count; i++)
                {
                    var c = _tempList[i];
                    if (!resetCurrent && ReferenceEquals(c, current))
                    {
                        // 冻结期写入可能把 current 换下：仍为 current 才重置游标；已被换下（不入封存队列）则回放已完成，直接释放。
                        if (ReferenceEquals(current, _storage.CurrentChunk))
                            _storage.ResetCurrentChunkAfterRead(current);
                        else
                            current.Dispose();
                        resetCurrent = true;
                    }
                    else
                    {
                        c.Dispose();
                    }
                }
                _tempList.Clear();

                // 一轮读取结束，清理映射状态
                _storage.Clear();
                _virtualToRealities.Clear();
            }
            finally
            {
                _storage.UnfreezeAfterPlayback();
            }
        }

        /// <summary>
        /// 解析单个 chunk 并执行其中的命令。方法内部对每条命令做边界检查并调用对应的 Apply* 方法。 注意：该方法假设调用方在主线程，并且 chunk 内容来源可信（由命令缓冲写入端保证格式）。
        /// </summary>
        private void ParseChunk(CommandBufferChunk chunk, int usedBytes)
        {
            if (chunk == null || usedBytes <= 0)
                return;

            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int readableLength = Math.Min(usedBytes, chunk.Capacity);
            ReadOnlySpan<byte> span = chunk.Buffer.AsSpan(0, readableLength);

            int offset = 0;
            while (offset + headSize + entitySize <= span.Length)
            {
                EntityCommandHead head = MemoryMarshal.Read<EntityCommandHead>(span.Slice(offset, headSize));
                offset += headSize;

                Entity target = MemoryMarshal.Read<Entity>(span.Slice(offset, entitySize));
                offset += entitySize;

                switch (head.Type)
                {
                    case EntityCommandType.DestroyEntity:
                        {
                            ApplyDestroy(target);
                            break;
                        }

                    case EntityCommandType.RemoveComponent:
                        {
                            if (offset + sizeof(ushort) > span.Length)
                                return;

                            ushort typeIndex = MemoryMarshal.Read<ushort>(span.Slice(offset, sizeof(ushort)));
                            offset += sizeof(ushort);

                            var ct = ComponentType.GetCommandType(typeIndex);
                            ApplyRemoveComponent(target, ct);
                            break;
                        }

                    case EntityCommandType.AddComponent:
                    case EntityCommandType.SetComponent:
                        {
                            if (offset + sizeof(ushort) > span.Length)
                                return;

                            ushort typeIndex = MemoryMarshal.Read<ushort>(span.Slice(offset, sizeof(ushort)));
                            offset += sizeof(ushort);

                            int dataLen = head.DataLength;
                            if (offset + dataLen > span.Length)
                                return;

                            var ct = ComponentType.GetCommandType(typeIndex);
                            ReadOnlySpan<byte> data = span.Slice(offset, dataLen);
                            ApplySetLike(target, ct, data, dataLen);

                            offset += dataLen;
                            break;
                        }

                    case EntityCommandType.DestroyEntitiesForQuery:
                        {
                            int dataLen = head.DataLength;
                            if (offset + dataLen > span.Length)
                                return;

                            if (TryReadEntityQueryDesc(span, offset, out var desc))
                            {
                                ApplyDestroyEntitiesForQuery(desc);
                            }

                            offset += dataLen;
                            break;
                        }

                    case EntityCommandType.AddRelation:
                        {
                            if (offset + sizeof(ushort) + entitySize > span.Length)
                                return;

                            ushort typeIndex = MemoryMarshal.Read<ushort>(span.Slice(offset, sizeof(ushort)));
                            offset += sizeof(ushort);

                            Entity relationTarget = MemoryMarshal.Read<Entity>(span.Slice(offset, entitySize));
                            offset += entitySize;

                            ApplyAddRelation(target, typeIndex, relationTarget);
                            break;
                        }

                    case EntityCommandType.RemoveRelation:
                        {
                            if (offset + sizeof(ushort) > span.Length)
                                return;

                            ushort typeIndex = MemoryMarshal.Read<ushort>(span.Slice(offset, sizeof(ushort)));
                            offset += sizeof(ushort);

                            ApplyRemoveRelation(target, typeIndex);
                            break;
                        }

                    case EntityCommandType.ModifyComponent:
                        {
                            int dataLen = head.DataLength;
                            if (offset + dataLen > span.Length)
                                return;

                            var mask = MemoryMarshal.Read<ComponentMask>(span.Slice(offset, dataLen));
                            ApplyModifyComponent(target, mask);

                            offset += dataLen;
                            break;
                        }

                    default:
                        return;
                }
            }
        }

        /// <summary>
        /// 回放添加关系命令：解析虚拟实体后复用主线程 <see cref="World.AddRelation" /> 路径（含同类型原地写行、类型位迁移等完整语义）。
        /// </summary>
        private void ApplyAddRelation(Entity target, ushort relationTypeIndex, Entity relationTarget)
        {
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target, true))
                return;

            if (relationTarget.IsVirtual && !TryAccessRealityEntity(relationTarget, out relationTarget, true))
                return;

            _world.AddRelation(target, RelationType.GetCommandType(relationTypeIndex), relationTarget);
        }

        /// <summary>
        /// 回放移除关系命令：解析虚拟实体后复用主线程 <see cref="World.RemoveRelation" /> 路径。
        /// </summary>
        private void ApplyRemoveRelation(Entity target, ushort relationTypeIndex)
        {
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target))
                return;

            _world.RemoveRelation(target, RelationType.GetCommandType(relationTypeIndex));
        }

        /// <summary>
        /// 销毁实体。若 target 是虚拟实体，则先尝试从虚拟-&gt;真实映射表中拿到真实实体并销毁；否则直接销毁真实实体。
        /// </summary>
        private void ApplyDestroy(Entity target)
        {
            if (target.IsVirtual)
            {
                if (!_virtualToRealities.Remove(target, out target))
                    return;
            }
            _entityManager.DestroyEntity(target);
        }

        /// <summary>
        /// 移除实体上的组件（无数据）。实现要点：
        /// - 支持虚拟实体解析为真实实体；
        /// - 计算目标掩码并决定是否迁移到新 Archetype 或直接移除到空 Archetype；
        /// - 在发生尾部交换时更新被移动实体在 EntityManager 中的索引。
        /// </summary>
        private void ApplyRemoveComponent(Entity target, ComponentType ct)
        {
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target))
                return;

            if (!_entityManager.TryGetArchetype(target, out var archetype, out var archetypeIndex) ||
                archetype == null)
                return;

            ComponentMask newMask = new();
            newMask.SetComponents(archetype.ComponentMask);
            newMask.Remove(ct);
            if (newMask == archetype.ComponentMask)
                return;

            Entity changedEntity = Entity.Empty;

            if (newMask.IsEmpty)
            {
                if (archetype.RelationTypes.IsEmpty)
                {
                    if (archetype.TryRemoveEntity(archetypeIndex, out changedEntity) &&
                        !changedEntity.IsEmpty)
                    {
                        _entityManager.TryChangedArchetypeIndex(changedEntity, archetypeIndex);
                    }

                    _entityManager.TryChangedArchetype(target, null, -1);
                    return;
                }

                // 组件清空但关系仍存在时，迁移到纯关系 Archetype，避免静默丢失关系
                var relationOnlyArchetype = _archetypeManager.GetOrCreateArchetype(newMask, archetype.RelationTypes);
                var relationOnlyIndex = relationOnlyArchetype.AddEntity(target);
                FinishArchetypeMigrationAfterReserveSlot(target, archetype, archetypeIndex, relationOnlyArchetype, relationOnlyIndex);
                return;
            }

            var newArchetype = _archetypeManager.GetOrCreateArchetype(newMask, archetype.RelationTypes);
            var newIndex = newArchetype.AddEntity(target);
            FinishArchetypeMigrationAfterReserveSlot(target, archetype, archetypeIndex, newArchetype, newIndex);
        }

        /// <summary>
        /// 添加组件（无数据）或在已存在时更新组件；若 target 为虚拟实体则可按需创建真实实体。 回放时优先计算目标掩码并在目标 Archetype 分配槽位，然后复制并更新 EntityManager 映射，最后拷贝数据（若有）。
        /// </summary>
        private void ApplyAddComponentNoData(Entity target, ComponentType ct)
        {
            //创建实体
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target, true))
                return;

            ComponentMask newMask = new(ct);
            RelationMask relationMask = default;
            if (_entityManager.TryGetArchetype(target, out var archetype, out var archetypeIndex) &&
                archetype != null)
            {
                newMask.SetComponents(archetype.ComponentMask);
                relationMask = archetype.RelationTypes;
                if (newMask == archetype.ComponentMask)
                    return;
            }

            var newArchetype = _archetypeManager.GetOrCreateArchetype(newMask, relationMask);
            var newIndex = newArchetype.AddEntity(target);
            FinishArchetypeMigrationAfterReserveSlot(target, archetype, archetypeIndex, newArchetype, newIndex);
        }

        /// <summary>
        /// 类似 AddComponent，但带二进制数据拷贝（Set/SetLike）。 当目标实体当前原型已包含该组件且掩码不变时，仅在原地覆盖该列数据（不迁移）。
        /// </summary>
        /// <param name="target">目标实体。</param>
        /// <param name="ct">组件类型。</param>
        /// <param name="data">组件序列化字节数据。</param>
        /// <param name="dataSize">要拷贝的字节数。</param>
        private void ApplySetLike(Entity target, ComponentType ct, ReadOnlySpan<byte> data, int dataSize)
        {
            //创建实体
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target, true))
                return;

            ComponentMask newMask = new(ct);
            RelationMask relationMask = default;
            if (_entityManager.TryGetArchetype(target, out var archetype, out var archetypeIndex) &&
                archetype != null)
            {
                newMask.SetComponents(archetype.ComponentMask);
                relationMask = archetype.RelationTypes;
                if (newMask == archetype.ComponentMask)
                {
                    if (dataSize > 0 &&
                        archetype.TryGetChunk(ct, archetypeIndex, out var inPlaceChunk, out var inPlaceLocalIndex))
                    {
                        inPlaceChunk.CopiedUnsafe(inPlaceLocalIndex, data, dataSize);
                    }

                    return;
                }
            }

            var newArchetype = _archetypeManager.GetOrCreateArchetype(newMask, relationMask);
            var newIndex = newArchetype.AddEntity(target);
            FinishArchetypeMigrationAfterReserveSlot(target, archetype, archetypeIndex, newArchetype, newIndex);

            if (dataSize > 0 && newArchetype.TryGetChunk(ct, newIndex, out var chunk, out var localIndex))
            {
                chunk.CopiedUnsafe(localIndex, data, dataSize);
            }
        }

        /// <summary>
        /// 修改实体组件掩码：直接在目标 Archetype 分配槽位并迁移数据，然后更新映射。
        /// </summary>
        private void ApplyModifyComponent(Entity target, ComponentMask mask)
        {
            // Modify 创建实体
            if (target.IsVirtual && !TryAccessRealityEntity(target, out target, true))
                return;

            // 迁移时保留实体既有关系类型，避免 Modify 静默丢失关系
            RelationMask relationMask = default;
            if (_entityManager.TryGetArchetype(target, out var oldArchetype, out var oldArchetypeIndex) &&
                oldArchetype != null)
            {
                relationMask = oldArchetype.RelationTypes;
            }

            var newArchetype = _archetypeManager.GetOrCreateArchetype(mask, relationMask);
            var newIndex = newArchetype.AddEntity(target);
            FinishArchetypeMigrationAfterReserveSlot(target, oldArchetype, oldArchetypeIndex, newArchetype, newIndex);
        }

        /// <summary>
        /// 在已通过 <see cref="Archetype.AddEntity" /> 为目标原型预留 <paramref name="newIndex" /> 后，完成从旧原型的数据迁移并更新 <see cref="EntityManager" />。 先尝试 <see
        /// cref="Archetype.TryCopyToAndRemove" />；失败则仅从旧原型 <see cref="Archetype.TryRemoveEntity" />，语义与主线程
        /// <c>EntityComponentOperation.ChangedArchetype</c> 一致。
        /// </summary>
        /// <param name="target">要迁移映射的实体。</param>
        /// <param name="oldArchetype">迁移前所在原型；若无旧原型（例如新建实体后首次加组件）则为 null。</param>
        /// <param name="oldArchetypeIndex">在旧原型中的全局行号；无旧原型时忽略。</param>
        /// <param name="newArchetype">已预留槽位的新原型。</param>
        /// <param name="newIndex">在新原型中的全局行号。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void FinishArchetypeMigrationAfterReserveSlot(
            Entity target,
            Archetype? oldArchetype,
            int oldArchetypeIndex,
            Archetype newArchetype,
            int newIndex)
        {
            Entity changedEntity = Entity.Empty;

            if (oldArchetype != null)
            {
                if (newArchetype != null &&
                    newIndex >= 0 &&
                    oldArchetype.TryCopyToAndRemove(oldArchetypeIndex, newArchetype, newIndex, out changedEntity))
                {
                    if (!changedEntity.IsEmpty)
                        _entityManager.TryChangedArchetypeIndex(changedEntity, oldArchetypeIndex);
                }
                else if (oldArchetype.TryRemoveEntity(oldArchetypeIndex, out changedEntity))
                {
                    if (!changedEntity.IsEmpty)
                        _entityManager.TryChangedArchetypeIndex(changedEntity, oldArchetypeIndex);
                }
            }

            _entityManager.TryChangedArchetype(target, newArchetype, newIndex);
        }

        /// <summary>
        /// 将虚拟实体解析（或创建）为真实实体。返回 true 并通过 out 返回真实实体。
        /// - 若映射表中存在映射则直接返回；
        /// - 若 createIfMissing 为 true，则创建新的真实实体并记录映射。
        /// </summary>
        private bool TryAccessRealityEntity(Entity entity, out Entity real, bool createIfMissing = false)
        {
            real = entity;
            if (_virtualToRealities.TryGetValue(entity, out real))
                return true;

            if (!createIfMissing)
                return false;

            real = _entityManager.CreateEntity();
            _virtualToRealities[entity] = real;
            return true;
        }

        /// <summary>
        /// 从 span 的指定偏移处读取序列化的 EntityQueryDesc。 序列化顺序为：Query(ComponentMask), All(ComponentMask), Any(ComponentMask), None(ComponentMask), Relation(RelationMask)
        /// </summary>
        private bool TryReadEntityQueryDesc(ReadOnlySpan<byte> span, int offset, out EntityQueryDesc desc)
        {
            desc = default;
            int compMaskSize = Marshal.SizeOf<ComponentMask>();
            int relationSize = Marshal.SizeOf<Entities.RelationMask>();
            int total = compMaskSize * 4 + relationSize;
            if (offset + total > span.Length)
                return false;

            try
            {
                var query = MemoryMarshal.Read<ComponentMask>(span.Slice(offset, compMaskSize));
                offset += compMaskSize;
                var all = MemoryMarshal.Read<ComponentMask>(span.Slice(offset, compMaskSize));
                offset += compMaskSize;
                var any = MemoryMarshal.Read<ComponentMask>(span.Slice(offset, compMaskSize));
                offset += compMaskSize;
                var none = MemoryMarshal.Read<ComponentMask>(span.Slice(offset, compMaskSize));
                offset += compMaskSize;
                var rel = MemoryMarshal.Read<Entities.RelationMask>(span.Slice(offset, relationSize));

                // EntityQueryDesc constructor validates Query is not empty; handle exceptions by returning false
                desc = new EntityQueryDesc(query, all, any, none, rel);
                return true;
            }
            catch
            {
                desc = default;
                return false;
            }
        }

        /// <summary>
        /// 回放：根据查询描述删除匹配的实体。
        /// </summary>
        private void ApplyDestroyEntitiesForQuery(EntityQueryDesc desc)
        {
            var query = _entityQueryManager.GetOrCreateQuery(desc);
            _entityManager.DestroyEntitiesForQuery(query);
        }
    }
}
