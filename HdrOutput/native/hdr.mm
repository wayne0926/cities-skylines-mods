// Draws an EDR layer over the game: its 8-bit picture times the light from before tone mapping.
#import <AppKit/AppKit.h>
#import <Metal/Metal.h>
#import <QuartzCore/QuartzCore.h>
#include <atomic>
#include <mutex>
#import <objc/message.h>
#import <objc/runtime.h>
#include <string>

#define API extern "C" __attribute__((visibility("default")))

static std::mutex gLock;
static std::atomic<bool> gOn{false}, gHooked{false}, gAttaching{false};
static IMP gPresent, gCommit, gEncoder;
static id<MTLTexture> gFull;
static CAMetalLayer *gGame, *gOver;
static id<MTLTexture> gDepth, gDepthSrc;
static std::atomic<long> gDepthAt{0};
static std::string gDepthNote;
static id<MTLTexture> gScene, gCurve, gBare;
static id<MTLRenderPipelineState> gPso, gGainPso, gAoPso, gAobPso, gShotPso, gEdgePso, gLensPso;
static id<MTLComputePipelineState> gMeterPso;
static id<MTLBuffer> gMeter;
static id<MTLTexture> gAo[2], gFilm[3];
static std::atomic<int> gHold{0};
static id<MTLTexture> gGain;
static id<MTLLibrary> gLib;
static id<MTLBuffer> gNull;
static NSString *gSrc;
static float gP[96];
static std::atomic<float> gHead{1.f}, gPotential{1.f};
static std::atomic<long> gFrames{0}, gSkips{0};
static std::atomic<int> gRest{0};
static std::atomic<bool> gShown{false};
static std::atomic<double> gGpuMs{0};
static std::string gMsg, gDump;
static void *gPendingCB;
static id<CAMetalDrawable> gPendingDrawable;

static void say(NSString *s) {
    std::lock_guard<std::mutex> l(gLock);
    gMsg = s.UTF8String ?: "";
}

static BOOL build(id<MTLDevice> dev) {
    NSString *src;
    {
        std::lock_guard<std::mutex> l(gLock);
        src = gSrc;
    }
    if (!src)
        return NO;
    NSError *e = nil;
    id<MTLLibrary> lib = [dev newLibraryWithSource:src options:nil error:&e];
    if (!lib) {
        say([NSString stringWithFormat:@"shader: %@", e.localizedDescription]);
        return NO;
    }
    MTLRenderPipelineDescriptor *d = [MTLRenderPipelineDescriptor new];
    d.vertexFunction = [lib newFunctionWithName:@"vs"];
    d.fragmentFunction = [lib newFunctionWithName:@"fs"];
    d.colorAttachments[0].pixelFormat = MTLPixelFormatRGBA16Float;
    id<MTLRenderPipelineState> p = [dev newRenderPipelineStateWithDescriptor:d error:&e];
    if (!p) {
        say([NSString stringWithFormat:@"pipeline: %@", e.localizedDescription]);
        return NO;
    }
    d.fragmentFunction = [lib newFunctionWithName:@"gs"];
    d.colorAttachments[0].pixelFormat = MTLPixelFormatRGBA16Float;
    id<MTLRenderPipelineState> g = [dev newRenderPipelineStateWithDescriptor:d error:&e];
    if (!g) {
        say([NSString stringWithFormat:@"pipeline: %@", e.localizedDescription]);
        return NO;
    }
    id<MTLRenderPipelineState> c[5];
    const char *cn[5] = {"aos", "aob", "cs", "aa", "lens"};
    for (int i = 0; i < 5; i++) {
        d.fragmentFunction = [lib newFunctionWithName:@(cn[i])];
        d.colorAttachments[0].pixelFormat = i < 2 ? MTLPixelFormatRG16Float : MTLPixelFormatRGBA16Float;
        c[i] = [dev newRenderPipelineStateWithDescriptor:d error:&e];
        if (!c[i]) {
            say([NSString stringWithFormat:@"pipeline %s: %@", cn[i], e.localizedDescription]);
            return NO;
        }
    }
    id<MTLComputePipelineState> m = [dev newComputePipelineStateWithFunction:[lib newFunctionWithName:@"meter"] error:&e];
    if (!m) {
        say([NSString stringWithFormat:@"pipeline meter: %@", e.localizedDescription]);
        return NO;
    }
    std::lock_guard<std::mutex> l(gLock);
    gLib = lib;
    gPso = p;
    gGainPso = g;
    gAoPso = c[0];
    gAobPso = c[1];
    gShotPso = c[2];
    gEdgePso = c[3];
    gLensPso = c[4];
    gMeterPso = m;
    if (!gMeter)
        gMeter = [dev newBufferWithLength:16 options:MTLResourceStorageModeShared];
    return YES;
}

