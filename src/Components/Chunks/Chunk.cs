using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExtenderApp.ECS;

namespace ExtenderApp.ECS.Components
{
    /// <summary>
    /// 组件数据块（chunk）封装。
    ///
    /// 说明：
    /// - 底层存储为从 <see cref="ArrayPool{T}" /> 租用的 byte 数组，按字节复用、不依赖具体组件类型；
    /// - 通过 Initialize 设置元素的字节大小与可容纳的元素数量（ElementSize / Capacity）；
    /// - 上层可以通过 GetSpan/Read/Write/GetElementRef/CopyTo/Swap 等方法直接读写底层数据;
    /// - 所有读写基于数组首元素引用（<see cref="MemoryMarshal.GetArrayDataReference" />）+ <see cref="Unsafe" /> 操作实现，不对数组做固定（pin），对 GC 友好;
    /// - 设计限制：单个元素最大为 <see cref="MaxElementSize" /> 字节，以便在交换时使用 stackalloc 临时缓冲，避免堆分配；超限在初始化时抛出异常。
    /// - 该类型应通过引用类型使用并避免复制（因此为 class）；释放时把 byte 数组归还给数组池，实现跨块复用。
    /// </summary>
    internal sealed class Chunk : DisposableObject
    {
        /// <summary>
        /// <see cref="ArrayPool{T}.Shared" /> 支持的单数组最大长度（字节）。超过该长度的数组无法从 Shared 租用。
        /// </summary>
        private const int SharedPoolMaxArrayLength = 1024 * 1024;

        /// <summary>
        /// 单元素最大字节数（128）：交换操作使用 stackalloc 临时缓冲，超出该大小会导致栈溢出风险，因此初始化时强制校验。
        /// </summary>
        public const int MaxElementSize = 128;

        /// <summary>
        /// 兜底数组池：用于超过 Shared 上限的大块字节数组（由 <see cref="ArrayPool{T}.Create(int, int)" /> 显式配置上限）。
        /// </summary>
        private static readonly ArrayPool<byte> LargePool = ArrayPool<byte>.Create(maxArrayLength: 8 * 1024 * 1024, maxArraysPerBucket: 32);

        /// <summary>
        /// 从数组池租用的字节数组，承载当前块的全部原始数据。未初始化时为 null。
        /// </summary>
        private byte[] _buffer;

        /// <summary>
        /// 租用 <see cref="_buffer" /> 的数组池实例。归还时必须还回同一池，因此需要记录来源。
        /// </summary>
        private ArrayPool<byte> _pool;

        /// <summary>
        /// 获取或设置初始化的容量（元素数量）。
        /// </summary>
        public int Capacity { get; internal set; }

        /// <summary>
        /// 每个元素的字节大小（由 Initialize 设置）。
        /// </summary>
        public int ElementSize { get; private set; }

        /// <summary>
        /// 构造函数：不立即租用数组。 Initialize 之后请调用 Read/Write/CopyTo/Swap 等方法来访问存储。
        /// </summary>
        public Chunk()
        {
            _buffer = null!;
            _pool = null!;
            Capacity = 0;
            ElementSize = 0;
        }

        /// <summary>
        /// 初始化块以容纳指定数量的 T1 型元素。 注意：T1 不需要是 unmanaged 编译时限定，但应保证其实际布局大小等于 ElementSize 的期望。 Initialize 仅检查并设置 ElementSize/Capacity，并（重新）租用底层数组。
        /// </summary>
        /// <typeparam name="T">元素类型（建议为值类型、大小确定的 struct）。</typeparam>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Initialize<T>()
        {
            ThrowIfDisposed();

            int elementSize = Unsafe.SizeOf<T>();
            if (elementSize > MaxElementSize)
                throw new InvalidOperationException($"组件 {typeof(T).Name} 大小为 {elementSize} 字节，超过单元素上限 {MaxElementSize} 字节。");

            ElementSize = elementSize;
            long byteLength = (long)Capacity * ElementSize;

            // 重复初始化防护：先归还旧数组，避免泄漏。
            if (_buffer != null)
                ReturnBuffer();

            var pool = byteLength <= SharedPoolMaxArrayLength ? ArrayPool<byte>.Shared : LargePool;
            _buffer = pool.Rent(checked((int)byteLength));
            _pool = pool;

            // 为了保证没有脏数据，初始化时将使用区清零（数组池租用不保证清零）。
            _buffer.AsSpan(0, (int)byteLength).Clear();
        }

        #region Operations

