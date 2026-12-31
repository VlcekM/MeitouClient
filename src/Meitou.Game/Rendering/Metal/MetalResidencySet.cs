using System.Runtime.InteropServices;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// Wraps a macOS 15+ <c>MTLResidencySet</c> attached to <see cref="MetalContext.Queue"/> so bindless textures stay resident across every command
/// buffer without per-encoder <c>useResources:count:usage:</c> calls (docs/metal-backend.md, docs/metal-performance-memory.md).
/// </summary>
internal sealed unsafe class MetalResidencySet : IDisposable
{
    #region Selectors and interop

    /// <summary>
    /// Diagnostic opt-out: <c>MEITOU_METAL_RESIDENCY_SET=0</c> (or <c>false</c>) falls back to per-encoder <c>useResources:count:usage:</c>.
    /// </summary>
    static readonly bool EnabledByEnv = Environment.GetEnvironmentVariable("MEITOU_METAL_RESIDENCY_SET") is not ("0" or "false");

    /// <summary>
    /// Objective-C selectors for <c>MTLResidencySetDescriptor</c>, <c>MTLDevice</c>, <c>MTLCommandQueue</c> and <c>MTLResidencySet</c>.
    /// </summary>
    static readonly IntPtr
        AllocSelector = new Selector("alloc"),
        InitSelector = new Selector("init"),
        ReleaseSelector = new Selector("release"),
        RespondsToSelector = new Selector("respondsToSelector:"),
        SetInitialCapacitySelector = new Selector("setInitialCapacity:"),
        SetLabelSelector = new Selector("setLabel:"),
        NewResidencySetSelector = new Selector("newResidencySetWithDescriptor:error:"),
        AddResidencySetSelector = new Selector("addResidencySet:"),
        RemoveResidencySetSelector = new Selector("removeResidencySet:"),
        AddAllocationSelector = new Selector("addAllocation:"),
        AddAllocationsSelector = new Selector("addAllocations:count:"),
        RemoveAllocationsSelector = new Selector("removeAllocations:count:"),
        CommitSelector = new Selector("commit"),
        RequestResidencySelector = new Selector("requestResidency"),
        EndResidencySelector = new Selector("endResidency"),
        AllocationCountSelector = new Selector("allocationCount"),
        AllocatedSizeSelector = new Selector("allocatedSize");

    /// <summary>
    /// <c>objc_msgSend</c> returning a pointer with no arguments.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgPtr(IntPtr target, IntPtr selector);

    /// <summary>
    /// <c>objc_msgSend</c> taking one pointer argument and an out error pointer.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgPtrOut(IntPtr target, IntPtr selector, IntPtr arg0, out IntPtr arg1);

    /// <summary>
    /// <c>objc_msgSend</c> returning an Objective-C <c>BOOL</c> for a pointer argument (<c>respondsToSelector:</c>).
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool MsgBoolPtr(IntPtr target, IntPtr selector, IntPtr arg0);

    /// <summary>
    /// <c>objc_msgSend</c> returning <c>NSUInteger</c>.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern ulong MsgUlong(IntPtr target, IntPtr selector);

    /// <summary>
    /// <c>objc_msgSend</c> returning void with no arguments.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgVoid(IntPtr target, IntPtr selector);

    /// <summary>
    /// <c>objc_msgSend</c> returning void with one pointer argument.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgVoidPtr(IntPtr target, IntPtr selector, IntPtr arg0);

    /// <summary>
    /// <c>objc_msgSend</c> returning void with one <c>NSUInteger</c> argument.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgVoidUlong(IntPtr target, IntPtr selector, ulong arg0);

    /// <summary>
    /// <c>objc_msgSend</c> returning void with a pointer array and count (<c>addAllocations:count:</c> / <c>removeAllocations:count:</c>).
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgVoidPtrUlong(IntPtr target, IntPtr selector, nint* arg0, ulong arg1);

    /// <summary>
    /// Whether Objective-C object <paramref name="target"/> implements <paramref name="selector"/>.
    /// </summary>
    static bool RespondsTo(IntPtr target, IntPtr selector) =>
        target != IntPtr.Zero && MsgBoolPtr(target, RespondsToSelector, selector);

    #endregion

    #region Lifetime and operations

    /// <summary>
    /// The command queue this residency set is attached to.
    /// </summary>
    readonly MTLCommandQueue _queue;

    /// <summary>
    /// Retained <c>id&lt;MTLResidencySet&gt;</c> handle; zero once disposed.
    /// </summary>
    IntPtr _handle;

    /// <summary>
    /// Wraps an already-attached <c>MTLResidencySet</c> handle.
    /// </summary>
    MetalResidencySet(MTLCommandQueue queue, IntPtr handle) => (_queue, _handle) = (queue, handle);

