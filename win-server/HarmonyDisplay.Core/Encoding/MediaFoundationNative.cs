using System.Runtime.InteropServices;

namespace HarmonyDisplay.Core.Encoding;

/// <summary>
/// 精简、零第三方依赖的 Windows Media Foundation / ICodecAPI 原生 COM vtable 互操作层。
/// </summary>
internal static unsafe class MediaFoundationNative
{
    public const uint MF_VERSION = 0x00020070;
    public const uint MFSTARTUP_FULL = 0;

    public const int S_OK = 0;
    public const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);
    public const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);

    public const uint MFT_ENUM_FLAG_SYNCMFT = 0x00000001;
    public const uint MFT_ENUM_FLAG_ASYNCMFT = 0x00000002;
    public const uint MFT_ENUM_FLAG_HARDWARE = 0x00000004;
    public const uint MFT_ENUM_FLAG_LOCALMFT = 0x00000010;
    public const uint MFT_ENUM_FLAG_SORTANDFILTER = 0x00000040;

    public const uint MFT_OUTPUT_STREAM_PROVIDES_SAMPLES = 0x00000100;
    public const uint MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES = 0x00000200;

    public const uint MFT_MESSAGE_COMMAND_FLUSH = 0x00000000;
    public const uint MFT_MESSAGE_COMMAND_DRAIN = 0x00000001;
    public const uint MFT_MESSAGE_SET_D3D_MANAGER = 0x00000002;
    public const uint MFT_MESSAGE_NOTIFY_BEGIN_STREAMING = 0x10000000;
    public const uint MFT_MESSAGE_NOTIFY_END_STREAMING = 0x10000001;
    public const uint MFT_MESSAGE_NOTIFY_END_OF_STREAM = 0x10000002;
    public const uint MFT_MESSAGE_NOTIFY_START_OF_STREAM = 0x10000003;

    public const uint MF_EVENT_FLAG_NO_WAIT = 0x00000001;
    public const uint METransformUnknown = 600;
    public const uint METransformNeedInput = 601;
    public const uint METransformHaveOutput = 602;
    public const uint METransformDrainComplete = 603;

    public const uint MFVideoInterlace_Progressive = 2;
    public const uint eAVEncH264VProfile_Base = 66;
    public const uint eAVEncH264VProfile_Main = 77;
    public const uint eAVEncCommonRateControlMode_CBR = 0;

    public static readonly Guid IID_IMFTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IID_IMFMediaEventGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
    public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid IID_ID3D10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    public static readonly Guid MF_SA_D3D11_AWARE = new("206b4fc8-fcf9-4c51-afe3-9764369e33a0");

    public static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");

    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-84fd-64c4ee658272");

    public static readonly Guid MF_TRANSFORM_ASYNC = new("f81a699a-649a-497d-8c73-29f8fed6ad7a");
    public static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid MFT_FRIENDLY_NAME_Attribute = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    public static readonly Guid MFSampleExtension_CleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");

    public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c80241");
    public static readonly Guid CODECAPI_AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-dde7f8ed5da7");
    public static readonly Guid CODECAPI_AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid CODECAPI_AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid CODECAPI_AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid CODECAPI_AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

    [DllImport("mfplat.dll")]
    public static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    public static extern int MFTEnumEx(
        Guid guidCategory,
        uint flags,
        MFT_REGISTER_TYPE_INFO* pInputType,
        MFT_REGISTER_TYPE_INFO* pOutputType,
        out IntPtr* pppMFTActivate,
        out uint pnumMFTActivate);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMediaType(out IntPtr ppMFType);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateSample(out IntPtr ppIMFSample);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IntPtr ppBuffer);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IntPtr ppDeviceManager);

    // IMFDXGIDeviceManager::ResetDevice (slot 7)
    public static int DxgiManager_ResetDevice(IntPtr manager, IntPtr d3dDevice, uint resetToken)
    {
        var vtbl = *(IntPtr**)manager;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)vtbl[7])(manager, d3dDevice, resetToken);
    }

    // ID3D10Multithread::SetMultithreadProtected (slot 5)
    public static int Multithread_SetProtected(IntPtr mt, int protect)
    {
        var vtbl = *(IntPtr**)mt;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)vtbl[5])(mt, protect);
    }

    public static ulong Pack2UInt32AsUInt64(uint high, uint low) => ((ulong)high << 32) | low;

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

    // IMFAttributes::GetUINT32 (slot 7)
    public static int Attributes_GetUINT32(IntPtr attrs, in Guid key, out uint value)
    {
        var vtbl = *(IntPtr**)attrs;
        fixed (Guid* pKey = &key)
        fixed (uint* pVal = &value)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vtbl[7])(attrs, pKey, pVal);
        }
    }

    // IMFAttributes::GetStringLength (slot 11) + GetString (slot 12)
    public static string? Attributes_GetString(IntPtr attrs, in Guid key)
    {
        var vtbl = *(IntPtr**)attrs;
        uint len = 0;
        fixed (Guid* pKey = &key)
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vtbl[11])(attrs, pKey, &len) < 0 || len == 0)
            {
                return null;
            }

            var buffer = new char[len + 1];
            fixed (char* pBuf = buffer)
            {
                uint actual = 0;
                if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char*, uint, uint*, int>)vtbl[12])(attrs, pKey, pBuf, len + 1, &actual) < 0)
                {
                    return null;
                }

                return new string(buffer, 0, (int)actual);
            }
        }
    }

    // IMFAttributes::SetUINT32 (slot 21)
    public static int Attributes_SetUINT32(IntPtr attrs, in Guid key, uint value)
    {
        var vtbl = *(IntPtr**)attrs;
        fixed (Guid* pKey = &key)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vtbl[21])(attrs, pKey, value);
        }
    }

    // IMFAttributes::SetUINT64 (slot 22)
    public static int Attributes_SetUINT64(IntPtr attrs, in Guid key, ulong value)
    {
        var vtbl = *(IntPtr**)attrs;
        fixed (Guid* pKey = &key)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)vtbl[22])(attrs, pKey, value);
        }
    }

    // IMFAttributes::SetGUID (slot 24)
    public static int Attributes_SetGUID(IntPtr attrs, in Guid key, in Guid value)
    {
        var vtbl = *(IntPtr**)attrs;
        fixed (Guid* pKey = &key)
        fixed (Guid* pVal = &value)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vtbl[24])(attrs, pKey, pVal);
        }
    }

    // IMFActivate::ActivateObject (slot 33)
    public static int Activate_ActivateObject(IntPtr activate, in Guid riid, out IntPtr ppv)
    {
        var vtbl = *(IntPtr**)activate;
        fixed (Guid* pIid = &riid)
        fixed (IntPtr* pOut = &ppv)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[33])(activate, pIid, pOut);
        }
    }

    // IMFActivate::ShutdownObject (slot 34)
    public static int Activate_ShutdownObject(IntPtr activate)
    {
        var vtbl = *(IntPtr**)activate;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[34])(activate);
    }

    // IMFTransform::GetStreamIDs (slot 5)
    public static int Transform_GetStreamIDs(IntPtr transform, out uint inputId, out uint outputId)
    {
        var vtbl = *(IntPtr**)transform;
        uint inId = 0, outId = 0;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, uint, uint*, int>)vtbl[5])(transform, 1, &inId, 1, &outId);
        if (hr == S_OK)
        {
            inputId = inId;
            outputId = outId;
        }
        else
        {
            inputId = 0;
            outputId = 0;
        }
        return hr;
    }

    // IMFTransform::GetOutputStreamInfo (slot 7)
    public static int Transform_GetOutputStreamInfo(IntPtr transform, uint outputId, out MFT_OUTPUT_STREAM_INFO info)
    {
        var vtbl = *(IntPtr**)transform;
        fixed (MFT_OUTPUT_STREAM_INFO* pInfo = &info)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, MFT_OUTPUT_STREAM_INFO*, int>)vtbl[7])(transform, outputId, pInfo);
        }
    }

    // IMFTransform::GetAttributes (slot 8)
    public static int Transform_GetAttributes(IntPtr transform, out IntPtr attrs)
    {
        var vtbl = *(IntPtr**)transform;
        fixed (IntPtr* pOut = &attrs)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtbl[8])(transform, pOut);
        }
    }

    // IMFTransform::SetInputType (slot 15)
    public static int Transform_SetInputType(IntPtr transform, uint inputId, IntPtr mediaType, uint flags)
    {
        var vtbl = *(IntPtr**)transform;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)vtbl[15])(transform, inputId, mediaType, flags);
    }

    // IMFTransform::SetOutputType (slot 16)
    public static int Transform_SetOutputType(IntPtr transform, uint outputId, IntPtr mediaType, uint flags)
    {
        var vtbl = *(IntPtr**)transform;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)vtbl[16])(transform, outputId, mediaType, flags);
    }

    // IMFTransform::ProcessMessage (slot 23)
    public static int Transform_ProcessMessage(IntPtr transform, uint message, nuint param)
    {
        var vtbl = *(IntPtr**)transform;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, int>)vtbl[23])(transform, message, param);
    }

    // IMFTransform::ProcessInput (slot 24)
    public static int Transform_ProcessInput(IntPtr transform, uint inputId, IntPtr sample, uint flags)
    {
        var vtbl = *(IntPtr**)transform;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, int>)vtbl[24])(transform, inputId, sample, flags);
    }

    // IMFTransform::ProcessOutput (slot 25)
    public static int Transform_ProcessOutput(
        IntPtr transform,
        uint flags,
        ref MFT_OUTPUT_DATA_BUFFER outputBuffer,
        out uint status)
    {
        var vtbl = *(IntPtr**)transform;
        fixed (MFT_OUTPUT_DATA_BUFFER* pBuf = &outputBuffer)
        fixed (uint* pStatus = &status)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, MFT_OUTPUT_DATA_BUFFER*, uint*, int>)vtbl[25])(
                transform, flags, 1, pBuf, pStatus);
        }
    }

    // IMFMediaEventGenerator::GetEvent (slot 3)
    public static int EventGenerator_GetEvent(IntPtr gen, uint flags, out IntPtr mediaEvent)
    {
        var vtbl = *(IntPtr**)gen;
        fixed (IntPtr* pOut = &mediaEvent)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)vtbl[3])(gen, flags, pOut);
        }
    }

    // IMFMediaEvent::GetType (slot 33)
    public static int MediaEvent_GetType(IntPtr mediaEvent, out uint eventType)
    {
        var vtbl = *(IntPtr**)mediaEvent;
        fixed (uint* pType = &eventType)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)vtbl[33])(mediaEvent, pType);
        }
    }

    // IMFSample::GetSampleTime (slot 35)
    public static int Sample_GetSampleTime(IntPtr sample, out long hnsTime)
    {
        var vtbl = *(IntPtr**)sample;
        fixed (long* pTime = &hnsTime)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)vtbl[35])(sample, pTime);
        }
    }

    // IMFSample::SetSampleTime (slot 36)
    public static int Sample_SetSampleTime(IntPtr sample, long hnsTime)
    {
        var vtbl = *(IntPtr**)sample;
        return ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)vtbl[36])(sample, hnsTime);
    }

    // IMFSample::SetSampleDuration (slot 38)
    public static int Sample_SetSampleDuration(IntPtr sample, long hnsDuration)
    {
        var vtbl = *(IntPtr**)sample;
        return ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)vtbl[38])(sample, hnsDuration);
    }

    // IMFSample::ConvertToContiguousBuffer (slot 41)
    public static int Sample_ConvertToContiguousBuffer(IntPtr sample, out IntPtr buffer)
    {
        var vtbl = *(IntPtr**)sample;
        fixed (IntPtr* pBuf = &buffer)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtbl[41])(sample, pBuf);
        }
    }

    // IMFSample::AddBuffer (slot 42)
    public static int Sample_AddBuffer(IntPtr sample, IntPtr buffer)
    {
        var vtbl = *(IntPtr**)sample;
        return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[42])(sample, buffer);
    }

    // IMFMediaBuffer::Lock (slot 3)
    public static int Buffer_Lock(IntPtr buffer, out IntPtr data, out uint maxLength, out uint currentLength)
    {
        var vtbl = *(IntPtr**)buffer;
        fixed (IntPtr* pData = &data)
        fixed (uint* pMax = &maxLength)
        fixed (uint* pCur = &currentLength)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)vtbl[3])(buffer, pData, pMax, pCur);
        }
    }

    // IMFMediaBuffer::Unlock (slot 4)
    public static int Buffer_Unlock(IntPtr buffer)
    {
        var vtbl = *(IntPtr**)buffer;
        return ((delegate* unmanaged[Stdcall]<IntPtr, int>)vtbl[4])(buffer);
    }

    // IMFMediaBuffer::SetCurrentLength (slot 6)
    public static int Buffer_SetCurrentLength(IntPtr buffer, uint length)
    {
        var vtbl = *(IntPtr**)buffer;
        return ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[6])(buffer, length);
    }

    // ICodecAPI::SetValue (slot 9)
    public static int CodecApi_SetUInt32(IntPtr codecApi, in Guid api, uint value)
    {
        var variant = new PROPVARIANT { vt = 19 /* VT_UI4 */, data1 = value };
        var vtbl = *(IntPtr**)codecApi;
        fixed (Guid* pApi = &api)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT*, int>)vtbl[9])(codecApi, pApi, &variant);
        }
    }

    public static int CodecApi_SetBool(IntPtr codecApi, in Guid api, bool value)
    {
        var variant = new PROPVARIANT { vt = 11 /* VT_BOOL */, data1 = value ? 0xFFFFUL : 0UL };
        var vtbl = *(IntPtr**)codecApi;
        fixed (Guid* pApi = &api)
        {
            return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT*, int>)vtbl[9])(codecApi, pApi, &variant);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_REGISTER_TYPE_INFO
    {
        public Guid guidMajorType;
        public Guid guidSubtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_OUTPUT_STREAM_INFO
    {
        public uint dwFlags;
        public uint cbSize;
        public uint cbAlignment;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MFT_OUTPUT_DATA_BUFFER
    {
        public uint dwStreamID;
        public IntPtr pSample;
        public uint dwStatus;
        public IntPtr pEvents;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public ulong data1;
        public ulong data2;
    }
}