        /// <summary>
        /// 将值按类型写入指定索引位置（包含边界与初始化检查）。 上层应确保传入的 T1 实例大小与初始化时的 ElementSize 匹配（否则可能导致语义错误）。
        /// </summary>
        /// <typeparam name="T">要写入的类型（值类型）。</typeparam>
        /// <param name="index">元素索引（0 基）。</param>
        /// <param name="value">要写入的值引用。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write<T>(int index, in T value)
        {
            ref T dest = ref GetElementRef<T>(index);
            dest = value;
        }

        /// <summary>
        /// 不做边界/初始化检查的写入版本，适合在已确保安全的内部热路径使用。 直接在底层数组上写入未对齐的结构体字节。
        /// </summary>
        /// <typeparam name="T">要写入的类型。</typeparam>
        /// <param name="index">元素索引（0 基）。</param>
        /// <param name="value">要写入的值引用。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUnsafe<T>(int index, in T value)
        {
            ref byte p = ref GetElementRefUnchecked(index);
            Unsafe.WriteUnaligned(ref p, value);
        }

        /// <summary>
        /// 读取指定索引的值（含检查）。
        /// </summary>
        /// <typeparam name="T">要读取的类型。</typeparam>
        /// <param name="index">元素索引（0 基）。</param>
        /// <returns>读取的值实例。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Read<T>(int index)
        {
            return GetElementRef<T>(index);
        }

        /// <summary>
        /// 不做边界/初始化检查的读取版本，适合在已确保安全的内部热路径使用。 直接从底层数组按字节读取未对齐的数据并转换为目标类型。
        /// </summary>
        /// <typeparam name="T">要读取的类型。</typeparam>
        /// <param name="index">元素索引（0 基）。</param>
        /// <returns>读取的值实例。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T ReadUnsafe<T>(int index)
        {
            ref byte p = ref GetElementRefUnchecked(index);
            return Unsafe.ReadUnaligned<T>(ref p);
        }

        /// <summary>
        /// 获取指定索引处元素的引用（包含边界与初始化检查）。 返回对数组中元素的 `ref`，可用于在不产生拷贝的情况下直接读取或写入该元素。 注意：在持有返回的引用期间，不要执行会改变底层数组的结构性操作（例如释放或重新初始化 chunk），否则会导致悬空引用或未定义行为。
        /// </summary>
        /// <typeparam name="T">元素类型。</typeparam>
        /// <param name="index">元素索引（0-based）。</param>
        /// <returns>指向元素的引用（ref T1）。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T GetElementRef<T>(int index)
        {
            ThrowIfDisposed();
            EnsureInitialized();
            EnsureIndexInRange(index);
            return ref Unsafe.As<byte, T>(ref GetElementRefUnchecked(index));
        }

        /// <summary>
        /// 在不进行边界和初始化检查的情况下返回指定索引处元素的引用（用于内部热路径以提高性能）。 该方法直接将底层字节视为目标类型并返回其引用，调用方必须确保 `index` 在有效范围内且 `ElementSize` 与目标类型匹配。 严格禁止在持有此引用期间对 chunk 进行释放、归还或任何可能移动/重分配底层数组的操作。
        /// </summary>
        /// <typeparam name="T">元素类型。</typeparam>
        /// <param name="index">元素索引（0-based）。</param>
        /// <returns>指向元素的引用（ref T1），基于未检查的字节视图。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T ReadUnsafeRef<T>(int index)
        {
            return ref Unsafe.As<byte, T>(ref GetElementRefUnchecked(index));
        }