    /// <summary>
    /// Creates and attaches an <c>MTLResidencySet</c> to <paramref name="queue"/> on macOS 15+, or returns null when disabled by environment,
    /// running on an older macOS, or unsupported by the runtime.
    /// </summary>
    internal static MetalResidencySet? TryCreate(MTLDevice device, MTLCommandQueue queue, int initialCapacity, string label)
    {
        if (!EnabledByEnv)
        {
            Console.WriteLine("metal     residency set disabled (MEITOU_METAL_RESIDENCY_SET=0)");
            return null;
        }

        if (!OperatingSystem.IsMacOSVersionAtLeast(15)) return null;

        IntPtr descriptorClass = ObjectiveC.objc_getClass("MTLResidencySetDescriptor");
        if (descriptorClass == IntPtr.Zero
            || !RespondsTo(device.NativePtr, NewResidencySetSelector)
            || !RespondsTo(queue.NativePtr, AddResidencySetSelector)
            || !RespondsTo(queue.NativePtr, RemoveResidencySetSelector))
        {
            return null;
        }

        IntPtr descriptor = MsgPtr(MsgPtr(descriptorClass, AllocSelector), InitSelector);
        if (descriptor == IntPtr.Zero) return null;

        IntPtr set;
        IntPtr errorPtr;
        try
        {
            MsgVoidUlong(descriptor, SetInitialCapacitySelector, (ulong)Math.Max(initialCapacity, 1));
            if (label.Length > 0)
            {
                using var nsLabel = (NSString)label;
                MsgVoidPtr(descriptor, SetLabelSelector, nsLabel.NativePtr);
            }

            set = MsgPtrOut(device.NativePtr, NewResidencySetSelector, descriptor, out errorPtr);
        }
        finally
        {
            MsgVoid(descriptor, ReleaseSelector);
        }

        if (set == IntPtr.Zero)
        {
            string reason = errorPtr != IntPtr.Zero ? new NSError(errorPtr).LocalizedDescription.ToString() ?? "unknown error" : "unknown error";
            Console.WriteLine($"metal     residency set unavailable: {reason}");
            return null;
        }

        if (!RespondsTo(set, AddAllocationSelector)
            || !RespondsTo(set, AddAllocationsSelector)
            || !RespondsTo(set, RemoveAllocationsSelector)
            || !RespondsTo(set, CommitSelector)
            || !RespondsTo(set, RequestResidencySelector)
            || !RespondsTo(set, EndResidencySelector))
        {
            MsgVoid(set, ReleaseSelector);
            return null;
        }

        MsgVoidPtr(queue.NativePtr, AddResidencySetSelector, set);
        MsgVoid(set, RequestResidencySelector);
        MsgVoid(set, CommitSelector);
        Console.WriteLine($"metal     residency set enabled (initial capacity {initialCapacity})");
        return new MetalResidencySet(queue, set);
    }

    /// <summary>
    /// Number of allocations currently committed in the residency set.
    /// </summary>
    internal ulong AllocationCount => _handle != IntPtr.Zero ? MsgUlong(_handle, AllocationCountSelector) : 0;

    /// <summary>
    /// Total GPU memory in bytes of the allocations currently committed in the residency set.
    /// </summary>
    internal ulong AllocatedSize => _handle != IntPtr.Zero ? MsgUlong(_handle, AllocatedSizeSelector) : 0;

    /// <summary>
    /// Queues a single <c>MTLAllocation</c> to become resident on the next <see cref="Commit"/>.
    /// </summary>
    internal void AddAllocation(nint allocation)
    {
        if (_handle == IntPtr.Zero || allocation == IntPtr.Zero) return;
        MsgVoidPtr(_handle, AddAllocationSelector, allocation);
    }

    /// <summary>
    /// Queues <paramref name="allocations"/> for removal on the next <see cref="Commit"/>.
    /// </summary>
    internal void RemoveAllocations(ReadOnlySpan<nint> allocations)
    {
        if (_handle == IntPtr.Zero || allocations.Length == 0) return;

        fixed (nint* ptr = allocations) MsgVoidPtrUlong(_handle, RemoveAllocationsSelector, ptr, (ulong)allocations.Length);
    }

    /// <summary>
    /// Commits pending additions and removals so subsequent command buffers on the queue see the updated residency state.
    /// </summary>
    internal void Commit()
    {
        if (_handle == IntPtr.Zero) return;
        MsgVoid(_handle, CommitSelector);
    }

    /// <summary>
    /// Detaches the residency set from its command queue, ends residency and releases the Metal object.
    /// </summary>
    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;

        IntPtr handle = _handle;
        _handle = IntPtr.Zero;
        MsgVoidPtr(_queue.NativePtr, RemoveResidencySetSelector, handle);
        MsgVoid(handle, EndResidencySelector);
        MsgVoid(handle, ReleaseSelector);
    }

    #endregion
}
