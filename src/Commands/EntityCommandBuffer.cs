using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Commands
{
    /// <summary>
    /// 线程安全的命令缓冲写入端（轻量版）。
    /// 
    /// 语义：该类提供并发向命令缓冲中追加命令的能力（用于在工作线程生产命令），回放需在主线程由 <see cref="EntityCommandReader"/> 读取并执行。
    /// 设计要点：
    /// - 写入采用分段 arena（CommandBufferChunk），支持并发通过原子预留（CAS）追加字节；
    /// - 每条命令采用固定头部 <see cref="EntityCommandHead"/>，随后为目标实体字段（占位或真实实体），以及可选的数据区；
    /// - 当命令需要包含二进制数据（例如组件数据或查询描述符）时，会在头部的 <c>DataLength</c> 字段中注明字节长度；回放方须据此安全读取；
    /// - 回放期间产生的命令在下一批执行。
    /// 
    /// 线程安全：该类的写入方法均为线程安全（适用于多个写线程并发向同一缓冲追加），但回放必须在主线程进行以保证实体/原型数据一致性。
    /// </summary>
    public sealed class EntityCommandBuffer
    {
        /// <summary>
        /// 底层存储：用于管理已封存和当前活动的 chunk，并提供原子获取写入区的能力。
        /// </summary>
        private readonly EntityCommandStorage _storage;

        /// <summary>
        /// 绑定当前世界的命令存储。
        /// </summary>
        internal EntityCommandBuffer(EntityCommandStorage storage)
        {
            _storage = storage;
        }

        /// <summary>
        /// 创建一个新的虚拟实体（id 负数），并写入创建命令到缓冲区（线程安全）。回放时会替换为实际实体。
        /// </summary>
        /// <returns>返回新创建的虚拟实体</returns>
        public Entity CreateEntity()
        {
            var entity = _storage.AllocateVirtualEntity();
            WriteSimpleCommand(EntityCommandType.CreateEntity, entity);
            return entity;
        }

        /// <summary>
        /// 写入销毁实体命令到缓冲区（线程安全）。
        /// </summary>
        public void DestroyEntity(Entity entity)
        {
            if (entity.IsEmpty)
                return;

            WriteSimpleCommand(EntityCommandType.DestroyEntity, entity);
        }

        /// <summary>
        /// 写入移除组件命令（仅记录 component type index，无组件数据）。
        /// </summary>
        public void RemoveComponent<T>(Entity entity)
        {
            if (entity.IsEmpty)
                return;

            var compType = ComponentType.Create<T>();
            WriteTypeCommand(EntityCommandType.RemoveComponent, entity, compType.TypeIndex);
        }

        /// <summary>补齐缺失的组件，保留已有组件值。</summary>
        public void AddComponent<T>(Entity entity)
        {
            if (entity.IsEmpty)
                return;

            var compType = ComponentType.Create<T>();
            WriteTypeCommand(EntityCommandType.AddComponent, entity, compType.TypeIndex);
        }

        /// <summary>
        /// 写入添加组件命令，回放时覆盖已有组件值。
        /// </summary>
        public void AddComponent<T>(Entity entity, T component) where T : unmanaged
        {
            if (entity.IsEmpty)
                return;

            var compType = ComponentType.Create<T>();
            WriteTypeAndDataCommand(EntityCommandType.AddComponent, entity, compType.TypeIndex, component);
        }

        /// <summary>
        /// 写入设置组件命令，回放时自动添加缺失的组件。
        /// </summary>
        public void SetComponent<T>(Entity entity, T component) where T : unmanaged
        {
            if (entity.IsEmpty)
                return;

            var compType = ComponentType.Create<T>();
            WriteTypeAndDataCommand(EntityCommandType.SetComponent, entity, compType.TypeIndex, component);
        }

        /// <summary>添加缺失组件或更新已有组件的值。</summary>
        public void AddOrSetComponent<T>(Entity entity, T component) where T : unmanaged
            => SetComponent(entity, component);

        /// <summary>将实体的组件集合切换为指定原型的组件集合，保留关系。</summary>
        public void ModifyComponent(Entity entity, Archetype archetype)
        {
            ArgumentNullException.ThrowIfNull(archetype);
            ModifyComponent(entity, archetype.ComponentMask);
        }

        /// <summary>
        /// 切换组件集合，保留关系与共有组件值。
        /// </summary>
        public void ModifyComponent(Entity entity, ComponentMask componentTypes)
        {
            if (entity.IsEmpty)
                return;

            WriteMaskCommand(EntityCommandType.ModifyComponent, entity, componentTypes);
        }

        /// <summary>
        /// 写入添加关系命令（线程安全）。 实体字段为操作实体，数据区为 2 字节关系类型索引 + 8 字节目标实体；回放时操作实体与目标实体中的虚拟实体都会被解析为真实实体。
        /// </summary>
        public void AddRelation(Entity entity, RelationType relationType, Entity target)
        {
            if (entity.IsEmpty)
                return;

            WriteAddRelationCommand(entity, relationType.TypeIndex, target);
        }

        /// <summary>
        /// 写入添加泛型关系命令（线程安全）。
        /// </summary>
        public void AddRelation<T>(Entity entity, Entity target) where T : struct
            => AddRelation(entity, RelationType.Create<T>(), target);

        /// <summary>
        /// 写入移除关系命令（线程安全）。 数据区为 2 字节关系类型索引。
        /// </summary>
        public void RemoveRelation(Entity entity, RelationType relationType)
        {
            if (entity.IsEmpty)
                return;

            WriteTypeCommand(EntityCommandType.RemoveRelation, entity, relationType.TypeIndex);
        }

        /// <summary>
        /// 写入移除泛型关系命令（线程安全）。
        /// </summary>
        public void RemoveRelation<T>(Entity entity) where T : struct
            => RemoveRelation(entity, RelationType.Create<T>());

        /// <summary>记录按查询删除命令，匹配范围在回放时确定。</summary>
        public void DestroyEntityForQuery(EntityQuery query)
        {
            if (query.IsEmpty)
                return;
            if (!query.Core.BelongsTo(_storage.Repository))
                throw new ArgumentException("查询不属于当前世界。", nameof(query));

            int dataLength = Unsafe.SizeOf<EntityQueryDesc>() + sizeof(ulong);
            int headerSize = Unsafe.SizeOf<EntityCommandHead>();
            int prefix = headerSize + Unsafe.SizeOf<Entity>();
            var segment = _storage.GetBufferChunk(prefix + dataLength, out int offset);
            var span = segment.Buffer.AsSpan(offset, prefix + dataLength);
            var head = new EntityCommandHead(EntityCommandType.DestroyEntitiesForQuery, checked((ushort)dataLength));
            MemoryMarshal.Write(span, in head);
            MemoryMarshal.Write(span[headerSize..], in Entity.Empty);
            MemoryMarshal.Write(span[prefix..], in query.QueryDesc);
            ulong version = query.SkipUnchangedVersion;
            MemoryMarshal.Write(span[(prefix + Unsafe.SizeOf<EntityQueryDesc>())..], in version);
        }

        #region Write

        /// <summary>
        /// 向当前活动段写入添加关系命令：head + 操作实体 + 2 字节关系类型索引 + 8 字节目标实体。
        /// </summary>
        private void WriteAddRelationCommand(Entity target, ushort relationTypeIndex, Entity relationTarget)
        {
            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int dataLength = 2 + entitySize; // typeIndex + targetEntity
            ushort dataLenByte = (ushort)dataLength;
            int required = headSize + entitySize + dataLength;

            var seg = _storage.GetBufferChunk(required, out int offset);
            var span = seg.Buffer.AsSpan(0, seg.Capacity);
            EntityCommandHead head = new(EntityCommandType.AddRelation, dataLenByte);
            MemoryMarshal.Write(span.Slice(offset, headSize), in head);
            MemoryMarshal.Write(span.Slice(offset + headSize, entitySize), in target);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize, 2), in relationTypeIndex);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize + 2, entitySize), in relationTarget);
        }

        /// <summary>
        /// 向当前活动段写入仅目标 id 的命令（例如 Destroy）。当当前段空间不足时尝试 CAS 替换段并重试。
        /// </summary>
        private void WriteSimpleCommand(EntityCommandType type, Entity target)
        {
            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int required = headSize + entitySize; // head + Entity(id+version)

            var seg = _storage.GetBufferChunk(required, out int offset);

            var span = seg.Buffer.AsSpan(0, seg.Capacity);
            EntityCommandHead head = new(type, 0);
            MemoryMarshal.Write(span.Slice(offset, headSize), in head);
            MemoryMarshal.Write(span.Slice(offset + headSize, entitySize), in target);
        }

        /// <summary>
        /// 向当前活动段写入包含 typeIndex 的命令（例如 RemoveComponent）。
        /// </summary>
        private void WriteTypeCommand(EntityCommandType type, Entity target, ushort typeIndex)
        {
            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int required = headSize + entitySize + 2; // head + entity + typeIndex

            var seg = _storage.GetBufferChunk(required, out int offset);
            var span = seg.Buffer.AsSpan(0, seg.Capacity);
            EntityCommandHead head = new(type, 0);
            MemoryMarshal.Write(span.Slice(offset, headSize), in head);
            MemoryMarshal.Write(span.Slice(offset + headSize, entitySize), in target);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize, 2), in typeIndex);
        }

        private void WriteMaskCommand(EntityCommandType type, Entity entity, ComponentMask componentTypes)
        {
            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int dataLength = Marshal.SizeOf<ComponentMask>();
            ushort dataLenByte = (ushort)dataLength;
            int required = headSize + entitySize + dataLength; // head + entity + mask

            var seg = _storage.GetBufferChunk(required, out int offset);
            var span = seg.Buffer.AsSpan(0, seg.Capacity);
            EntityCommandHead head = new(type, dataLenByte);
            MemoryMarshal.Write(span.Slice(offset, headSize), in head);
            MemoryMarshal.Write(span.Slice(offset + headSize, entitySize), in entity);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize, dataLength), in componentTypes);
        }

        /// <summary>
        /// 向当前活动段写入包含 typeIndex 与数据的命令（例如 AddComponent/SetComponent）。
        /// </summary>
        private void WriteTypeAndDataCommand<T>(EntityCommandType type, Entity target, ushort typeIndex, T value) where T : unmanaged
        {
            int headSize = Marshal.SizeOf<EntityCommandHead>();
            int entitySize = Unsafe.SizeOf<Entity>();
            int dataLength = Unsafe.SizeOf<T>();
            if (dataLength > ushort.MaxValue)
                throw new InvalidOperationException($"组件 {typeof(T).Name} 的大小 {dataLength} 字节超过命令缓冲单条命令上限 {ushort.MaxValue}。");

            ushort dataLenByte = (ushort)dataLength;
            int required = headSize + entitySize + 2 + dataLength; // head + entity + typeIndex + data

            var seg = _storage.GetBufferChunk(required, out int offset);
            var span = seg.Buffer.AsSpan(0, seg.Capacity);
            EntityCommandHead head = new(type, dataLenByte);
            MemoryMarshal.Write(span.Slice(offset, headSize), in head);
            MemoryMarshal.Write(span.Slice(offset + headSize, entitySize), in target);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize, 2), in typeIndex);
            MemoryMarshal.Write(span.Slice(offset + headSize + entitySize + 2, dataLength), in value);
        }

        #endregion Write
    }
}
