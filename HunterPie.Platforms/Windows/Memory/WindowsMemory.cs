using HunterPie.Core.Domain.Memory;
using HunterPie.Platforms.Windows.Api.Kernel;
using System.Buffers;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace HunterPie.Platforms.Windows.Memory;

/// <summary>
/// Strictly read-only, low-allocation Windows memory reader with an O(1) direct-mapped 4 KB OS page cache.
/// Designed for minimal ReadProcessMemory syscalls, zero Task.Run overhead, and anti-ban read-only guarantees.
/// </summary>
internal unsafe class WindowsMemory : IMemoryAsync
{
    internal const int PageSize = 4096;
    private const int PageSlotCount = 128; // 512 KB total fixed pool
    private const int PageSlotMask = PageSlotCount - 1;
    private const long PageCacheTtlMs = 20;
    private const ulong MinValidAddress = 0x10000UL;
    private const int MaxStackAllocBytes = 2048;

    private struct PageSlot
    {
        public nint PageAddress;
        public uint Generation;
        public long TimestampMs;
        public int ValidBytes;
    }

    private readonly nint _handle;
    private readonly ArrayPool<byte> _bufferPool = ArrayPool<byte>.Shared;
    private readonly byte[] _pagePool = new byte[PageSlotCount * PageSize];
    private readonly PageSlot[] _pageSlots = new PageSlot[PageSlotCount];
    private readonly object _pageLock = new();
    private uint _generation = 1;

    private long _cacheHits;
    private long _cacheMisses;
    private long _directReads;

    public long CacheHits => Volatile.Read(ref _cacheHits);
    public long CacheMisses => Volatile.Read(ref _cacheMisses);
    public long DirectReads => Volatile.Read(ref _directReads);

    public WindowsMemory(IntPtr handle)
    {
        _handle = handle;
    }

    /// <summary>
    /// O(1) invalidation called at the start of every scan tick so sibling reads within the same tick
    /// share cached 4 KB OS pages while consecutive ticks always observe fresh memory.
    /// </summary>
    public void InvalidateCache() => Interlocked.Increment(ref _generation);

    public Task<string> ReadAsync(IntPtr address, int length, Encoding? encoding = null)
    {
        if (length <= 0 || !IsValidAddress(address))
            return Task.FromResult(string.Empty);

        Encoding enc = encoding ?? Encoding.UTF8;

        if (length <= MaxStackAllocBytes)
        {
            Span<byte> stackBuf = stackalloc byte[length];
            if (!TryReadBytes(address, stackBuf))
                return Task.FromResult(string.Empty);

            return Task.FromResult(DecodeNullTerminated(stackBuf, enc));
        }

        byte[] rented = _bufferPool.Rent(length);
        try
        {
            Span<byte> span = rented.AsSpan(0, length);
            if (!TryReadBytes(address, span))
                return Task.FromResult(string.Empty);

            return Task.FromResult(DecodeNullTerminated(span, enc));
        }
        finally
        {
            _bufferPool.Return(rented, clearArray: false);
        }
    }

    public Task<T> ReadAsync<T>(IntPtr address) where T : struct
    {
        if (!IsValidAddress(address))
            return Task.FromResult(default(T));

        if (StructBlitInfo<T>.CanFastBlit)
        {
            int size = StructBlitInfo<T>.Size;
            Span<byte> buffer = size <= MaxStackAllocBytes
                ? stackalloc byte[size]
                : new byte[size];

            if (!TryReadBytes(address, buffer))
                return Task.FromResult(default(T));

            return Task.FromResult(Unsafe.ReadUnaligned<T>(ref MemoryMarshal.GetReference(buffer)));
        }

        return Task.FromResult(ReadMarshaledSingle<T>(address));
    }

    public Task<T[]> ReadAsync<T>(IntPtr address, int count) where T : struct
    {
        if (count <= 0 || !IsValidAddress(address))
            return Task.FromResult(Array.Empty<T>());

        if (StructBlitInfo<T>.CanFastBlit)
        {
            var result = new T[count];
            Span<byte> destBytes = MemoryMarshal.AsBytes(result.AsSpan());
            if (!TryReadBytes(address, destBytes))
                return Task.FromResult(result);

            return Task.FromResult(result);
        }

        return Task.FromResult(ReadMarshaledArray<T>(address, count));
    }

