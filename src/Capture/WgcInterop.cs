using System.Reflection;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OurSky.Capture;

/// <summary>Windows.Graphics.Capture 互操作：CreateForMonitor / CreateForWindow 与 D3D 设备包装。</summary>
internal static class WgcInterop
{
    /// <summary>Microsoft 示例使用的 GraphicsCaptureItem 运行时 GUID（非 ABI IGraphicsCaptureItem IID）。</summary>
    private static readonly Guid GraphicsCaptureItemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid InteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");

    public static bool IsCaptureSupported()
    {
        try
        {
            return GraphicsCaptureSession.IsSupported();
        }
        catch
        {
            return false;
        }
    }

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmonitor)
    {
        return CreateItem(hmonitor, forWindow: false);
    }

    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
        return CreateItem(hwnd, forWindow: true);
    }

    public static IDirect3DDevice CreateDirect3DDevice(IntPtr dxgiDevicePtr)
    {
        var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevicePtr, out var unk);
        if (hr != 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        try { return MarshalInspectable<IDirect3DDevice>.FromAbi(unk); }
        finally { Marshal.Release(unk); }
    }

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool forWindow)
    {
        var factoryObj = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var thisPtrProp = factoryObj.GetType().GetProperty(
            "ThisPtr",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("WinRT ActivationFactory.ThisPtr unavailable.");
        var factory = (IntPtr)thisPtrProp.GetValue(factoryObj)!;

        unsafe
        {
            var vtblUnk = *(IntPtr**)factory;
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtblUnk[0];
            var iid = InteropIid;
            IntPtr interop;
            var hrQi = qi(factory, &iid, &interop);
            if (hrQi < 0)
            {
                Marshal.ThrowExceptionForHR(hrQi);
            }

            try
            {
                var vtbl = *(IntPtr**)interop;
                // IUnknown(0-2), CreateForWindow(3), CreateForMonitor(4)
                var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtbl[forWindow ? 3 : 4];
                var guid = GraphicsCaptureItemGuid;
                IntPtr itemPtr;
                var hr = create(interop, handle, &guid, &itemPtr);
                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                try
                {
                    return GraphicsCaptureItem.FromAbi(itemPtr);
                }
                finally
                {
                    Marshal.Release(itemPtr);
                }
            }
            finally
            {
                Marshal.Release(interop);
            }
        }
    }

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}