static void attach(CAMetalLayer *game) {
    if (gAttaching.exchange(true))
        return;
    dispatch_async(dispatch_get_main_queue(), ^{
      game.framebufferOnly = NO;
      CAMetalLayer *o = [CAMetalLayer layer];
      o.device = game.device;
      o.pixelFormat = MTLPixelFormatRGBA16Float;
      o.wantsExtendedDynamicRangeContent = YES;
      CGColorSpaceRef cs = CGColorSpaceCreateWithName(kCGColorSpaceExtendedLinearSRGB);
      o.colorspace = cs;
      CGColorSpaceRelease(cs);
      o.opaque = YES;
      o.framebufferOnly = YES;
      o.maximumDrawableCount = 3;
      o.allowsNextDrawableTimeout = YES;
      CGFloat k = ([NSApp mainWindow].screen ?: [NSScreen mainScreen]).backingScaleFactor;
      o.drawableSize = CGSizeMake(round(game.bounds.size.width * k), round(game.bounds.size.height * k));
      o.contentsScale = k;
      o.autoresizingMask = kCALayerWidthSizable | kCALayerHeightSizable;
      o.zPosition = 1000;
      o.hidden = YES;
      [CATransaction begin];
      [CATransaction setDisableActions:YES];
      o.frame = game.bounds;
      [game addSublayer:o];
      [CATransaction commit];
      {
          std::lock_guard<std::mutex> l(gLock);
          gGame = game;
          gOver = o;
      }
      CFStringRef n = game.colorspace ? CGColorSpaceCopyName(game.colorspace) : NULL;
      say([NSString stringWithFormat:@"attached: game layer %.0fx%.0f format %lu colorspace %@", game.drawableSize.width,
                                     game.drawableSize.height, (unsigned long)game.pixelFormat,
                                     n ? (__bridge NSString *)n : @"none"]);
      if (n)
          CFRelease(n);
    });
}

static void detach() {
    CAMetalLayer *o;
    {
        std::lock_guard<std::mutex> l(gLock);
        o = gOver;
        gOver = nil;
        gGame = nil;
    }
    [CATransaction begin];
    [CATransaction setDisableActions:YES];
    [o removeFromSuperlayer];
    [CATransaction commit];
    gShown = false;
    gRest = 0;
    gAttaching = false;
}

