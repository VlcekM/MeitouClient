using Meitou.Game.Rendering.Gpu;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
using SharpMetal.QuartzCore;
using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The frame being recorded, on Metal (docs/resource-layer.md): a slot ring of the frames in flight —
/// one scene command buffer (and, once the drawable is taken, a present one) and one constants buffer per slot. The constants ring is a
/// shared buffer the CPU writes (unified memory); the frame's commands are a <see cref="MetalCommandList"/>. Begun and ended
/// by the context's frame loop (<see cref="MetalContext.BeginFrame"/>, <see cref="MetalContext.EndFrame"/>).
/// </summary>
public sealed unsafe class MetalFrame : IGpuFrame
{
    #region Frame

    /// <summary>
    /// The backend: its queue, shared buffers and handle registry.
    /// </summary>
    readonly MetalContext _ctx;

    /// <summary>
    /// The scene's command buffers committed earlier in the frame by <see cref="Split"/> (the profiler's GPU stage times), in order.
    /// </summary>
    readonly List<MTLCommandBuffer> _splits = [];

    /// <summary>
    /// The frame of ring slot <paramref name="slot"/>, with a 1 MB constants chunk and its command lists.
    /// </summary>
    internal MetalFrame(MetalContext ctx, int slot)
    {
        this._ctx = ctx;
        Slot = slot;
        _current = NewChunk(1 << 20);
        Commands = new MetalCommandList(ctx, $"frame {slot}", default, trackTimestamps: true, timestampStream: 0);
        _preFrame = new MetalCommandList(ctx, $"preframe {slot}", default, trackTimestamps: true, timestampStream: 1);
        States = new ResourceStates();
        Stats = new GpuStats();
    }

    /// <summary>
    /// The number of the frame the slot holds (set at <see cref="Begin"/>).
    /// </summary>
    public long Number { get; internal set; }
    /// <summary>
    /// The frame ring slot.
    /// </summary>
    public int Slot { get; }
    /// <summary>
    /// Between <see cref="Begin"/> and <see cref="End"/>.
    /// </summary>
    public bool Open { get; internal set; }
    /// <summary>
    /// The frame's command list.
    /// </summary>
    public MetalCommandList Commands { get; }
    /// <inheritdoc/>
    IGpuCommandList IGpuFrame.Commands => Commands;

    /// <summary>
    /// The frame's resource state tracking (reset to a full barrier at <see cref="Begin"/>).
    /// </summary>
    public ResourceStates States { get; }
    /// <summary>
    /// The frame's draw and upload counts (reset at <see cref="Begin"/>).
    /// </summary>
    public GpuStats Stats { get; }
    /// <summary>
    /// The context's per-frame GPU timestamps (<see cref="MetalTimestamps"/>).
    /// </summary>
    public IGpuTimestamps Timestamps => _ctx.Timestamps;

    /// <summary>
    /// The command buffer this frame's commands are recorded into: the scene's work, committed by <see cref="MetalContext.EndFrame"/> before the
    /// drawable is asked for (after a <see cref="Split"/>, the work since the last split).
    /// </summary>
    internal MTLCommandBuffer SceneCommand { get; private set; }

    /// <summary>
    /// The frame's first scene command buffer: the first split's, else <see cref="SceneCommand"/>.
    /// </summary>
    internal MTLCommandBuffer FirstSceneCommand => _splits.Count > 0 ? _splits[0] : SceneCommand;

    /// <summary>
    /// Recording moves on to <paramref name="next"/> (retained by the caller): the commands so far stay in the old scene command buffer, which the
    /// caller commits.
    /// </summary>
    internal void Split(MTLCommandBuffer next)
    {
        _splits.Add(SceneCommand);
        Commands.MoveTo(next);
        SceneCommand = next;
    }

    /// <summary>
    /// The frame's last command buffer, the one that completes last: the present's once <see cref="AdoptPresent"/> made it, else the scene's.
    /// The queue runs them in order, so its completion covers everything the frame recorded.
    /// </summary>
    internal MTLCommandBuffer Command => _presentCommand.NativePtr != IntPtr.Zero ? _presentCommand : SceneCommand;

    /// <summary>
    /// The command buffer with the present pass (made once the drawable is taken); default until then and for a frame that has none.
    /// </summary>
    MTLCommandBuffer _presentCommand;

