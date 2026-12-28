// Windows 10/11 x64. No vendor SDK or external codec installation.
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <d3d11.h>
#include <d3d10.h>
#include <dxgi1_2.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mftransform.h>
#include <wmcodecdsp.h>
#include <codecapi.h>
#include <wrl/client.h>
#include <chrono>
#include <algorithm>
#include <cstring>
using Microsoft::WRL::ComPtr;
template<class T> using Ptr=ComPtr<T>;
using Tex=Ptr<ID3D11Texture2D>;
using Sample=Ptr<IMFSample>;
static void check(HRESULT hr) { if(FAILED(hr))throw hr; }
static void require(bool ok){if(!ok)throw E_FAIL;}
static constexpr LONGLONG period=10000000/60;

struct Runtime {
    Runtime(){
        check(CoInitializeEx(nullptr,COINIT_MULTITHREADED));
        HRESULT hr=MFStartup(MF_VERSION,MFSTARTUP_LITE);
        if(FAILED(hr)){CoUninitialize();throw hr;}
    }
    ~Runtime(){MFShutdown();CoUninitialize();}
};

struct Gpu {
    Ptr<ID3D11Device> device;
    Ptr<ID3D11DeviceContext> context;
    Ptr<ID3D11VideoDevice> video;
    Ptr<ID3D11VideoContext> processing;
    Ptr<ID3D11VideoProcessorEnumerator> types;
    Ptr<ID3D11VideoProcessor> processor;
    Ptr<IMFDXGIDeviceManager> manager;
    Ptr<IDXGIOutputDuplication> desktop;
    Tex source,converted,staging;
    UINT width,height;
    bool encoder;
    Gpu(UINT w,UINT h,bool capture):width(w),height(h),encoder(capture) {
        Ptr<IDXGIAdapter1> adapter;
        Ptr<IDXGIOutput1> output;
        if(capture) {
            Ptr<IDXGIFactory1> factory;
            check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
            for(UINT i=0;!output;i++) {
                check(factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf()));
                for(UINT j=0;;j++) {
                    Ptr<IDXGIOutput> out;
                    if(FAILED(adapter->EnumOutputs(j,&out)))break;
                    DXGI_OUTPUT_DESC d={};
                    if(SUCCEEDED(out->GetDesc(&d)) && d.AttachedToDesktop &&
                        d.DesktopCoordinates.left==0 && d.DesktopCoordinates.top==0) {
                        check(out.As(&output));break;
                    }
                }
            }
        }
        check(D3D11CreateDevice(adapter.Get(),capture?D3D_DRIVER_TYPE_UNKNOWN:D3D_DRIVER_TYPE_HARDWARE,
              nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT|D3D11_CREATE_DEVICE_VIDEO_SUPPORT,nullptr,0,
              D3D11_SDK_VERSION,&device,nullptr,&context));
        Ptr<ID3D10Multithread> mt;
        check(device.As(&mt));mt->SetMultithreadProtected(TRUE);
        check(device.As(&video));check(context.As(&processing));
        UINT cookie=0;
        check(MFCreateDXGIDeviceManager(&cookie,&manager));
        check(manager->ResetDevice(device.Get(),cookie));
        UINT iw=w,ih=h;
        if(capture){
            check(output->DuplicateOutput(device.Get(),&desktop));
            DXGI_OUTDUPL_DESC info={};desktop->GetDesc(&info);
            require(info.Rotation==DXGI_MODE_ROTATION_IDENTITY || info.Rotation==DXGI_MODE_ROTATION_UNSPECIFIED);
            iw=info.ModeDesc.Width;ih=info.ModeDesc.Height;
        }
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc={};
        desc.InputFrameFormat=D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        desc.InputFrameRate=desc.OutputFrameRate={60,1};
        desc.InputWidth=iw;desc.InputHeight=ih;desc.OutputWidth=w;desc.OutputHeight=h;
        desc.Usage=D3D11_VIDEO_USAGE_OPTIMAL_SPEED;
        check(video->CreateVideoProcessorEnumerator(&desc,&types));
        check(video->CreateVideoProcessor(types.Get(),0,&processor));
        RECT src={0,0,(LONG)iw,(LONG)ih},dst={0,0,(LONG)w,(LONG)h};
        processing->VideoProcessorSetStreamSourceRect(processor.Get(),0,TRUE,&src);
        processing->VideoProcessorSetStreamDestRect(processor.Get(),0,TRUE,&dst);
        processing->VideoProcessorSetStreamFrameFormat(processor.Get(),0,D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        processing->VideoProcessorSetStreamAutoProcessingMode(processor.Get(),0,FALSE);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE rgb={},yuv={};yuv.YCbCr_Matrix=1;
        processing->VideoProcessorSetStreamColorSpace(processor.Get(),0,capture?&rgb:&yuv);
        processing->VideoProcessorSetOutputColorSpace(processor.Get(),capture?&yuv:&rgb);
        if(!capture) {
            converted=texture(DXGI_FORMAT_B8G8R8A8_UNORM,false);
            staging=texture(DXGI_FORMAT_B8G8R8A8_UNORM,true);
        }
    }
    Tex texture(DXGI_FORMAT format,bool cpu) {
        D3D11_TEXTURE2D_DESC d={};
        d.Width=width;d.Height=height;d.Format=format;
        d.SampleDesc.Count=d.MipLevels=d.ArraySize=1;
        d.Usage=cpu?D3D11_USAGE_STAGING:D3D11_USAGE_DEFAULT;
        d.BindFlags=cpu?0:D3D11_BIND_RENDER_TARGET;
        d.CPUAccessFlags=cpu?D3D11_CPU_ACCESS_READ:0;
        Tex tex;check(device->CreateTexture2D(&d,nullptr,&tex));return tex;
    }
    bool acquire() {
        DXGI_OUTDUPL_FRAME_INFO frame={};Ptr<IDXGIResource> resource;
        HRESULT hr=desktop->AcquireNextFrame(source?0:12,&frame,&resource);
        if(hr==DXGI_ERROR_WAIT_TIMEOUT)return source.Get()!=nullptr;
        check(hr);
        struct Guard {IDXGIOutputDuplication* o; ~Guard(){o->ReleaseFrame();}} guard{desktop.Get()};
        Tex image;check(resource.As(&image));
        if(!source){
            D3D11_TEXTURE2D_DESC d={};image->GetDesc(&d);
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE;d.MiscFlags=0;
            d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=0;
            check(device->CreateTexture2D(&d,nullptr,&source));
        }
        context->CopyResource(source.Get(),image.Get());
        return true;
    }
    void convert(ID3D11Texture2D* from,UINT slice,ID3D11Texture2D* to) {
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC in={};
        in.ViewDimension=D3D11_VPIV_DIMENSION_TEXTURE2D;in.Texture2D.ArraySlice=slice;
        Ptr<ID3D11VideoProcessorInputView> iv;
        check(video->CreateVideoProcessorInputView(from,types.Get(),&in,&iv));
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out={};
        out.ViewDimension=D3D11_VPOV_DIMENSION_TEXTURE2D;
        Ptr<ID3D11VideoProcessorOutputView> ov;
        check(video->CreateVideoProcessorOutputView(to,types.Get(),&out,&ov));
        D3D11_VIDEO_PROCESSOR_STREAM stream={};stream.Enable=TRUE;stream.pInputSurface=iv.Get();
        check(processing->VideoProcessorBlt(processor.Get(),ov.Get(),0,1,&stream));
    }
    void copyRows(ID3D11Texture2D* texture,BYTE* output,UINT stride) {
        context->CopyResource(staging.Get(),texture);
        D3D11_MAPPED_SUBRESOURCE map={};
        check(context->Map(staging.Get(),0,D3D11_MAP_READ,0,&map));
        D3D11_TEXTURE2D_DESC desc={};texture->GetDesc(&desc);
        bool nv=desc.Format==DXGI_FORMAT_NV12;
        UINT rows=nv?height*3/2:height;
        for(UINT row=0;row<rows;row++)
            memcpy(output+row*stride,static_cast<BYTE*>(map.pData)+row*map.RowPitch,nv?width:width*4);
        context->Unmap(staging.Get(),0);
    }
};

