using Microsoft.UI.Dispatching;

namespace SagerNet.Ghostty;

internal sealed class ByteRing
{
    private const int PageBytes = 16 * 1024;
    private const int MaxFreePages = 64;
    private const long HighWaterBytes = 4 * 1024 * 1024;
    private const long LowWaterBytes = 1 * 1024 * 1024;

    private readonly Queue<byte[]> pages = new();
    private readonly Stack<byte[]> freePages = new();
    private byte[]? tail;
    private int readOffset, tailUsed;
    private long pendingBytes;

    public bool IsEmpty => pendingBytes == 0;
    public bool Backlogged { get; private set; }

    public void Push(ReadOnlySpan<byte> data)
    {
        pendingBytes += data.Length;
        while (!data.IsEmpty)
        {
            if (tail is null || tailUsed == PageBytes)
            {
                tail = freePages.Count > 0 ? freePages.Pop() : new byte[PageBytes];
                tailUsed = 0;
                pages.Enqueue(tail);
            }
            int count = Math.Min(data.Length, PageBytes - tailUsed);
            data[..count].CopyTo(tail.AsSpan(tailUsed));
            tailUsed += count;
            data = data[count..];
        }
        if (pendingBytes >= HighWaterBytes) Backlogged = true;
    }

    public ArraySegment<byte> Front(int maxLength)
    {
        byte[] page = pages.Peek();
        int used = ReferenceEquals(page, tail) ? tailUsed : PageBytes;
        return new ArraySegment<byte>(page, readOffset, Math.Min(used - readOffset, maxLength));
    }

    public void Consume(int length)
    {
        pendingBytes -= length;
        readOffset += length;
        byte[] page = pages.Peek();
        if (ReferenceEquals(page, tail))
        {
            if (readOffset == tailUsed) readOffset = tailUsed = 0;
        }
        else if (readOffset == PageBytes)
        {
            readOffset = 0;
            pages.Dequeue();
            if (freePages.Count < MaxFreePages) freePages.Push(page);
        }
        if (pendingBytes <= LowWaterBytes) Backlogged = false;
    }
}

internal sealed unsafe class TerminalSession : IDisposable
{
    private const int ParseBatchBytes = 64 * 1024;

    private readonly Lock terminalLock = new();
    private readonly object queueLock = new();
    private readonly ByteRing ring = new();
    private readonly Thread parser;
    private readonly DispatcherQueue dispatcher;
    private readonly Action changed;
    private bool stopping;
    private int terminalWaiters;
    private int changePending;

    public nint Handle { get; }

    public TerminalSession(nint handle, DispatcherQueue dispatcher, Action changed)
    {
        Handle = handle;
        this.dispatcher = dispatcher;
        this.changed = changed;
        parser = new Thread(ParseLoop) { IsBackground = true, Name = "ghostty-parse" };
        parser.Start();
    }

    public Lock.Scope Enter()
    {
        Interlocked.Increment(ref terminalWaiters);
        var scope = terminalLock.EnterScope();
        Interlocked.Decrement(ref terminalWaiters);
        return scope;
    }

    public void Write(ReadOnlySpan<byte> data, bool wait)
    {
        if (data.IsEmpty) return;
        lock (queueLock)
        {
            if (stopping) return;
            ring.Push(data);
            Monitor.PulseAll(queueLock);
            while (wait && ring.Backlogged && !stopping) Monitor.Wait(queueLock);
        }
    }

    private void ParseLoop()
    {
        for (;;)
        {
            lock (queueLock)
            {
                while (!stopping && ring.IsEmpty) Monitor.Wait(queueLock);
                if (stopping) return;
            }
            using (Enter())
            {
                for (int parsed = 0; parsed < ParseBatchBytes;)
                {
                    ArraySegment<byte> front;
                    lock (queueLock)
                    {
                        if (ring.IsEmpty) break;
                        front = ring.Front(ParseBatchBytes - parsed);
                    }
                    fixed (byte* data = front.Array)
                        Native.Write(Handle, data + front.Offset, (nuint)front.Count);
                    parsed += front.Count;
                    lock (queueLock)
                    {
                        bool backlogged = ring.Backlogged;
                        ring.Consume(front.Count);
                        if (backlogged && !ring.Backlogged) Monitor.PulseAll(queueLock);
                    }
                }
            }
            if (Interlocked.Exchange(ref changePending, 1) == 0)
            {
                dispatcher.TryEnqueue(() =>
                {
                    Volatile.Write(ref changePending, 0);
                    changed();
                });
            }
            SpinWait.SpinUntil(() => Volatile.Read(ref terminalWaiters) == 0, 2);
        }
    }

    public void Dispose()
    {
        lock (queueLock)
        {
            stopping = true;
            Monitor.PulseAll(queueLock);
        }
        parser.Join();
        Native.Free(Handle);
    }
}