static void dumpTex(id<MTLCommandBuffer> cb, id<MTLTexture> t, NSString *path) {
    NSUInteger bpp = 0;
    switch (t.pixelFormat) {
    case MTLPixelFormatRGBA16Float:
        bpp = 8;
        break;
    case MTLPixelFormatBGRA8Unorm:
    case MTLPixelFormatBGRA8Unorm_sRGB:
    case MTLPixelFormatRGBA8Unorm:
    case MTLPixelFormatRGBA8Unorm_sRGB:
    case MTLPixelFormatRG11B10Float:
    case MTLPixelFormatRGB10A2Unorm:
    case MTLPixelFormatR32Float:
    case MTLPixelFormatDepth32Float:
    case MTLPixelFormatDepth32Float_Stencil8:
        bpp = 4;
        break;
    default:
        break;
    }
    if (!bpp)
        return;
    NSUInteger w = t.width, h = t.height, row = (w * bpp + 255) & ~255ull;
    bool z = t.pixelFormat == MTLPixelFormatDepth32Float || t.pixelFormat == MTLPixelFormatDepth32Float_Stencil8;
    id<MTLBuffer> b = [t.device newBufferWithLength:row * h options:MTLResourceStorageModeShared];
    id<MTLBlitCommandEncoder> e = [cb blitCommandEncoder];
    [e copyFromTexture:t
                     sourceSlice:0
                     sourceLevel:0
                    sourceOrigin:MTLOriginMake(0, 0, 0)
                      sourceSize:MTLSizeMake(w, h, 1)
                        toBuffer:b
               destinationOffset:0
          destinationBytesPerRow:row
        destinationBytesPerImage:row * h
                         options:z ? MTLBlitOptionDepthFromDepthStencil : MTLBlitOptionNone];
    [e endEncoding];
    unsigned long fmt = t.pixelFormat;
    [cb addCompletedHandler:^(id<MTLCommandBuffer>) {
      NSMutableData *d = [NSMutableData
          dataWithData:[[NSString stringWithFormat:@"%lu %lu %lu %lu\n", (unsigned long)w, (unsigned long)h, (unsigned long)row,
                                                   fmt] dataUsingEncoding:NSUTF8StringEncoding]];
      [d appendBytes:b.contents length:row * h];
      [d writeToFile:path atomically:YES];
    }];
}

static void show(CAMetalLayer *l, bool on) {
    if (gShown.exchange(on) == on)
        return;
    dispatch_async(dispatch_get_main_queue(), ^{
      if (on && !gOn)
          return;
      [CATransaction begin];
      [CATransaction setDisableActions:YES];
      l.hidden = !on;
      [CATransaction commit];
    });
}

