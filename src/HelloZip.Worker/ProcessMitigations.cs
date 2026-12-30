using System.Runtime.InteropServices;

namespace HelloZip.Worker;

/// <summary>
/// Best-effort process mitigations for the managed worker. DEP/ASLR are normally already active
/// from the PE headers; the runtime JIT requires dynamic code, so dynamic-code prohibition is
/// intentionally not requested. Child-process creation is limited by the host's Job Object.
/// </summary>
internal static class ProcessMitigations
{
    private const int ProcessDepPolicy = 0;
    private const int ProcessAslrPolicy = 1;
    private const int ProcessStrictHandleCheckPolicy = 3;
    private const int ProcessControlFlowGuardPolicy = 7;
    private const int ProcessImageLoadPolicy = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct DepPolicy
    {
        public uint Flags;
        public byte Permanent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AslrPolicy
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControlFlowGuardPolicy
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StrictHandleCheckPolicy
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageLoadPolicy
    {
        public uint Flags;
    }

    public static void TryEnable()
    {
        try
        {
            var dep = new DepPolicy { Flags = 1u, Permanent = 1 };
            _ = SetProcessMitigationPolicy(ProcessDepPolicy, ref dep, (UIntPtr)Marshal.SizeOf<DepPolicy>());
        }
        catch { }
        try
        {
            var aslr = new AslrPolicy { Flags = 0b101u }; // bottom-up randomization + high entropy
            if (!SetProcessMitigationPolicy(ProcessAslrPolicy, ref aslr, (UIntPtr)Marshal.SizeOf<AslrPolicy>()))
            {
                aslr.Flags = 0b001u;
                _ = SetProcessMitigationPolicy(ProcessAslrPolicy, ref aslr, (UIntPtr)Marshal.SizeOf<AslrPolicy>());
            }
        }
        catch { }
        try
        {
            var cfg = new ControlFlowGuardPolicy { Flags = 1u };
            _ = SetProcessMitigationPolicy(ProcessControlFlowGuardPolicy, ref cfg, (UIntPtr)Marshal.SizeOf<ControlFlowGuardPolicy>());
        }
        catch { }
        try
        {
            // Raise on invalid handle references and keep the setting permanently enabled.
            var strict = new StrictHandleCheckPolicy { Flags = 0b11u };
            _ = SetProcessMitigationPolicy(ProcessStrictHandleCheckPolicy, ref strict, (UIntPtr)Marshal.SizeOf<StrictHandleCheckPolicy>());
        }
        catch { }
        try
        {
            // Do not load images from remote shares or from low-integrity labels.
            var imageLoad = new ImageLoadPolicy { Flags = 0b11u };
            _ = SetProcessMitigationPolicy(ProcessImageLoadPolicy, ref imageLoad, (UIntPtr)Marshal.SizeOf<ImageLoadPolicy>());
        }
        catch { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref DepPolicy policy, UIntPtr length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessMitigationPolicy")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref AslrPolicy policy, UIntPtr length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessMitigationPolicy")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref ControlFlowGuardPolicy policy, UIntPtr length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessMitigationPolicy")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref StrictHandleCheckPolicy policy, UIntPtr length);

    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessMitigationPolicy")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(int mitigationPolicy, ref ImageLoadPolicy policy, UIntPtr length);
}