        /// <summary>
        /// 将 srcIndex 的字节数据复制到 dstIndex（字节级复制），包含检查。 该操作直接调用内存拷贝，不在堆上分配临时缓冲。
        /// </summary>
        /// <param name="srcIndex">源索引。</param>
        /// <param name="dstIndex">目标索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyTo(int srcIndex, int dstIndex)
        {
            EnsureInitialized();
            EnsureIndexInRange(srcIndex);
            EnsureIndexInRange(dstIndex);

            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)ElementSize);
        }

        /// <summary>
        /// 将从 srcIndex 开始的 srcCount 个元素复制到以 dstIndex 开始的目标范围（同一 chunk 内部复制），包含边界检查。
        /// </summary>
        /// <param name="srcIndex">源起始索引。</param>
        /// <param name="srcCount">要复制的元素数量。</param>
        /// <param name="dstIndex">目标起始索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyTo(int srcIndex, int srcCount, int dstIndex)
        {
            EnsureInitialized();
            EnsureIndexInRange(srcIndex);
            EnsureIndexInRange(dstIndex);
            if (srcIndex + srcCount > Capacity || dstIndex + srcCount > Capacity)
                throw new IndexOutOfRangeException("复制范围超出容量。");

            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)(srcCount * ElementSize));
        }

        /// <summary>
        /// 将从 srcIndex 开始的 srcCount 个元素复制到目标 chunk 的指定位置（跨 chunk 复制），包含类型大小与范围检查。
        /// </summary>
        /// <param name="srcIndex">源起始索引（在当前 chunk 中）。</param>
        /// <param name="srcCount">源元素数量。</param>
        /// <param name="dstChunk">目标 chunk 实例。</param>
        /// <param name="dstIndex">目标起始索引（在目标 chunk 中）。</param>
        /// <param name="dstCount">目标 chunk 中可用的目标槽数（用于边界检查）。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyTo(int srcIndex, int srcCount, Chunk dstChunk, int dstIndex, int dstCount)
        {
            EnsureInitialized();
            if (dstChunk.ElementSize != ElementSize)
                throw new InvalidOperationException("目标块的元素大小与源块不匹配。");

            EnsureIndexInRange(srcIndex);
            dstChunk.EnsureIndexInRange(dstIndex);
            if (srcIndex + srcCount > Capacity || dstIndex + dstCount > dstChunk.Capacity)
                throw new IndexOutOfRangeException("复制范围超出容量。");

            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref dstChunk.GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)(srcCount * ElementSize));
        }

        /// <summary>
        /// 不做检查的字节复制版本，直接拷贝 srcIndex 到 dstIndex（同一 chunk 内部）。 适用于已知安全的内部热路径以减少检查开销。
        /// </summary>
        /// <param name="srcIndex">源索引。</param>
        /// <param name="dstIndex">目标索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyToUnsafe(int srcIndex, int dstIndex)
        {
            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)ElementSize);
        }

        /// <summary>
        /// 不做检查的字节复制版本（同一 chunk 内部），复制 srcCount 个元素到 dstIndex 开始的位置。 适用于已知安全的内部热路径以减少检查开销。
        /// </summary>
        /// <param name="srcIndex">源起始索引。</param>
        /// <param name="srcCount">要复制的元素数量。</param>
        /// <param name="dstIndex">目标起始索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyToUnsafe(int srcIndex, int srcCount, int dstIndex)
        {
            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)(srcCount * ElementSize));
        }

        /// <summary>
        /// 不做检查的跨 chunk 字节复制版本，将 srcCount 个元素从当前 chunk 的 srcIndex 复制到 dstChunk 的 dstIndex。 适用于已知安全的内部热路径以减少检查开销，但必须保证目标 chunk 的 ElementSize 与当前一致。
        /// </summary>
        /// <param name="srcIndex">源起始索引（当前 chunk）。</param>
        /// <param name="srcCount">要复制的元素数量。</param>
        /// <param name="dstChunk">目标 chunk 实例。</param>
        /// <param name="dstIndex">目标起始索引（目标 chunk）。</param>
        /// <param name="dstCount">目标可用槽数量（未检查，仅用于语义对齐）。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopyToUnsafe(int srcIndex, int srcCount, Chunk dstChunk, int dstIndex, int dstCount)
        {
            ref byte src = ref GetElementRefUnchecked(srcIndex);
            ref byte dst = ref dstChunk.GetElementRefUnchecked(dstIndex);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)(srcCount * ElementSize));
        }

        /// <summary>
        /// 交换 left 与 right 两个槽的字节数据（含检查）。 为避免堆分配，使用 stackalloc 临时缓冲；因此单元素大小必须不超过 MaxElementSize。
        /// </summary>
        /// <param name="left">左索引。</param>
        /// <param name="right">右索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Swap(int left, int right)
        {
            if (left == right)
                return true;

            EnsureInitialized();
            EnsureIndexInRange(left);
            EnsureIndexInRange(right);

            // ElementSize <= MaxElementSize (128) -> 总是可以使用 stackalloc，不产生堆分配
            Span<byte> tmp = stackalloc byte[ElementSize];
            ref byte t = ref MemoryMarshal.GetReference(tmp);
            ref byte a = ref GetElementRefUnchecked(left);
            ref byte b = ref GetElementRefUnchecked(right);

            Unsafe.CopyBlockUnaligned(ref t, ref a, (uint)ElementSize);
            Unsafe.CopyBlockUnaligned(ref a, ref b, (uint)ElementSize);
            Unsafe.CopyBlockUnaligned(ref b, ref t, (uint)ElementSize);

            return true;
        }

        /// <summary>
        /// 非检查版本的交换，用于已知安全的内部路径以获得更少的检查开销。 该方法使用一个固定大小的 stackalloc 缓冲区（ElementSize）并复制实际 ElementSize 的字节。
        /// </summary>
        /// <param name="left">左索引。</param>
        /// <param name="right">右索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool SwapUnsafe(int left, int right)
        {
            if (left == right) return true;

            Span<byte> tmp = stackalloc byte[ElementSize];
            ref byte t = ref MemoryMarshal.GetReference(tmp);
            ref byte a = ref GetElementRefUnchecked(left);
            ref byte b = ref GetElementRefUnchecked(right);

            Unsafe.CopyBlockUnaligned(ref t, ref a, (uint)ElementSize);
            Unsafe.CopyBlockUnaligned(ref a, ref b, (uint)ElementSize);
            Unsafe.CopyBlockUnaligned(ref b, ref t, (uint)ElementSize);
            return true;
        }

        #endregion Operations

        #region Get

        /// <summary>
        /// 获取指定类型的 Span&lt;T1&gt; 覆盖整个已初始化容量。 返回的 Span 长度为 Capacity。
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <returns>覆盖整个块的 Span&lt;T1&gt;。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<T> GetSpan<T>()
        {
            ThrowIfDisposed();
            EnsureInitialized();
            return MemoryMarshal.CreateSpan(ref Unsafe.As<byte, T>(ref MemoryMarshal.GetArrayDataReference(_buffer)), Capacity);
        }

        /// <summary>
        /// 获取指定类型的 Span&lt;T1&gt; 的非检查版本，适合在已知安全的内部路径使用以获得更少的检查开销。
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <returns>覆盖整个块的 Span&lt;T1&gt;（不做初始化检查）。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<T> GetSpanUnsafe<T>()
        {
            return MemoryMarshal.CreateSpan(ref Unsafe.As<byte, T>(ref MemoryMarshal.GetArrayDataReference(_buffer)), Capacity);
        }

        #endregion Get

        #region Ensure

        /// <summary>
        /// 确保当前 chunk 已租用数组且已通过 Initialize 初始化 ElementSize 与 Capacity，否则抛出异常。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EnsureInitialized()
        {
            if (_buffer == null)
                throw new InvalidOperationException("chunk 未分配底层数组或已释放。请先使用构造函数创建块并调用 Initialize 设置元素大小与容量。");

            if (ElementSize == 0 || Capacity == 0)
                throw new InvalidOperationException("chunk 未初始化元素大小或容量。请先调用 Initialize。");
        }

        /// <summary>
        /// 确保给定索引在已初始化的容量范围 [0, Capacity) 内，否则抛出 IndexOutOfRangeException。
        /// </summary>
        /// <param name="index">要检查的元素索引。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EnsureIndexInRange(int index)
        {
            if (index < 0 || index >= Capacity)
                throw new IndexOutOfRangeException(nameof(index));
        }

        #endregion Ensure

        /// <summary>
        /// 获取指定元素在底层数组中的字节引用（不做任何检查）。 仅在已确认初始化和索引合法的内部热路径使用。
        /// </summary>
        /// <param name="index">元素索引（0 基）。</param>
        /// <returns>该元素起始字节的引用。</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ref byte GetElementRefUnchecked(int index)
            => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), index * ElementSize);

        /// <summary>
        /// 将外部源数据（字节视图）复制到当前块指定元素的起始位置。 该方法直接调用内存拷贝，不在堆上分配临时缓冲。
        /// </summary>
        /// <param name="offset">目标元素偏移（元素索引）。</param>
        /// <param name="source">源字节数据。</param>
        /// <param name="count">要复制的字节数（不得超过 source 长度）。</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CopiedUnsafe(int offset, scoped ReadOnlySpan<byte> source, int count)
        {
            if (count > source.Length)
                throw new ArgumentException("源数据长度不足。", nameof(source));

            ref byte dst = ref GetElementRefUnchecked(offset);
            ref byte src = ref MemoryMarshal.GetReference(source);
            Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)count);
        }

        public override string ToString() => $"chunk: Capacity={Capacity}, ElementSize={ElementSize}, IsDisposed={IsDisposed}";

        /// <summary>
        /// 释放底层字节数组：将其归还给租用它的数组池，以便后续 chunk 复用。
        /// </summary>
        protected override void DisposeUnmanagedResources()
        {
            ReturnBuffer();

            ElementSize = 0;
            base.DisposeUnmanagedResources();
        }

        /// <summary>
        /// 把当前持有的字节数组归还给对应的数组池并清理引用。 未租用数组或已归还时不做任何操作。
        /// </summary>
        private void ReturnBuffer()
        {
            if (_buffer == null)
                return;

            _pool.Return(_buffer);
            _buffer = null!;
            _pool = null!;
        }
    }
}