static id<MTLTexture> need(id<MTLTexture> __strong &t, id<MTLDevice> dev, MTLPixelFormat f, NSUInteger w, NSUInteger h) {
    if (!t || t.width != w || t.height != h) {
        MTLTextureDescriptor *d = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:f width:w height:h mipmapped:NO];
        d.usage = MTLTextureUsageRenderTarget | MTLTextureUsageShaderRead;
        d.storageMode = MTLStorageModePrivate;
        t = [dev newTextureWithDescriptor:d];
    }
    return t;
}
static void pass(id<MTLCommandBuffer> cb, id<MTLRenderPipelineState> ps, id<MTLTexture> dst, const float *p,
                 std::initializer_list<id<MTLTexture>> in) {
    MTLRenderPassDescriptor *r = [MTLRenderPassDescriptor renderPassDescriptor];
    r.colorAttachments[0].texture = dst;
    r.colorAttachments[0].loadAction = MTLLoadActionDontCare;
    r.colorAttachments[0].storeAction = MTLStoreActionStore;
    id<MTLRenderCommandEncoder> e = [cb renderCommandEncoderWithDescriptor:r];
    [e setRenderPipelineState:ps];
    int i = 0;
    for (id<MTLTexture> t : in) {
        if (t)
            [e setFragmentTexture:t atIndex:i];
        i++;
    }
    [e setVertexTexture:gCurve atIndex:2];
    [e setVertexBytes:p length:96 * 4 atIndex:0];
    [e setFragmentBytes:p length:96 * 4 atIndex:0];
    [e setFragmentBuffer:gMeter offset:0 atIndex:1];
    [e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];
    [e endEncoding];
}
// cinema pass
static id<MTLTexture> photograph(id<MTLCommandBuffer> cb, const float *p, id<MTLTexture> sdr, id<MTLTexture> scene,
                                 id<MTLTexture> bare, id<MTLTexture> z) {
    id<MTLDevice> dev = scene.device;
    NSUInteger w = scene.width, h = scene.height;
    static double last;
    if (CACurrentMediaTime() - last > .5)
        ((float *)gMeter.contents)[1] = 0;
    last = CACurrentMediaTime();
    id<MTLComputeCommandEncoder> c = [cb computeCommandEncoder];
    [c setComputePipelineState:gMeterPso];
    [c setTexture:scene atIndex:0];
    [c setTexture:z atIndex:1];
    [c setBytes:p length:96 * 4 atIndex:0];
    [c setBuffer:gMeter offset:0 atIndex:1];
    [c dispatchThreads:MTLSizeMake(1, 1, 1) threadsPerThreadgroup:MTLSizeMake(1, 1, 1)];
    [c endEncoding];
    if (p[44] > 0) {
        pass(cb, gAoPso, need(gAo[0], dev, MTLPixelFormatRG16Float, w / 2, h / 2), p, {z});
        pass(cb, gAobPso, need(gAo[1], dev, MTLPixelFormatRG16Float, w / 2, h / 2), p, {gAo[0]});
    }
    pass(cb, gShotPso, need(gFilm[0], dev, MTLPixelFormatRGBA16Float, w, h), p,
         {sdr, scene, z, bare, need(gAo[1], dev, MTLPixelFormatRG16Float, w / 2, h / 2)});
    pass(cb, gEdgePso, need(gFilm[1], dev, MTLPixelFormatRGBA16Float, w, h), p, {gFilm[0]});
    if (p[51] <= 0 && p[52] <= 0)
        return gFilm[1];
    pass(cb, gLensPso, need(gFilm[2], dev, MTLPixelFormatRGBA16Float, w, h), p, {gFilm[1], nil, z});
    return gFilm[2];
}
static void compose(id<MTLCommandQueue> queue, id<CAMetalDrawable> drawable, id<MTLTexture> full) {
    id<MTLTexture> sdr = full ?: drawable.texture, scene, curve, bare, depth;
    CAMetalLayer *over;
    id<MTLRenderPipelineState> pso;
    float p[96];
    std::string dump;
    {
        std::lock_guard<std::mutex> l(gLock);
        scene = gScene;
        curve = gCurve;
        bare = gBare;
        depth = gFrames.load() - gDepthAt.load() <= 2 ? gDepth : nil;
        if (!curve || !bare)
            scene = nil;
        over = gOver;
        pso = gPso;
        memcpy(p, gP, sizeof p);
        dump.swap(gDump);
    }
    if (!over || sdr.framebufferOnly) {
        gSkips++;
        return;
    }
    if (!pso) {
        if (!build(sdr.device)) {
            gSkips++;
            return;
        }
        std::lock_guard<std::mutex> l(gLock);
        pso = gPso;
    }
    if (p[43] > 0 && (!scene || !depth || depth.width != scene.width || depth.height != scene.height)) {
        if (gHold++ < 12 && dump.empty())
            return;
        p[43] = 0;
    } else
        gHold = 0;
    if (gRest > 0) {
        gRest--;
        gSkips++;
        return;
    }
    CFTimeInterval t0 = CACurrentMediaTime();
    id<CAMetalDrawable> out = [over nextDrawable];
    if (!out || CACurrentMediaTime() - t0 > .5) {
        gSkips++;
        gRest = 120;
        show(over, false);
        return;
    }
    p[25] = out.texture.width;
    p[26] = out.texture.height;
    p[0] = gHead.load();
    p[1] = gPotential.load();
    p[2] = scene ? 1.f : 0.f;
    p[3] = (float)(gFrames.load() & 1023);
    id<MTLCommandBuffer> cb = [queue commandBuffer];
    cb.label = @"cshdr";
    MTLRenderPassDescriptor *rp = [MTLRenderPassDescriptor renderPassDescriptor];
    rp.colorAttachments[0].loadAction = MTLLoadActionDontCare;
    rp.colorAttachments[0].storeAction = MTLStoreActionStore;
    id<MTLTexture> film = p[43] > 0 ? photograph(cb, p, sdr, scene, bare, depth) : nil;
    if (scene && p[43] < 1) {
        if (!gGain || gGain.width != scene.width || gGain.height != scene.height) {
            MTLTextureDescriptor *td = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA16Float
                                                                                          width:scene.width
                                                                                         height:scene.height
                                                                                      mipmapped:NO];
            td.usage = MTLTextureUsageRenderTarget | MTLTextureUsageShaderRead;
            td.storageMode = MTLStorageModePrivate;
            gGain = [scene.device newTextureWithDescriptor:td];
        }
        id<MTLRenderPipelineState> gp;
        {
            std::lock_guard<std::mutex> l(gLock);
            gp = gGainPso;
        }
        rp.colorAttachments[0].texture = gGain;
        id<MTLRenderCommandEncoder> e = [cb renderCommandEncoderWithDescriptor:rp];
        [e setRenderPipelineState:gp];
        [e setFragmentTexture:sdr atIndex:0];
        [e setFragmentTexture:scene atIndex:1];
        [e setFragmentTexture:curve atIndex:2];
        [e setFragmentTexture:bare atIndex:3];
        [e setVertexTexture:curve atIndex:2];
        [e setVertexBytes:p length:sizeof p atIndex:0];
        [e setFragmentBytes:p length:sizeof p atIndex:0];
        [e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];
        [e endEncoding];
    }
    id<MTLTexture> off = nil;
    if (!dump.empty()) {
        MTLTextureDescriptor *td = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatRGBA16Float
                                                                                      width:out.texture.width
                                                                                     height:out.texture.height
                                                                                  mipmapped:NO];
        td.usage = MTLTextureUsageRenderTarget | MTLTextureUsageShaderRead;
        td.storageMode = MTLStorageModePrivate;
        off = [sdr.device newTextureWithDescriptor:td];
    }
    for (int i = 0; i < (off ? 2 : 1); i++) {
        rp.colorAttachments[0].texture = i ? off : out.texture;
        id<MTLRenderCommandEncoder> e = [cb renderCommandEncoderWithDescriptor:rp];
        [e setRenderPipelineState:pso];
        [e setFragmentTexture:sdr atIndex:0];
        [e setFragmentTexture:(scene && p[43] < 1 ? gGain : sdr) atIndex:1];
        [e setFragmentTexture:(film ?: sdr) atIndex:2];
        [e setVertexTexture:(curve ?: sdr) atIndex:2];
        [e setVertexBytes:p length:sizeof p atIndex:0];
        [e setFragmentBytes:p length:sizeof p atIndex:0];
        [e drawPrimitives:MTLPrimitiveTypeTriangle vertexStart:0 vertexCount:3];
        [e endEncoding];
    }
    if (off) {
        NSString *b = [NSString stringWithUTF8String:dump.c_str()];
        dumpTex(cb, sdr, [b stringByAppendingString:@".sdr"]);
        if (scene) {
            dumpTex(cb, scene, [b stringByAppendingString:@".scene"]);
            dumpTex(cb, bare, [b stringByAppendingString:@".bare"]);
            dumpTex(cb, curve, [b stringByAppendingString:@".curve"]);
            say([NSString stringWithFormat:@"depth %lux%lu format %lu", (unsigned long)gDepth.width, (unsigned long)gDepth.height,
                                           (unsigned long)gDepth.pixelFormat]);
            if (depth)
                dumpTex(cb, depth, [b stringByAppendingString:@".depth"]);
            [[NSData dataWithBytes:p length:sizeof p] writeToFile:[b stringByAppendingString:@".params"] atomically:YES];
        }
        dumpTex(cb, off, [b stringByAppendingString:@".out"]);
    }
    [cb addCompletedHandler:^(id<MTLCommandBuffer> c) {
      (void)drawable;
      (void)sdr;
      gGpuMs = gGpuMs.load() * .95 + (c.GPUEndTime - c.GPUStartTime) * 1000 * .05;
      if (c.error)
          say([NSString stringWithFormat:@"gpu: %@", c.error.localizedDescription]);
    }];
    [cb presentDrawable:out];
    [cb commit];
    gFrames++;
    show(over, true);
}