    public Task<IntPtr> ReadAsync(IntPtr address, int[] offsets)
    {
        if (!IsValidAddress(address))
            return Task.FromResult(IntPtr.Zero);

        foreach (int offset in offsets)
        {
            IntPtr nextAddress = ReadPointerSync(address);

            if (!IsValidAddress(nextAddress))
                return Task.FromResult(IntPtr.Zero);

            address = nextAddress + offset;
        }

        return Task.FromResult(address);
    }

    public Task<IntPtr> ReadPtrAsync(IntPtr address, int[] offsets)
    {
        if (!IsValidAddress(address))
            return Task.FromResult(IntPtr.Zero);

        foreach (int offset in offsets)
        {
            IntPtr newAddress = address + offset;
            IntPtr nextAddress = ReadPointerSync(newAddress);

            if (!IsValidAddress(nextAddress))
                return Task.FromResult(IntPtr.Zero);

            address = nextAddress;
        }

        return Task.FromResult(address);
    }

    public Task<T> DerefAsync<T>(IntPtr address, int[] offsets) where T : struct
    {
        IntPtr valuePtr = ReadAsync(address, offsets).Result;

        if (!IsValidAddress(valuePtr))
            return Task.FromResult(default(T));

        return ReadAsync<T>(valuePtr);
    }

    public Task<T> DerefPtrAsync<T>(IntPtr address, int[] offsets) where T : struct
    {
        IntPtr valuePtr = ReadPtrAsync(address, offsets).Result;

        if (!IsValidAddress(valuePtr))
            return Task.FromResult(default(T));

        return ReadAsync<T>(valuePtr);
    }

    public Task WriteAsync<T>(IntPtr address, T[] data) where T : struct =>
        throw new NotSupportedException("HunterPie.Lite operates in strict read-only mode. Writing process memory is disabled.");

    public Task InjectAsmAsync(IntPtr address, byte[] asm) =>
        throw new NotSupportedException("HunterPie.Lite operates in strict read-only mode. Assembly injection is disabled.");

