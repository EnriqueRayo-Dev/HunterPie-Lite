using HunterPie.Platforms.Windows.Api.Kernel;
using HunterPie.Platforms.Windows.Memory;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Runtime.InteropServices;
using System.Text;

namespace HunterPie.Lite.Tests;

[TestClass]
public sealed class WindowsMemoryTests
{
    private sealed class FakeWindowsMemory : WindowsMemory
    {
        private readonly Dictionary<nint, byte[]> _pages = new();
        public int RawReadCalls { get; private set; }
        public long FakeNowMs { get; set; } = 1000;

        public FakeWindowsMemory() : base(new IntPtr(1)) { }

        protected override long GetTimestampMs() => FakeNowMs;

        public void MapPage(nint alignedPageAddr, byte[] data)
        {
            Assert.AreEqual(0L, (long)alignedPageAddr & 0xFFFL, "Page address must be 4 KB aligned");
            Assert.AreEqual(PageSize, data.Length);
            _pages[alignedPageAddr] = data;
        }

        protected override bool ReadRaw(IntPtr address, Span<byte> destination, out int bytesRead)
        {
            RawReadCalls++;
            bytesRead = 0;

            ulong cur = (ulong)address;
            int remaining = destination.Length;
            int dstOffset = 0;

            while (remaining > 0)
            {
                nint pageAddr = (nint)(cur & ~0xFFFUL);
                int inPageOffset = (int)(cur & 0xFFFUL);
                if (!_pages.TryGetValue(pageAddr, out byte[]? page))
                    return bytesRead > 0;

                int copyLen = Math.Min(remaining, PageSize - inPageOffset);
                page.AsSpan(inPageOffset, copyLen).CopyTo(destination.Slice(dstOffset, copyLen));

                cur += (ulong)copyLen;
                dstOffset += copyLen;
                bytesRead += copyLen;
                remaining -= copyLen;
            }

            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlittableSample
    {
        public int Id;
        public float Health;
        public float MaxHealth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MarshaledSample
    {
        [MarshalAs(UnmanagedType.I1)]
        public bool IsEnabled;
        public int Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public int[] Slots;
    }

    [TestMethod]
    public void OpenProcessAccessFlags_AreStrictlyReadOnly()
    {
        Assert.AreEqual(0x0410, Kernel32.PROCESS_READ_ONLY_ACCESS);
        Assert.AreEqual(0, Kernel32.PROCESS_READ_ONLY_ACCESS & 0x0020, "Must not request PROCESS_VM_WRITE");
        Assert.AreEqual(0, Kernel32.PROCESS_READ_ONLY_ACCESS & 0x0008, "Must not request PROCESS_VM_OPERATION");
        Assert.AreEqual(0, Kernel32.PROCESS_READ_ONLY_ACCESS & 0x0002, "Must not request PROCESS_CREATE_THREAD");
        Assert.AreEqual(0, Kernel32.PROCESS_READ_ONLY_ACCESS & 0x0001, "Must not request PROCESS_TERMINATE");
    }

    [TestMethod]
    public async Task WriteAndInjectionMethods_ThrowNotSupportedException()
    {
        var mem = new FakeWindowsMemory();

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => mem.WriteAsync(new IntPtr(0x100000), [1, 2, 3]));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => mem.InjectAsmAsync(new IntPtr(0x100000), [0x90]));
        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => mem.InjectAsync("evil.dll"));
    }