static id hEncoder(id self, SEL cmd, MTLRenderPassDescriptor *d) {
    if (gOn && gP[42] > 0) {
        id<MTLTexture> z = d.depthAttachment.texture, light = gScene;
        if (light && z && z.width == light.width && z.height == light.height && z.sampleCount == 1 &&
            z.storageMode != MTLStorageModeMemoryless) {
            if (d.depthAttachment.storeAction == MTLStoreActionDontCare)
                d.depthAttachment.storeAction = MTLStoreActionStore;
            gDepthSrc = z;
        }
        if (light && d.colorAttachments[0].texture == light && gDepthSrc) {
            id<MTLTexture> s = gDepthSrc;
            gDepthSrc = nil;
            if (!gDepth || gDepth.width != s.width || gDepth.height != s.height || gDepth.pixelFormat != s.pixelFormat) {
                MTLTextureDescriptor *t = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:s.pixelFormat
                                                                                             width:s.width
                                                                                            height:s.height
                                                                                         mipmapped:NO];
                t.usage = MTLTextureUsageShaderRead;
                t.storageMode = MTLStorageModePrivate;
                gDepth = [s.device newTextureWithDescriptor:t];
            }
            id<MTLBlitCommandEncoder> b = [(id<MTLCommandBuffer>)self blitCommandEncoder];
            [b copyFromTexture:s
                      sourceSlice:0
                      sourceLevel:0
                     sourceOrigin:MTLOriginMake(0, 0, 0)
                       sourceSize:MTLSizeMake(s.width, s.height, 1)
                        toTexture:gDepth
                 destinationSlice:0
                 destinationLevel:0
                destinationOrigin:MTLOriginMake(0, 0, 0)];
            [b endEncoding];
            gDepthAt = gFrames.load();
        }
    }
    if (gOn) {
        MTLRenderPassColorAttachmentDescriptor *a = d.colorAttachments[0];
        id<MTLTexture> t = a.resolveTexture ?: a.texture;
        if (t && t.width == (NSUInteger)gP[10] && t.height == (NSUInteger)gP[11] && t.textureType == MTLTextureType2D &&
            !t.framebufferOnly) {
            MTLPixelFormat f = t.pixelFormat;
            if (f == MTLPixelFormatBGRA8Unorm || f == MTLPixelFormatBGRA8Unorm_sRGB || f == MTLPixelFormatRGBA8Unorm ||
                f == MTLPixelFormatRGBA8Unorm_sRGB)
                gFull = t;
        }
    }
    return ((id (*)(id, SEL, id))gEncoder)(self, cmd, d);
}