static Ptr<IMFMediaType> media(GUID subtype,UINT w,UINT h) {
    Ptr<IMFMediaType> type;check(MFCreateMediaType(&type));
    check(type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
    check(type->SetGUID(MF_MT_SUBTYPE,subtype));
    check(MFSetAttributeSize(type.Get(),MF_MT_FRAME_SIZE,w,h));
    check(MFSetAttributeRatio(type.Get(),MF_MT_FRAME_RATE,60,1));
    check(MFSetAttributeRatio(type.Get(),MF_MT_PIXEL_ASPECT_RATIO,1,1));
    check(type->SetUINT32(MF_MT_INTERLACE_MODE,MFVideoInterlace_Progressive));
    return type;
}
static Sample sample(IMFMediaBuffer* buffer,LONGLONG pts) {
    Sample s;check(MFCreateSample(&s));check(s->AddBuffer(buffer));
    check(s->SetSampleTime(pts));check(s->SetSampleDuration(period));return s;
}
struct Locked {
    IMFMediaBuffer* b;BYTE* ptr=nullptr;DWORD len=0;
    Locked(IMFMediaBuffer* buffer):b(buffer){check(b->Lock(&ptr,nullptr,&len));}
    ~Locked(){b->Unlock();}
};
static void configure(IMFTransform* transform,const GUID& key,ULONG value,bool flag=false) {
    Ptr<ICodecAPI> api;
    if(FAILED(transform->QueryInterface(IID_ICodecAPI,reinterpret_cast<void**>(api.GetAddressOf()))))return;
    VARIANT v={};
    if(flag){v.vt=VT_BOOL;v.boolVal=value?VARIANT_TRUE:VARIANT_FALSE;}
    else{v.vt=VT_UI4;v.ulVal=value;}
    api->SetValue(&key,&v);
}
struct Catalog {
    IMFActivate** list=nullptr;UINT count=0;
    Catalog(){
        MFT_REGISTER_TYPE_INFO in={MFMediaType_Video,MFVideoFormat_NV12};
        MFT_REGISTER_TYPE_INFO out={MFMediaType_Video,MFVideoFormat_H264};
        check(MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER,MFT_ENUM_FLAG_HARDWARE|MFT_ENUM_FLAG_SORTANDFILTER,
                        &in,&out,&list,&count));
    }
    ~Catalog(){for(UINT i=0;i<count;i++)list[i]->Release();CoTaskMemFree(list);}
};
struct Codec {
    Runtime runtime;
    Gpu gpu;
    Ptr<IMFActivate> activation;
    Ptr<IMFTransform> mft;
    Ptr<IMFMediaEventGenerator> events;
    DWORD inId=0,outId=0;
    UINT w,h;
    long long submitted=0,produced=0;
    int requests=0,available=0;
    bool direct=false;
    Codec(UINT width,UINT height,int mode):gpu(width,height,mode!=0),w(width),h(height){
        if(mode==3) {
            gpu.converted=gpu.texture(DXGI_FORMAT_B8G8R8A8_UNORM,false);
            gpu.staging=gpu.texture(DXGI_FORMAT_B8G8R8A8_UNORM,true);
            return;
        }
        if(!mode){
            check(CoCreateInstance(CLSID_CMSH264DecoderMFT,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&mft)));
            setup(false,true);return;
        }
        Catalog candidates;
        for(UINT i=0;i<candidates.count;i++){
            activation=candidates.list[i];
            try {
                check(activation->ActivateObject(IID_PPV_ARGS(&mft)));
                setup(true,mode==1);return;
            }catch(HRESULT){
                events.Reset();mft.Reset();activation->ShutdownObject();activation.Reset();
            }
        }
        throw E_FAIL;
    }
    ~Codec(){
        if(mft){
            mft->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH,0);
            mft->ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING,0);
        }
        events.Reset();mft.Reset();
        if(activation)activation->ShutdownObject();
    }
    void setup(bool encode,bool useDevice) {
        Ptr<IMFAttributes> attrs;
        check(mft->GetAttributes(&attrs));
        if(encode){
            check(attrs->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK,TRUE));
            check(mft.As(&events));
        }
        attrs->SetUINT32(MF_LOW_LATENCY,TRUE);
        configure(mft.Get(),MF_LOW_LATENCY,1,true);
        inId=outId=0;
        if(mft->GetStreamIDs(1,&inId,1,&outId)==E_NOTIMPL)inId=outId=0;
        direct=useDevice;
        if(direct) {
            require(MFGetAttributeUINT32(attrs.Get(),MF_SA_D3D11_AWARE,FALSE));
            check(mft->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER,reinterpret_cast<ULONG_PTR>(gpu.manager.Get())));
        }
        auto h264=media(MFVideoFormat_H264,w,h);
        if(encode){
            const GUID bframes={STATIC_CODECAPI_AVEncMPVDefaultBPictureCount};
            const GUID gop={STATIC_CODECAPI_AVEncMPVGOPSize};
            const GUID speed={STATIC_CODECAPI_AVEncCommonQualityVsSpeed};
            const GUID rate={STATIC_CODECAPI_AVEncCommonRateControlMode};
            configure(mft.Get(),bframes,0);configure(mft.Get(),gop,120);
            configure(mft.Get(),speed,15);configure(mft.Get(),rate,0);
            check(h264->SetUINT32(MF_MT_AVG_BITRATE,w>=1600?22000000:14000000));
            check(h264->SetUINT32(MF_MT_MPEG2_PROFILE,77));
            check(mft->SetOutputType(outId,h264.Get(),0));
            auto nv=media(MFVideoFormat_NV12,w,h);
            check(nv->SetUINT32(MF_MT_DEFAULT_STRIDE,w));
            check(nv->SetUINT32(MF_MT_SAMPLE_SIZE,w*h*3/2));
            check(nv->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT,TRUE));
            check(mft->SetInputType(inId,nv.Get(),0));
            if(!direct){
                gpu.converted=gpu.texture(DXGI_FORMAT_NV12,false);
                gpu.staging=gpu.texture(DXGI_FORMAT_NV12,true);
            }
        }else{
            check(mft->SetInputType(inId,h264.Get(),0));
            decoderOutput();
        }
        check(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,0));
        check(mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM,0));
    }
    void decoderOutput(){
        for(UINT i=0;i<64;i++){
            Ptr<IMFMediaType> type;check(mft->GetOutputAvailableType(outId,i,&type));
            GUID subtype={};check(type->GetGUID(MF_MT_SUBTYPE,&subtype));
            if(subtype!=MFVideoFormat_NV12)continue;
            UINT x=0,y=0;check(MFGetAttributeSize(type.Get(),MF_MT_FRAME_SIZE,&x,&y));
            require(x==w && (y==h || y==(h+15u)/16*16));
            check(mft->SetOutputType(outId,type.Get(),0));return;
        }
        throw E_FAIL;
    }
    Sample output() {
        for(int pass=0;pass<3;pass++){
            MFT_OUTPUT_STREAM_INFO info={};check(mft->GetOutputStreamInfo(outId,&info));
            Sample owned;
            if(!(info.dwFlags&(MFT_OUTPUT_STREAM_PROVIDES_SAMPLES|MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))){
                Ptr<IMFMediaBuffer> buf;check(MFCreateMemoryBuffer(std::max<DWORD>(info.cbSize,w*h*2),&buf));
                owned=sample(buf.Get(),0);
            }
            MFT_OUTPUT_DATA_BUFFER out={};out.dwStreamID=outId;out.pSample=owned.Get();
            DWORD status=0;
            HRESULT hr=mft->ProcessOutput(0,1,&out,&status);
            if(out.pEvents)out.pEvents->Release();
            if(out.pSample!=owned.Get())owned.Attach(out.pSample);
            if(hr==MF_E_TRANSFORM_NEED_MORE_INPUT)return {};
            if(hr==MF_E_TRANSFORM_STREAM_CHANGE && !gpu.encoder){decoderOutput();continue;}
            check(hr);require(owned.Get()!=nullptr);return owned;
        }
        throw E_FAIL;
    }
    void poll(UINT timeout) {
        auto limit=std::chrono::steady_clock::now()+std::chrono::milliseconds(timeout);
        for(;;){
            Ptr<IMFMediaEvent> ev;
            HRESULT hr=events->GetEvent(MF_EVENT_FLAG_NO_WAIT,&ev);
            if(hr==MF_E_NO_EVENTS_AVAILABLE){
                if(available || (!submitted && requests) || std::chrono::steady_clock::now()>=limit)return;
                Sleep(1);continue;
            }
            check(hr);
            HRESULT status;check(ev->GetStatus(&status));check(status);
            MediaEventType type;check(ev->GetType(&type));
            if(type==METransformNeedInput)++requests;
            if(type==METransformHaveOutput)++available;
        }
    }
    int encode(BYTE* dest,int capacity) {
        poll(submitted?0:20);
        if(requests && submitted-produced<3 && gpu.acquire()){
            auto texture=direct?gpu.texture(DXGI_FORMAT_NV12,false):gpu.converted;
            gpu.convert(gpu.source.Get(),0,texture.Get());
            Ptr<IMFMediaBuffer> buf;
            if(direct){
                check(MFCreateDXGISurfaceBuffer(__uuidof(ID3D11Texture2D),texture.Get(),0,FALSE,&buf));
            } else {
                check(MFCreateMemoryBuffer(w*h*3/2,&buf));
                Locked map(buf.Get());gpu.copyRows(texture.Get(),map.ptr,w);
            }
            check(buf->SetCurrentLength(w*h*3/2));
            auto s=sample(buf.Get(),submitted*period);
            check(mft->ProcessInput(inId,s.Get(),0));submitted++;requests--;
        }
        if(!available)poll(9);
        if(!available)return 0;
        available--;
        auto s=output();if(!s)return 0;
        Ptr<IMFMediaBuffer> buf;check(s->ConvertToContiguousBuffer(&buf));
        Locked data(buf.Get());require(data.len>0 && data.len<=(DWORD)capacity);
        int prefix=0;
        if(!produced){
            Ptr<IMFMediaType> type;
            if(SUCCEEDED(mft->GetOutputCurrentType(outId,&type))){
                UINT size=0;
                if(SUCCEEDED(type->GetBlobSize(MF_MT_MPEG_SEQUENCE_HEADER,&size)) && size>3 && size<4096 &&
                   size+data.len<=(DWORD)capacity && SUCCEEDED(type->GetBlob(MF_MT_MPEG_SEQUENCE_HEADER,dest,size,nullptr))
                   && !dest[0] && !dest[1])prefix=size;
            }
        }
        memcpy(dest+prefix,data.ptr,data.len);produced++;return prefix+data.len;
    }
    int decode(BYTE* data,int n,BYTE* pixels,int stride){
        Ptr<IMFMediaBuffer> buf;check(MFCreateMemoryBuffer(n,&buf));
        {Locked lock(buf.Get());memcpy(lock.ptr,data,n);}
        check(buf->SetCurrentLength(n));
        auto input=sample(buf.Get(),submitted*period);
        check(mft->ProcessInput(inId,input.Get(),0));submitted++;
        Sample decoded=output();
        if(!decoded){require(submitted-produced<=3);return 0;}
        Ptr<IMFMediaBuffer> surface;check(decoded->GetBufferByIndex(0,&surface));
        Ptr<IMFDXGIBuffer> dx;check(surface.As(&dx));
        Tex texture;UINT sub=0;
        check(dx->GetResource(IID_PPV_ARGS(&texture)));check(dx->GetSubresourceIndex(&sub));
        gpu.convert(texture.Get(),sub,gpu.converted.Get());
        require(stride>=(int)w*4);gpu.copyRows(gpu.converted.Get(),pixels,stride);
        produced++;return 1;
    }
};
#define API extern "C" __declspec(dllexport)
API Codec* sl_open(int mode,int w,int h) {
    if(w<64||h<64||w>1920||h>2160||(w|h)&1)return nullptr;
    try{return new Codec(w,h,mode);}catch(...){return nullptr;}
}
API void sl_close(Codec* c){delete c;}
API int sl_encode(Codec* c,BYTE* dst,int capacity){
    try{return c->encode(dst,capacity);}catch(...){return -1;}
}
API int sl_capture(Codec* c,BYTE* pixels,int stride){
    try{
        Gpu& g=c->gpu;
        if(!g.acquire() || stride<(int)g.width*4)return 0;
        g.convert(g.source.Get(),0,g.converted.Get());
        g.copyRows(g.converted.Get(),pixels,stride);
        return 1;
    } catch(...){return -1;}
}
API int sl_decode(Codec* c,BYTE* data,int n,BYTE* pixels,int stride){
    try{return c->decode(data,n,pixels,stride);}catch(...){return -1;}
}
