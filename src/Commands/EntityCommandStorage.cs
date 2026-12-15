using ExtenderApp.ECS.Archetypes;

namespace ExtenderApp.ECS.Commands
{
    /// <summary>支持并行记录命令。所有写入方结束后，由世界线程接管一批已记录的命令。</summary>
    internal sealed class EntityCommandStorage : IDisposable
    {
        private const int DefaultSegmentSize = 16 * 1024;
        private readonly List<CommandBufferChunk> _sealed = new();
        private readonly Lock _rotation = new();
        private CommandBufferChunk? _current;
        private long _virtualSequence;
        private bool _disposed;

        /// <summary>用于校验按查询销毁命令所属的世界。</summary>
        internal ArchetypeRepository Repository { get; }

        /// <summary>创建指定世界的命令存储。</summary>
        internal EntityCommandStorage(ArchetypeRepository repository) => Repository = repository;

        /// <summary>分配在当前世界中唯一的虚拟句柄，回放换批时仍然保持唯一。</summary>
        internal Entity AllocateVirtualEntity()
        {
            long serial = Interlocked.Increment(ref _virtualSequence) - 1;
            if (serial < 0)
                throw new InvalidOperationException("虚拟实体编号已耗尽。");
            return new Entity(~(int)(serial & int.MaxValue), (uint)(serial >> 31));
        }

        /// <summary>为一条完整的命令保留连续写入空间。</summary>
        internal CommandBufferChunk GetBufferChunk(int size, out int offset)
        {
            while (true)
            {
                var current = Volatile.Read(ref _current);
                if (current is not null && current.TryReserve(size, out offset))
                    return current;

                lock (_rotation)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (!ReferenceEquals(current, _current))
                        continue;
                    var next = new CommandBufferChunk(Math.Max(DefaultSegmentSize, size));
                    if (current is not null)
                        _sealed.Add(current);
                    Volatile.Write(ref _current, next);
                }
            }
        }

        /// <summary>将当前批次按记录顺序交给回放器，后续写入属于下一批。</summary>
        internal void TakeBatch(List<CommandBufferChunk> batch)
        {
            if (_current is null || _current.UsedBytes == 0)
                return;
            batch.AddRange(_sealed);
            _sealed.Clear();
            batch.Add(_current);
            _current = null;
        }

        /// <summary>释放已消费或已放弃的批次，保留一个写入段用于下次记录。</summary>
        internal void ReleaseBatch(List<CommandBufferChunk> batch)
        {
            foreach (var chunk in batch)
            {
                if (_current is null && !_disposed)
                {
                    chunk.ResetCursor();
                    _current = chunk;
                }
                else
                    chunk.Dispose();
            }
            batch.Clear();
        }

        /// <summary>归还未回放的命令段并停止接收命令。</summary>
        public void Dispose()
        {
            _disposed = true;
            _current?.Dispose();
            _current = null;
            foreach (var chunk in _sealed)
                chunk.Dispose();
            _sealed.Clear();
        }
    }
}