static void hPresent(id self, SEL cmd, id<MTLDrawable> d) {
    if (gOn && [(id)d conformsToProtocol:@protocol(CAMetalDrawable)]) {
        id<CAMetalDrawable> c = (id<CAMetalDrawable>)d;
        CAMetalLayer *l = c.layer, *game, *over;
        {
            std::lock_guard<std::mutex> k(gLock);
            game = gGame;
            over = gOver;
        }
        if (l != over) {
            if (!game)
                attach(l);
            else if (l != game)
                dispatch_async(dispatch_get_main_queue(), ^{
                  detach();
                });
            else {
                gPendingDrawable = c;
                gPendingCB = (__bridge void *)self;
            }
        }
    }
    ((void (*)(id, SEL, id))gPresent)(self, cmd, d);
}

static void hCommit(id self, SEL cmd) {
    id<CAMetalDrawable> d = nil;
    id<MTLCommandQueue> q = nil;
    if (gPendingCB == (__bridge void *)self) {
        d = gPendingDrawable;
        gPendingDrawable = nil;
        gPendingCB = NULL;
        q = ((id<MTLCommandBuffer>)self).commandQueue;
    }
    ((void (*)(id, SEL))gCommit)(self, cmd);
    if (d && q && gOn)
        @autoreleasepool {
            @try {
                id<MTLTexture> f = gFull;
                gFull = nil;
                compose(q, d, f == d.texture ? nil : f);
            } @catch (NSException *x) {
                gOn = false;
                say([@"stopped: " stringByAppendingString:x.description]);
            }
        }
}