    public Task InjectAsync(string dll) =>
        throw new NotSupportedException("HunterPie.Lite operates in strict read-only mode. DLL injection is disabled.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private IntPtr ReadPointerSync(IntPtr address)
    {
        Span<byte> buf = stackalloc byte[sizeof(nint)];
        if (!TryReadBytes(address, buf))
            return IntPtr.Zero;

        return Unsafe.ReadUnaligned<IntPtr>(ref MemoryMarshal.GetReference(buf));
    }

    private T ReadMarshaledSingle<T>(IntPtr address) where T : struct
    {
        int size = StructBlitInfo<T>.MarshalSize;
        if (size <= 0)
            return default;

        if (size <= MaxStackAllocBytes)
        {
            Span<byte> stackBuf = stackalloc byte[size];
            if (!TryReadBytes(address, stackBuf))
                return default;

            fixed (byte* ptr = stackBuf)
                return Marshal.PtrToStructure<T>((nint)ptr);
        }

        byte[] rented = _bufferPool.Rent(size);
        try
        {
            Span<byte> span = rented.AsSpan(0, size);
            if (!TryReadBytes(address, span))
                return default;

            fixed (byte* ptr = rented)
                return Marshal.PtrToStructure<T>((nint)ptr);
        }
        finally
        {
            _bufferPool.Return(rented, clearArray: false);
        }
    }

    private T[] ReadMarshaledArray<T>(IntPtr address, int count) where T : struct
    {
        int elementSize = StructBlitInfo<T>.MarshalSize;
        int totalBytes = elementSize * count;
        if (totalBytes <= 0)
            return Array.Empty<T>();

        var result = new T[count];
        byte[] rented = _bufferPool.Rent(totalBytes);
        try
        {
            Span<byte> span = rented.AsSpan(0, totalBytes);
            if (!TryReadBytes(address, span))
                return result;

            fixed (byte* basePtr = rented)
            {
                for (int i = 0; i < count; i++)
                    result[i] = Marshal.PtrToStructure<T>((nint)(basePtr + (i * elementSize)));
            }

            return result;
        }
        finally
        {
            _bufferPool.Return(rented, clearArray: false);
        }
    }

    protected virtual long GetTimestampMs() => Environment.TickCount64;

    protected virtual bool ReadRaw(IntPtr address, Span<byte> destination, out int bytesRead)
    {
        if (_handle == IntPtr.Zero || destination.IsEmpty)
        {
            bytesRead = 0;
            return false;
        }

        fixed (byte* destPtr = destination)
        {
            bool ok = Kernel32.ReadProcessMemory(
                hProcess: _handle,
                lpBaseAddress: address,
                lpBuffer: destPtr,
                dwSize: (nuint)destination.Length,
                lpNumberOfBytesRead: out nuint read
            );

            bytesRead = (int)read;
            return ok && bytesRead > 0;
        }
    }

    private bool TryReadBytes(IntPtr address, Span<byte> destination)
    {
        if (destination.IsEmpty)
            return true;

        if (!IsValidAddress(address))
            return false;

        ulong addrVal = (ulong)address;
        nint pageAddr = (nint)(addrVal & ~0xFFFUL);
        int offsetInPage = (int)(addrVal & 0xFFFUL);

        if (offsetInPage + destination.Length <= PageSize)
        {
            int slotIndex = (int)(((ulong)pageAddr >> 12) & PageSlotMask);
            int poolOffset = slotIndex * PageSize;
            uint currentGen = Volatile.Read(ref _generation);
            long nowMs = GetTimestampMs();

            lock (_pageLock)
            {
                ref PageSlot slot = ref _pageSlots[slotIndex];
                if (slot.PageAddress == pageAddr
                    && slot.Generation == currentGen
                    && (nowMs - slot.TimestampMs) <= PageCacheTtlMs
                    && offsetInPage + destination.Length <= slot.ValidBytes)
                {
                    _pagePool.AsSpan(poolOffset + offsetInPage, destination.Length).CopyTo(destination);
                    Interlocked.Increment(ref _cacheHits);
                    return true;
                }

                Span<byte> pageSlice = _pagePool.AsSpan(poolOffset, PageSize);
                if (ReadRaw(pageAddr, pageSlice, out int pageBytesRead) && pageBytesRead >= offsetInPage + destination.Length)
                {
                    slot.PageAddress = pageAddr;
                    slot.Generation = currentGen;
                    slot.TimestampMs = nowMs;
                    slot.ValidBytes = pageBytesRead;
                    pageSlice.Slice(offsetInPage, destination.Length).CopyTo(destination);
                    Interlocked.Increment(ref _cacheMisses);
                    return true;
                }
            }
        }

        Interlocked.Increment(ref _directReads);
        return ReadRaw(address, destination, out int directBytesRead) && directBytesRead >= destination.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidAddress(IntPtr address) => (ulong)address >= MinValidAddress;

    private static string DecodeNullTerminated(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        string raw = encoding.GetString(bytes);
        int nullCharIndex = raw.IndexOf('\0');
        return nullCharIndex < 0 ? raw : raw[..nullCharIndex];
    }

    private static class StructBlitInfo<T> where T : struct
    {
        public static readonly int Size = Unsafe.SizeOf<T>();
        public static readonly int MarshalSize = Marshal.SizeOf<T>();
        public static readonly bool CanFastBlit = ComputeCanFastBlit(typeof(T)) && Size == MarshalSize;

        private static bool ComputeCanFastBlit(Type type)
        {
            if (type.IsEnum)
                return ComputeCanFastBlit(Enum.GetUnderlyingType(type));

            if (type.IsPrimitive)
                return type != typeof(bool) && type != typeof(char);

            if (!type.IsValueType || type.IsAutoLayout || RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                return false;

            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (field.GetCustomAttribute<MarshalAsAttribute>() is not null)
                    return false;

                Type fieldType = field.FieldType;
                if (fieldType.IsEnum)
                    fieldType = Enum.GetUnderlyingType(fieldType);

                if (fieldType == typeof(bool) || fieldType == typeof(char))
                    return false;

                if (!fieldType.IsPrimitive && !ComputeCanFastBlit(fieldType))
                    return false;
            }

            return true;
        }
    }
}
