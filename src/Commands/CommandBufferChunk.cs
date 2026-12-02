using System.Buffers;
using ExtenderApp.ECS;

namespace ExtenderApp.ECS.Commands
{
    /// <summary>
    /// 段数据结构：持有从数组池租用的字节数组并维护原子游标。
    /// </summary>
    internal sealed class CommandBufferChunk : DisposableObject
    {
        /// <summary>
        /// 段字节缓冲区（从 <see cref="ArrayPool{T}.Shared" /> 租用，实际长度可能大于 <see cref="Capacity" />）。
        /// </summary>
        public byte[] Buffer;

        /// <summary>
        /// 段容量（字节）。
        /// </summary>
        public readonly int Capacity;

        /// <summary>
        /// 当前已使用字节数（游标），通过原子操作更新以支持并发写入。
        /// </summary>
        private int _cursor;

        /// <summary>
        /// 当前已写入字节数。 使用 volatile 读取以确保与写入方的可见性。
        /// </summary>
        public int UsedBytes => Volatile.Read(ref _cursor);

        public CommandBufferChunk(int capacity)
        {
            Capacity = capacity;
            Buffer = ArrayPool<byte>.Shared.Rent(capacity);
            _cursor = 0;
        }

        public bool TryReserve(int size, out int offset)
        {
            offset = -1;
            while (true)
            {
                int old = Volatile.Read(ref _cursor);
                int desired = old + size;
                if (desired > Capacity)
                    return false;

                if (Interlocked.CompareExchange(ref _cursor, desired, old) == old)
                {
                    offset = old;
                    return true;
                }
            }
        }

        public void ResetCursor() => Interlocked.Exchange(ref _cursor, 0);

        protected override void DisposeManagedResources()
        {
            if (Buffer != null)
            {
                ArrayPool<byte>.Shared.Return(Buffer);
                Buffer = null!;
            }

            base.DisposeManagedResources();
        }
    }
}