    /// <summary>
    /// Takes <paramref name="present"/> as the frame's present command buffer, retained like the scene's (the frame pool drains at the frame's end).
    /// </summary>
    internal void AdoptPresent(MTLCommandBuffer present)
    {
        Retain_objc_retain(present.NativePtr);
        _presentCommand = present;
    }

    /// <summary>
    /// Releases the frame's command buffers, logging a failed one.
    /// </summary>
    void ReleaseCommands()
    {
        if (_presentCommand.NativePtr != IntPtr.Zero) _presentCommand.Dispose();
        _presentCommand = default;
        if (SceneCommand.NativePtr != IntPtr.Zero) SceneCommand.Dispose();
        SceneCommand = default;
        foreach (var split in _splits) split.Dispose();
        _splits.Clear();
    }

    /// <summary>
    /// Logs the failure of the frame's scene and present command buffers, if they failed.
    /// </summary>
    void ReportFailure()
    {
        foreach (var split in _splits) Report(split, "scene split");
        Report(SceneCommand, "scene");
        Report(_presentCommand, "present");
    }

    /// <summary>
    /// Logs <paramref name="command"/>'s error, if it has one.
    /// </summary>
    void Report(MTLCommandBuffer command, string kind)
    {
        if (command.NativePtr == IntPtr.Zero || command.Status != MTLCommandBufferStatus.Error) return;

        Console.WriteLine($"metal     frame slot {Slot} {kind} command buffer failed: {command.Error.LocalizedDescription}");
    }

    /// <summary>
    /// The drawable this frame presents to (taken by <see cref="MetalContext.EndFrame"/>); default when none was ready.
    /// </summary>
    public CAMetalDrawable Drawable { get; internal set; }

    /// <summary>
    /// Begins the slot's frame: drops the unused chunks, releases the previous command buffers (logging a failed one), binds the new command buffer,
    /// and resets the chunks, the state tracking and the counts.
    /// </summary>
    internal void Begin(long number, MTLCommandBuffer command)
    {
        // Drop the chunks this slot did not use in its previous frame. A busy frame can grow the ring to
        // hundreds of megabytes; after the camera leaves a town those chunks would otherwise stay for the
        // process lifetime even though no pass wants them.
        for (int i = _chunks.Count - 1; i >= 1; i--)
        {
            if (_chunks[i].Used != 0) continue;
            var stale = _chunks[i];
            _chunks.RemoveAt(i);
            _ctx.DeferDelete(() => _ctx.ReleaseBuffer(stale.Handle));
        }

        // The context retains this command for its slot (the queue's autorelease would otherwise end it after
        // one frame); the slot is reused only after the three-frame ring has advanced. A failed command is the
        // first thing to look for when the present stops advancing.
        ReleasePreFrame();
        ReportFailure();
        ReleaseCommands();
        Number = number;
        SceneCommand = command;
        command.Label = (NSString)$"Meitou frame {number}";
        Commands.Rebind(command);
        Drawable = default;
        foreach (var chunk in _chunks) chunk.Used = 0;
        _current = _chunks[0];
        Commands.Invalidate();
        States.AssumeFullBarrier();
        Stats.Reset();
        Open = true;
    }

    /// <summary>
    /// Ends the slot's frame.
    /// </summary>
    internal void End() => Open = false;

    /// <summary>
    /// Waits for this slot's command buffer (the Vulkan fence diagnostic; the command is retained by the slot).
    /// </summary>
    internal void WaitForCompletion()
    {
        if (Command.NativePtr == IntPtr.Zero) return;
        Command.WaitUntilCompleted();
        ReportFailure();
        ReleasePreFrame();
    }

    /// <summary>
    /// The command buffer completed and the slot will be reused: drop the pointer so teardown releases do not retain
    /// a command object the queue may already have freed.
    /// </summary>
    internal void ForgetCommand()
    {
        ReleaseCommands();
        ReleasePreFrame();
    }

    #endregion

    #region Pre-frame

    /// <summary>
    /// The list the separate pre-frame command buffer is recorded with (the GPU cull path only).
    /// </summary>
    readonly MetalCommandList _preFrame;
    /// <summary>
    /// The separate pre-frame command buffer; default until the first <see cref="PreFrame"/> of the frame (or since the last split) asks for it.
    /// </summary>
    MTLCommandBuffer _preCommand;