API int cshdr_version() { return 1; }
API void cshdr_shader(const char *src) {
    std::lock_guard<std::mutex> l(gLock);
    gSrc = [NSString stringWithUTF8String:src];
    gPso = nil;
    gMsg = "";
}
API void cshdr_params(const float *p, int n) {
    std::lock_guard<std::mutex> l(gLock);
    for (int i = 0; i < n && i + 4 < 96; i++)
        gP[i + 4] = p[i];
}
API void cshdr_scene(void *tex) {
    std::lock_guard<std::mutex> l(gLock);
    gScene = tex ? (__bridge id<MTLTexture>)tex : nil;
}
API void cshdr_bare(void *tex) {
    std::lock_guard<std::mutex> l(gLock);
    gBare = tex ? (__bridge id<MTLTexture>)tex : nil;
}
API void cshdr_curve(void *tex) {
    std::lock_guard<std::mutex> l(gLock);
    gCurve = tex ? (__bridge id<MTLTexture>)tex : nil;
}
API void cshdr_dump(const char *base) {
    std::lock_guard<std::mutex> l(gLock);
    gDump = base;
}
// main thread
API void cshdr_tick() {
    NSScreen *s = [NSApp mainWindow].screen ?: [NSScreen mainScreen];
    CAMetalLayer *g, *o;
    {
        std::lock_guard<std::mutex> l(gLock);
        g = gGame;
        o = gOver;
    }
    if (o) {
        CGFloat k = s.backingScaleFactor;
        CGSize z = CGSizeMake(round(g.bounds.size.width * k), round(g.bounds.size.height * k));
        if (z.width > 0 && z.height > 0 && !CGSizeEqualToSize(z, o.drawableSize)) {
            [CATransaction begin];
            [CATransaction setDisableActions:YES];
            o.frame = g.bounds;
            o.contentsScale = k;
            o.drawableSize = z;
            [CATransaction commit];
        }
    }
    gHead = (float)s.maximumExtendedDynamicRangeColorComponentValue;
    gPotential = (float)s.maximumPotentialExtendedDynamicRangeColorComponentValue;
}
API int cshdr_on() {
    if (!gHooked) {
        id<MTLDevice> dev = MTLCreateSystemDefaultDevice();
        id<MTLCommandBuffer> cb = [[dev newCommandQueue] commandBuffer];
        Class c = object_getClass(cb);
        Method a = class_getInstanceMethod(c, @selector(presentDrawable:)), b = class_getInstanceMethod(c, @selector(commit)),
               g = class_getInstanceMethod(c, @selector(renderCommandEncoderWithDescriptor:));
        if (!a || !b || !g) {
            say(@"no presentDrawable: / commit");
            return 0;
        }
        gPresent = method_getImplementation(a);
        gCommit = method_getImplementation(b);
        gEncoder = method_getImplementation(g);
        method_setImplementation(a, (IMP)hPresent);
        method_setImplementation(b, (IMP)hCommit);
        method_setImplementation(g, (IMP)hEncoder);
        gHooked = true;
        [cb commit];
    }
    gFrames = 0;
    gSkips = 0;
    gGpuMs = 0;
    gOn = true;
    return 1;
}
API void cshdr_off() {
    gOn = false;
    detach();
}
API int cshdr_status(char *buf, int n) {
    std::lock_guard<std::mutex> l(gLock);
    return snprintf(buf, n, "on=%d hooked=%d frames=%ld skips=%ld gpuMs=%.2f headroom=%.2f potential=%.2f scene=%s msg=%s",
                    (int)gOn, (int)gHooked, gFrames.load(), gSkips.load(), gGpuMs.load(), gHead.load(), gPotential.load(),
                    gScene ? [NSString stringWithFormat:@"%lux%lu/%lu", (unsigned long)gScene.width, (unsigned long)gScene.height,
                                                        (unsigned long)gScene.pixelFormat]
                                 .UTF8String
                           : "none",
                    gMsg.c_str());
}
