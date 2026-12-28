// libjpeg-turbo 3.2.2. One codec per stream, used from one thread.
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <turbojpeg.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#define API __declspec(dllexport)
#else
#define API
#endif

typedef struct {
    tjhandle codec;
    int w,h;
    unsigned char *pixels,*jpeg;
    size_t size;
#ifdef _WIN32
    HDC dc;
    HBITMAP dib;
    HGDIOBJ previous;
#endif
} Session;

API void jpeg_end(Session *s) {
    if(!s)return;
#ifdef _WIN32
    if(s->dc && s->previous)SelectObject(s->dc,s->previous);
    if(s->dib)DeleteObject(s->dib);
    if(s->dc)DeleteDC(s->dc);
#else
    free(s->pixels);
#endif
    if(s->codec)tj3Destroy(s->codec);
    tj3Free(s->jpeg);
    free(s);
}

API Session *jpeg_begin(int w,int h) {
    if(w<0 || h<0 || w>1920 || h>2160 || (!w)!=(!h))return NULL;
    Session *s=calloc(1,sizeof(Session));
    if(!s)return NULL;
    s->w=w;s->h=h;
    s->codec=tj3Init(w?TJINIT_COMPRESS:TJINIT_DECOMPRESS);
    if(!s->codec)goto error;
    if(!w) {
        if(tj3Set(s->codec,TJPARAM_MAXPIXELS,1920*2160) ||
           tj3Set(s->codec,TJPARAM_STOPONWARNING,1))goto error;
        return s;
    }
    if(tj3Set(s->codec,TJPARAM_SUBSAMP,TJSAMP_420) ||
       tj3Set(s->codec,TJPARAM_QUALITY,78))goto error;
#ifdef _WIN32
    BITMAPINFO b={0};
    b.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);
    b.bmiHeader.biWidth=w;b.bmiHeader.biHeight=-h;
    b.bmiHeader.biPlanes=1;b.bmiHeader.biBitCount=32;b.bmiHeader.biCompression=BI_RGB;
    s->dc=CreateCompatibleDC(NULL);
    if(!s->dc)goto error;
    s->dib=CreateDIBSection(s->dc,&b,DIB_RGB_COLORS,(void**)&s->pixels,NULL,0);
    if(!s->dib || !s->pixels)goto error;
    s->previous=SelectObject(s->dc,s->dib);
    if(!s->previous)goto error;
    SetStretchBltMode(s->dc,HALFTONE);
    SetBrushOrgEx(s->dc,0,0,NULL);
#else
    s->pixels=calloc(w*h,4);
    if(!s->pixels)goto error;
#endif
    return s;
error:
    jpeg_end(s);return NULL;
}

API int jpeg_frame(Session *s,int x,int y,int sw,int sh,int cx,int cy,unsigned char **result) {
    if(!s || !s->pixels || !result || sw<=0 || sh<=0)return 0;
#ifdef _WIN32
    HDC desktop=GetDC(NULL);
    if(!desktop)return 0;
    BOOL ok=(s->w==sw && s->h==sh)?
        BitBlt(s->dc,0,0,sw,sh,desktop,x,y,SRCCOPY):
        StretchBlt(s->dc,0,0,s->w,s->h,desktop,x,y,sw,sh,SRCCOPY);
    GdiFlush();
    ReleaseDC(NULL,desktop);
    if(!ok)return 0;
#else
    (void)x;(void)y;
#endif
    if(cx>=0 && cy>=0 && cx<sw && cy<sh) {
        cx=cx*s->w/sw;cy=cy*s->h/sh;
        for(int j=-3;j<=3;j++)for(int i=-3;i<=3;i++)
            if(i*i+j*j<=9 && (unsigned)(cx+i)<(unsigned)s->w && (unsigned)(cy+j)<(unsigned)s->h)
                ((uint32_t*)s->pixels)[(cy+j)*s->w+cx+i]=0xffff4500;
    }
    if(tj3Compress8(s->codec,s->pixels,s->w,s->w*4,s->h,TJPF_BGRX,&s->jpeg,&s->size)
       || s->size>8388608)return 0;
    *result=s->jpeg;return (int)s->size;
}

API int jpeg_info(Session *s,const unsigned char *src,int n,int *w,int *h){
    if(!s || !src || n<=0 || tj3DecompressHeader(s->codec,src,n))return 0;
    *w=tj3Get(s->codec,TJPARAM_JPEGWIDTH);*h=tj3Get(s->codec,TJPARAM_JPEGHEIGHT);
    return *w>0 && *h>0 && *w<=1920 && *h<=2160;
}
API int jpeg_read(Session *s,const unsigned char *src,int n,unsigned char *pixels,int pitch,int w,int h) {
    if(!s || !src || !pixels || n<=0 || w<=0 || h<=0 || w>1920 || h>2160 || pitch<4*w ||
       tj3Get(s->codec,TJPARAM_JPEGWIDTH)!=w || tj3Get(s->codec,TJPARAM_JPEGHEIGHT)!=h)return 0;
    return tj3Decompress8(s->codec,src,n,pixels,pitch,TJPF_BGRX)==0;
}