    /// <summary>
    /// The pre-frame command buffers committed earlier in the frame by <see cref="CommitPreFrameSoFar"/> (a split's), in order.
    /// </summary>
    readonly List<MTLCommandBuffer> _earlierPre = [];

    /// <summary>
    /// Whether the pre-frame gets a command buffer of its own: part of the Metal GPU-cull path (<see cref="Foliage.MetalGpuCull"/>). With the CPU
    /// cull (the reference path), the pre-frame work (uploads, the ocean's FFT, impostor bakes) stays in the frame's own command list: the extra
    /// command buffer is not needed.
    /// </summary>
    static readonly bool SeparatePreFrame = Foliage.MetalGpuCull.Enabled;

    /// <summary>
    /// The commands recorded ahead of the frame's passes (the GPU cull's dispatches, the ocean's FFT, the impostor
    /// bakes). With the Metal GPU cull they go into a command buffer of their own, committed before the frame's;
    /// otherwise the frame's own list is used.
    /// </summary>
    public IGpuCommandList PreFrame => SeparatePreFrame ? SeparatePreFrameList() : Commands;

    /// <inheritdoc/>
    IGpuCommandList IGpuFrame.PreFrame => PreFrame;

    /// <summary>
    /// The separate pre-frame command buffer being recorded (default without one).
    /// </summary>
    internal MTLCommandBuffer PreFrameCommand => _preCommand;

    /// <summary>
    /// Before a split's scene command buffer is committed: the pre-frame recorded so far is committed ahead of it, and later pre-frame work
    /// starts another (committed ahead of the next split, or of the frame's last scene command buffer). Each scene part thus runs after the
    /// pre-frame work recorded while it was (the GPU cull is recorded inside the shadows' passes that draw with it). Returns the committed one
    /// (default: none). Enqueuing the one pre-frame at the first split to commit it at the end hung the game; recording later pre-frame work into
    /// the frame's list put the cull inside a rendering.
    /// </summary>
    internal MTLCommandBuffer CommitPreFrameSoFar()
    {
        if (!SeparatePreFrame || _preCommand.NativePtr == IntPtr.Zero) return default;

        var committed = _preCommand;
        _preFrame.Finish();
        _ctx.BindlessTable.CommitResidency();
        committed.Commit();
        _earlierPre.Add(committed);
        _preCommand = default;
        return committed;
    }

    /// <summary>
    /// Commits the pre-frame before the frame's own command buffer.
    /// </summary>
    internal void CommitPreFrame(bool wait = false)
    {
        if (_preCommand.NativePtr == IntPtr.Zero) return;
        _preFrame.Finish();
        _ctx.BindlessTable.CommitResidency();
        _preCommand.Commit();
        if (wait) _preCommand.WaitUntilCompleted();
    }

    /// <summary>
    /// The slot's previous pre-frame has completed; release its wrappers.
    /// </summary>
    internal void ReleasePreFrame()
    {
        foreach (var earlier in _earlierPre) ReleasePre(earlier);
        _earlierPre.Clear();
        ReleasePre(_preCommand);
        _preCommand = default;
    }

    /// <summary>
    /// Releases pre-frame command buffer <paramref name="command"/>, logging its failure.
    /// </summary>
    void ReleasePre(MTLCommandBuffer command)
    {
        if (command.NativePtr == IntPtr.Zero) return;
        if (command.Status == MTLCommandBufferStatus.Error)
            Console.WriteLine($"metal     frame slot {Slot} pre-frame command buffer failed: {command.Error.LocalizedDescription}");

        command.Dispose();
    }

    /// <summary>
    /// The pre-frame list on its own command buffer, made from the queue (and retained) on the frame's first ask.
    /// </summary>
    IGpuCommandList SeparatePreFrameList()
    {
        if (_preCommand.NativePtr == IntPtr.Zero)
        {
            _preCommand = _ctx.Queue.CommandBuffer();
            Retain_objc_retain(_preCommand.NativePtr);
            _preFrame.Rebind(_preCommand);
            _preFrame.Invalidate();
        }
        return _preFrame;
    }

    /// <summary>
    /// <c>objc_retain</c>: keeps the pre-frame command buffer alive past the queue's autorelease.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_retain")]
    static extern IntPtr Retain_objc_retain(IntPtr obj);

