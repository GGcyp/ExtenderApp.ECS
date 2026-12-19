using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExtenderApp.ECS.Entities;
using ExtenderApp.ECS.Queries;

namespace ExtenderApp.ECS.Commands
{
    /// <summary>按记录顺序回放当前批次。虚拟句柄只在本批次内有效。</summary>
    internal sealed class EntityCommandReader
    {
        private readonly World _world;
        private readonly List<CommandBufferChunk> _batch = new();
        private readonly Dictionary<Entity, Entity> _resolved = new();
        /// <summary>当前批次是否仍在回放。</summary>
        internal bool IsPlaying { get; private set; }

        /// <summary>绑定要回放命令的世界。</summary>
        internal EntityCommandReader(World world) => _world = world;

        /// <summary>执行已记录的命令。异常时保留已执行的修改和回调新写入的命令，丢弃本批剩余命令。</summary>
        internal void ReadCommands()
        {
            if (IsPlaying)
                throw new InvalidOperationException("禁止在命令回放期间再次回放。");
            IsPlaying = true;
            try
            {
                _world.ECStorage.TakeBatch(_batch);
                foreach (var chunk in _batch)
                    ParseChunk(chunk.Buffer.AsSpan(0, chunk.UsedBytes));
            }
            finally
            {
                _resolved.Clear();
                _world.ECStorage.ReleaseBatch(_batch);
                IsPlaying = false;
            }
        }

        private static T Read<T>(ref ReadOnlySpan<byte> data) where T : unmanaged
        {
            var value = MemoryMarshal.Read<T>(data);
            data = data[Unsafe.SizeOf<T>()..];
            return value;
        }

        private bool Resolve(ref Entity entity)
        {
            if (entity.IsVirtual && !_resolved.TryGetValue(entity, out entity))
                return false;
            return _world.IsAlive(entity);
        }

        private void ParseChunk(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                var head = Read<EntityCommandHead>(ref data);
                var entity = Read<Entity>(ref data);
                switch (head.Type)
                {
                    case EntityCommandType.CreateEntity:
                        _resolved.Add(entity, _world.CreateEntity());
                        break;
                    case EntityCommandType.DestroyEntity:
                        if (Resolve(ref entity))
                            _world.DestroyEntity(entity);
                        break;
                    case EntityCommandType.RemoveComponent:
                    {
                        var type = ComponentType.GetCommandType(Read<ushort>(ref data));
                        if (Resolve(ref entity))
                            _world.EManager.RemoveComponent(_world, entity, type);
                        break;
                    }
                    case EntityCommandType.AddComponent:
                    case EntityCommandType.SetComponent:
                    {
                        var type = ComponentType.GetCommandType(Read<ushort>(ref data));
                        var value = data[..head.DataLength];
                        data = data[head.DataLength..];
                        if (Resolve(ref entity))
                            _world.EManager.WriteComponent(_world, entity, type, value);
                        break;
                    }
                    case EntityCommandType.ModifyComponent:
                    {
                        var mask = Read<ComponentMask>(ref data);
                        if (Resolve(ref entity))
                            _world.EManager.ChangeMask(_world, entity, mask);
                        break;
                    }
                    case EntityCommandType.AddRelation:
                    {
                        var type = RelationType.GetCommandType(Read<ushort>(ref data));
                        var target = Read<Entity>(ref data);
                        if (Resolve(ref entity) && Resolve(ref target))
                            _world.EManager.SetRelation(_world, entity, type, target);
                        break;
                    }
                    case EntityCommandType.RemoveRelation:
                    {
                        var type = RelationType.GetCommandType(Read<ushort>(ref data));
                        if (Resolve(ref entity))
                            _world.EManager.RemoveRelation(_world, entity, type);
                        break;
                    }
                    case EntityCommandType.DestroyEntitiesForQuery:
                    {
                        var desc = Read<EntityQueryDesc>(ref data);
                        ulong version = Read<ulong>(ref data);
                        _world.DestroyEntitiesForQuery(new EntityQuery(_world.EQManager.GetOrCreateCore(desc), version));
                        break;
                    }
                    default:
                        throw new InvalidOperationException($"未知的实体命令类型 {head.Type}。");
                }
            }
        }
    }
}