    [TestMethod]
    public async Task PageCache_CoalescesSiblingReads_AndRefreshesOnInvalidate()
    {
        var mem = new FakeWindowsMemory();
        nint pageBase = new(0x200000);
        byte[] page = new byte[WindowsMemory.PageSize];
        for (int i = 0; i < 20; i++)
            BitConverter.TryWriteBytes(page.AsSpan(i * 4, 4), 1000 + i);

        mem.MapPage(pageBase, page);

        for (int i = 0; i < 20; i++)
        {
            int val = await mem.ReadAsync<int>(pageBase + (i * 4));
            Assert.AreEqual(1000 + i, val);
        }

        // Only 1 syscall for 20 sibling reads in the same 4 KB page!
        Assert.AreEqual(1, mem.RawReadCalls);
        Assert.AreEqual(19, mem.CacheHits);

        // Mutate underlying page and verify InvalidateCache() sees the fresh data
        BitConverter.TryWriteBytes(page.AsSpan(0, 4), 9999);
        mem.InvalidateCache();

        int updated = await mem.ReadAsync<int>(pageBase);
        Assert.AreEqual(9999, updated);
        Assert.AreEqual(2, mem.RawReadCalls);

        // Advance past PageCacheTtlMs (20 ms) and verify TTL expiry refreshes data
        BitConverter.TryWriteBytes(page.AsSpan(0, 4), 12345);
        mem.FakeNowMs += 25;

        int ttlRefreshed = await mem.ReadAsync<int>(pageBase);
        Assert.AreEqual(12345, ttlRefreshed);
        Assert.AreEqual(3, mem.RawReadCalls);
    }

    [TestMethod]
    public async Task BlittableAndMarshaledStructs_AndCrossPageReads_Succeed()
    {
        var mem = new FakeWindowsMemory();
        nint page1 = new(0x300000);
        nint page2 = new(0x301000);
        byte[] p1 = new byte[WindowsMemory.PageSize];
        byte[] p2 = new byte[WindowsMemory.PageSize];

        // Blittable struct at offset 0x10
        BitConverter.TryWriteBytes(p1.AsSpan(0x10, 4), 42);
        BitConverter.TryWriteBytes(p1.AsSpan(0x14, 4), 1234.5f);
        BitConverter.TryWriteBytes(p1.AsSpan(0x18, 4), 5000.0f);

        // Marshaled struct with bool + ByValArray at offset 0x100
        p1[0x100] = 1; // IsEnabled = true (I1)
        BitConverter.TryWriteBytes(p1.AsSpan(0x104, 4), 7);
        BitConverter.TryWriteBytes(p1.AsSpan(0x108, 4), 11);
        BitConverter.TryWriteBytes(p1.AsSpan(0x10C, 4), 22);
        BitConverter.TryWriteBytes(p1.AsSpan(0x110, 4), 33);
        BitConverter.TryWriteBytes(p1.AsSpan(0x114, 4), 44);

        // UTF-16 string spanning page1 -> page2 boundary (starts at 0xFFA)
        byte[] strBytes = Encoding.Unicode.GetBytes("Arkveld\0");
        strBytes.AsSpan(0, 6).CopyTo(p1.AsSpan(0xFFA, 6));
        strBytes.AsSpan(6).CopyTo(p2.AsSpan(0, strBytes.Length - 6));

        mem.MapPage(page1, p1);
        mem.MapPage(page2, p2);

        BlittableSample b = await mem.ReadAsync<BlittableSample>(page1 + 0x10);
        Assert.AreEqual(42, b.Id);
        Assert.AreEqual(1234.5f, b.Health);
        Assert.AreEqual(5000.0f, b.MaxHealth);

        MarshaledSample m = await mem.ReadAsync<MarshaledSample>(page1 + 0x100);
        Assert.IsTrue(m.IsEnabled);
        Assert.AreEqual(7, m.Count);
        CollectionAssert.AreEqual(new[] { 11, 22, 33, 44 }, m.Slots);

        string crossed = await mem.ReadAsync(page1 + 0xFFA, strBytes.Length, Encoding.Unicode);
        Assert.AreEqual("Arkveld", crossed);
    }

    [TestMethod]
    public async Task NullAndLowAddresses_AreRejectedWithoutSyscall()
    {
        var mem = new FakeWindowsMemory();

        int v1 = await mem.ReadAsync<int>(IntPtr.Zero);
        nint p1 = await mem.ReadAsync(new IntPtr(0x100), [0x10, 0x20]);

        Assert.AreEqual(0, v1);
        Assert.AreEqual(IntPtr.Zero, p1);
        Assert.AreEqual(0, mem.RawReadCalls);
    }
}