    #endregion

    #region Constants ring

    /// <summary>
    /// The slot's constants chunks; the first is kept across frames and the unused others are dropped at <see cref="Begin"/>.
    /// </summary>
    readonly List<Chunk> _chunks = [];
    /// <summary>
    /// The chunk allocations come from now.
    /// </summary>
    Chunk _current;

    /// <summary>
    /// Writes bytes into the frame's constant ring (the default blocks' slices), aligned; the slice lives for the frame.
    /// </summary>
    public unsafe Transient WriteConstants(ReadOnlySpan<byte> data, ulong alignment = 16)
    {
        var slice = AllocateConstants((ulong)data.Length, alignment);
        if (data.Length > 0) data.CopyTo(slice.Bytes);
        return slice;
    }

    /// <inheritdoc cref="IGpuFrame.AllocateConstants"/>
    public unsafe Transient AllocateConstants(ulong size, ulong alignment = 16)
    {
        alignment = Math.Max(alignment, 1);
        if (size == 0) return new Transient(_current.Handle, _current.Used, _current.Pointer + _current.Used, 0);
        if (_current.Size - _current.Used < size + alignment)
            _current = NextChunk(size + alignment);
        ulong offset = (_current.Used + alignment - 1) / alignment * alignment;
        if (_current.Size - offset < size) _current = NextChunk(size + alignment);
        offset = (_current.Used + alignment - 1) / alignment * alignment;
        var pointer = _current.Pointer + (nint)offset;
        _current.Used = offset + size;

        // Shared mode needs no flush (Managed's DidModifyRange); the GPU reads the memory as it is.
        return new Transient(_current.Handle, offset, pointer, size);
    }

    /// <summary>
    /// A new shared chunk of at least 1 MB, registered as a buffer handle.
    /// </summary>
    Chunk NewChunk(ulong size)
    {
        var shared = _ctx.NewSharedBuffer(Math.Max(size, 1 << 20), $"frame constants {Slot}");
        var chunk = new Chunk
        {
            Buffer = shared.Buffer,
            Handle = _ctx.RegisterBuffer(shared.Buffer, $"frame constants {Slot}"),
            Pointer = shared.Pointer,
            Size = shared.Size,
        };
        _chunks.Add(chunk);
        return chunk;
    }

    /// <summary>
    /// A chunk with <paramref name="needed"/> bytes free, else a new one of at least 1 MB.
    /// </summary>
    Chunk NextChunk(ulong needed)
    {
        // Reuse a chunk with room left before making a new buffer; all chunks are reset at the frame's begin.
        foreach (var chunk in _chunks)
            if (chunk.Size - chunk.Used >= needed) return chunk;
        return NewChunk(Math.Max(needed, 1 << 20));
    }

    /// <summary>
    /// The constants chunks the slot holds (debug trace).
    /// </summary>
    internal int ChunkCount => _chunks.Count;
    /// <summary>
    /// The constants chunks' total size in bytes (debug trace).
    /// </summary>
    internal long ChunkBytes
    {
        get { long bytes = 0; foreach (var c in _chunks) bytes += (long)c.Size; return bytes; }
    }
    /// <summary>
    /// The bytes handed out of the chunks this frame (debug trace).
    /// </summary>
    internal long ChunkUsedBytes
    {
        get { long bytes = 0; foreach (var c in _chunks) bytes += (long)c.Used; return bytes; }
    }

    /// <summary>
    /// One constants chunk. A slice never moves when another allocation does not fit: the next chunk is used
    /// instead (a frame's characters allocate the bone palettes, the materials and the instances at different
    /// times, and writing through a slice's pointer must keep reaching the slice the GPU is bound to).
    /// </summary>
    sealed class Chunk
    {
        /// <summary>
        /// The shared buffer.
        /// </summary>
        public MTLBuffer Buffer = default;
        /// <summary>
        /// The buffer's handle in the backend's registry (what bindings name).
        /// </summary>
        public GpuBuffer Handle;
        /// <summary>
        /// The buffer's contents' CPU address.
        /// </summary>
        public byte* Pointer;
        /// <summary>
        /// The chunk's size and the bytes handed out of it this frame, in bytes.
        /// </summary>
        public ulong Size, Used;
    }

    #endregion
}
