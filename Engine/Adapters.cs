using System.Runtime.InteropServices;

namespace VideoEngine;

// FFmpeg's D3D11 child_device is a DXGI adapter ordinal, not the Windows display number.
internal static class Adapters
{
    internal record Card(int Index, uint Vendor, string Name, ulong Memory);
    internal static IEnumerable<Card> Intel(IEnumerable<Card> cards) =>
        cards.Where(c => c.Vendor == 0x8086).OrderByDescending(c => c.Memory);

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Description
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
        public uint Vendor, Device, SubSystem, Revision;
        public nuint DedicatedVideo, DedicatedSystem, Shared;
        public long Luid;
    }

    delegate int EnumAdapters(IntPtr factory, uint index, out IntPtr adapter);
    delegate int GetDesc(IntPtr adapter, out Description description);
    static T Method<T>(IntPtr obj, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

    public static List<Card> List()
    {
        var result = new List<Card>();
        if (!OperatingSystem.IsWindows() ||
            CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory) < 0) return result;
        try
        {
            var next = Method<EnumAdapters>(factory, 7); // IDXGIFactory::EnumAdapters
            for (uint i = 0; next(factory, i, out var adapter) == 0; i++)
            {
                try
                {
                    if (Method<GetDesc>(adapter, 8)(adapter, out var d) == 0)
                        result.Add(new((int)i, d.Vendor, d.Name, d.DedicatedVideo));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result;
    }
}
