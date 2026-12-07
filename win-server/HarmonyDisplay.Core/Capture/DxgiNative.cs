using System.Runtime.InteropServices;

namespace HarmonyDisplay.Core.Capture;

/// <summary>
/// 精简、零第三方依赖的 DXGI / D3D11 原生 COM vtable 互操作封装。
/// </summary>
internal static unsafe class DxgiNative
{
    public static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    public const int S_OK = 0;
    public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    public const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    public const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    public const int DXGI_ERROR_MORE_DATA = unchecked((int)0x887A0003);

    public const uint D3D_DRIVER_TYPE_UNKNOWN = 0;
    public const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    public const uint D3D11_SDK_VERSION = 7;

    public const uint D3D11_USAGE_STAGING = 3;
    public const uint D3D11_CPU_ACCESS_READ = 0x20000;
    public const uint D3D11_MAP_READ = 1;

    public const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME = 0x1;
    public const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_COLOR = 0x2;
    public const uint DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR = 0x4;

    [DllImport("dxgi.dll")]
    public static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    public static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        uint driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    public static void SafeRelease(ref IntPtr comPtr)
    {
        if (comPtr != IntPtr.Zero)
        {
            var vtbl = *(IntPtr**)comPtr;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(comPtr);
            comPtr = IntPtr.Zero;
        }
    }

    public static int QueryInterface(IntPtr comPtr, in Guid iid, out IntPtr ppv)
    {
        var vtbl = *(IntPtr**)comPtr;
        fixed (Guid* pIid = &iid)
        fixed (IntPtr* pOut = &ppv)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[0])(comPtr, pIid, pOut);
        }
    }

    // IDXGIFactory1::EnumAdapters1 (slot 12)
    public static int Factory1_EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter)
    {
        var vtbl = *(IntPtr**)factory;
        fixed (IntPtr* pOut = &adapter)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[12])(factory, index, pOut);
        }
    }

    // IDXGIAdapter::EnumOutputs (slot 7)
    public static int Adapter_EnumOutputs(IntPtr adapter, uint index, out IntPtr output)
    {
        var vtbl = *(IntPtr**)adapter;
        fixed (IntPtr* pOut = &output)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[7])(adapter, index, pOut);
        }
    }

    // IDXGIOutput::GetDesc (slot 7)
    public static int Output_GetDesc(IntPtr output, out DXGI_OUTPUT_DESC desc)
    {
        var vtbl = *(IntPtr**)output;
        fixed (DXGI_OUTPUT_DESC* pDesc = &desc)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, DXGI_OUTPUT_DESC*, int>)vtbl[7])(output, pDesc);
        }
    }

    // IDXGIOutput1::DuplicateOutput (slot 22)
    public static int Output1_DuplicateOutput(IntPtr output1, IntPtr device, out IntPtr duplication)
    {
        var vtbl = *(IntPtr**)output1;
        fixed (IntPtr* pOut = &duplication)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[22])(output1, device, pOut);
        }
    }

    // IDXGIOutputDuplication::AcquireNextFrame (slot 8)
    public static int Duplication_AcquireNextFrame(
        IntPtr duplication,
        uint timeoutMs,
        out DXGI_OUTDUPL_FRAME_INFO frameInfo,
        out IntPtr desktopResource)
    {
        var vtbl = *(IntPtr**)duplication;
        fixed (DXGI_OUTDUPL_FRAME_INFO* pInfo = &frameInfo)
        fixed (IntPtr* pRes = &desktopResource)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, DXGI_OUTDUPL_FRAME_INFO*, IntPtr*, int>)vtbl[8])(
                duplication, timeoutMs, pInfo, pRes);
        }
    }

    // IDXGIOutputDuplication::GetFramePointerShape (slot 11)
    public static int Duplication_GetFramePointerShape(
        IntPtr duplication,
        uint bufferSize,
        IntPtr buffer,
        out uint requiredSize,
        out DXGI_OUTDUPL_POINTER_SHAPE_INFO shapeInfo)
    {
        var vtbl = *(IntPtr**)duplication;
        fixed (uint* pReq = &requiredSize)
        fixed (DXGI_OUTDUPL_POINTER_SHAPE_INFO* pInfo = &shapeInfo)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint*, DXGI_OUTDUPL_POINTER_SHAPE_INFO*, int>)vtbl[11])(
                duplication, bufferSize, buffer, pReq, pInfo);
        }
    }

    // IDXGIOutputDuplication::ReleaseFrame (slot 14)
    public static int Duplication_ReleaseFrame(IntPtr duplication)
    {
        var vtbl = *(IntPtr**)duplication;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[14])(duplication);
    }

    // ID3D11Device::CreateTexture2D (slot 5)
    public static int Device_CreateTexture2D(IntPtr device, in D3D11_TEXTURE2D_DESC desc, out IntPtr texture)
    {
        var vtbl = *(IntPtr**)device;
        fixed (D3D11_TEXTURE2D_DESC* pDesc = &desc)
        fixed (IntPtr* pTex = &texture)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)vtbl[5])(
                device, pDesc, IntPtr.Zero, pTex);
        }
    }

    // ID3D11Texture2D::GetDesc (slot 10)
    public static void Texture2D_GetDesc(IntPtr texture, out D3D11_TEXTURE2D_DESC desc)
    {
        var vtbl = *(IntPtr**)texture;
        fixed (D3D11_TEXTURE2D_DESC* pDesc = &desc)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, void>)vtbl[10])(texture, pDesc);
        }
    }

    // ID3D11DeviceContext::CopyResource (slot 47)
    public static void Context_CopyResource(IntPtr context, IntPtr dst, IntPtr src)
    {
        var vtbl = *(IntPtr**)context;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)vtbl[47])(context, dst, src);
    }

    // ID3D11DeviceContext::Map (slot 14)
    public static int Context_Map(
        IntPtr context,
        IntPtr resource,
        uint subresource,
        uint mapType,
        uint mapFlags,
        out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        var vtbl = *(IntPtr**)context;
        fixed (D3D11_MAPPED_SUBRESOURCE* pMap = &mapped)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)vtbl[14])(
                context, resource, subresource, mapType, mapFlags, pMap);
        }
    }

    // ID3D11DeviceContext::Unmap (slot 15)
    public static void Context_Unmap(IntPtr context, IntPtr resource, uint subresource)
    {
        var vtbl = *(IntPtr**)context;
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)vtbl[15])(context, resource, subresource);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public uint Rotation;
        public IntPtr Monitor;

        public string GetDeviceNameString()
        {
            fixed (char* p = DeviceName)
            {
                return Marshal.PtrToStringUni((IntPtr)p) ?? string.Empty;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTDUPL_POINTER_POSITION
    {
        public POINT Position;
        public int Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public DXGI_OUTDUPL_POINTER_POSITION PointerPosition;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTDUPL_POINTER_SHAPE_INFO
    {
        public uint Type;
        public uint Width;
        public uint Height;
        public uint Pitch;
        public POINT HotSpot;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public IntPtr pData;
        public uint RowPitch;
        public uint DepthPitch;
    }
}
