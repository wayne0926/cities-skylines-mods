#include <metal_stdlib>
using namespace metal;
// gs: gain per pixel at game size. fs: picture scaled to the screen, times gain.
// P: 0 headroom now, 1 potential, 2 has scene, 3 frame | 6,7 scene view's left/top in picture pixels, 8,9 its size | 10,11
// picture size 16 strength, 17 peak (x SDR white), 18 extra push for highlights, 19/20 interface guard from/to, 21 colour kept in
// highlights, 22 sharpness, 23 debug, 24 split | 25,26 output size | 27 depth of the whole picture, 28 brightness it starts from,
// 29 extra colour
struct V {
    float4 p [[position]];
    float B [[flat]];
    float s0 [[flat]];
};
constexpr sampler li(filter::linear, address::clamp_to_edge);
static half lum(half3 c) { return dot(c, half3(.2126h, .7152h, .0722h)); }
static half3 enc(half3 c) { return sqrt(max(c, 0.h)); }
static float at(float v) { return (clamp((log2(max(v, 1e-6)) + 8) / 14, 0.0, 1.0) * 255 + .5) / 256; }
static half3 curve(texture2d<half> c, float v) { return c.sample(li, float2(at(v), .5)).rgb; }
static float lightOf(float3 s) { return mix(dot(s, float3(.2126, .7152, .0722)), max(s.r, max(s.g, s.b)), .35); }
static half game(texture2d<half> cv, float3 s) { return lum(half3(curve(cv, s.r).r, curve(cv, s.g).g, curve(cv, s.b).b)); }
static float gainAt(texture2d<half> cv, float L, float B, float s0, float push) {
    if (L <= s0)
        return 1;
    float shown = max(float(lum(curve(cv, L))), 1e-3);
    return max(B * L * (push > 0 ? pow(L / s0, push) : 1) / shown, 1.0);
}
vertex V vs(uint i [[vertex_id]], texture2d<float> cv [[texture(2)]], constant float *P [[buffer(0)]]) {
    V o;
    float2 q = float2((i << 1) & 2, i & 2);
    o.p = float4(q * 2 - 1, 0, 1);
    o.B = 1;
    o.s0 = 1;
    if (P[2] > .5) {
        float b = 0;
        for (uint k = 100; k < 256; k += 2) {
            float s = exp2(-8 + 14 * float(k) / 255), r = dot(cv.read(uint2(k, 0)).rgb, float3(.2126, .7152, .0722)) / s;
            if (r > b) {
                b = r;
                o.s0 = s;
            }
        }
        o.B = b;
    }
    return o;
}
fragment half4 gs(V in [[stage_in]], texture2d<half> sdr [[texture(0)]], texture2d<float> scene [[texture(1)]],
                  texture2d<half> cv [[texture(2)]], texture2d<half> bare [[texture(3)]], constant float *P [[buffer(0)]]) {
    uint2 q = uint2(in.p.xy), u = q + uint2(P[6], P[7]);
    half3 b = bare.read(q).rgb;
    half3 d3 = abs(enc(sdr.read(u).rgb) - enc(b));
    float city = 1 - smoothstep(P[19], P[20], float(max(d3.r, max(d3.g, d3.b))));
    if (city <= 0)
        return half4(1, 1, 1, 0);
    float peak = max(min(P[17], P[0] * .95), 1.0), is = lum(b), gain = 1, hueIn = 0;
    float3 o = float3(b);
    if (max(b.r, max(b.g, b.b)) > .25h) {
        int2 hiEdge = int2(P[8], P[9]) - 1, c = int2(q.x, hiEdge.y - int(q.y));
        float3 s = scene.read(uint2(c)).rgb, lo = s, hi = s;
        float L = lightOf(s), l0 = L, l1 = L;
        const int2 D[4] = {int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1)};
        for (int i = 0; i < 4; i++) {
            float3 n = scene.read(uint2(clamp(c + D[i], int2(0), hiEdge))).rgb;
            float l = lightOf(n);
            if (l < l0) {
                l0 = l;
                lo = n;
            }
            if (l > l1) {
                l1 = l;
                hi = n;
            }
        }
        if (l1 > in.s0) {
            gain = gainAt(cv, L, in.B, in.s0, P[18]);
            // edge pixel, blend both sides
            float edge = l1 - l0 < .02 ? 0 : smoothstep(.04, .12, abs(sqrt(is) - sqrt(float(game(cv, s)))));
            if (edge > 0) {
                float f0 = game(cv, lo), f1 = game(cv, hi), a = clamp((is - f0) / max(f1 - f0, 1e-3), 0.0, 1.0);
                gain = mix(
                    gain,
                    max(mix(f0 * gainAt(cv, l0, in.B, in.s0, P[18]), f1 * min(gainAt(cv, l1, in.B, in.s0, P[18]), 2 * peak), a) /
                            max(is, 1e-3),
                        1.0),
                    edge);
            }
            gain = mix(1.0, gain, P[16]);
            hueIn = P[21] * (1 - edge) * smoothstep(1.0, 3.0, gain);
            float m = max(s.r, max(s.g, s.b));
            o = mix(o, s / max(m, 1e-4) * max(o.r, max(o.g, o.b)), hueIn);
        }
    }
    float Y = is * gain, room = clamp(log2(peak) / 1.85, 0.0, 1.15), k = peak * .5;
    Y *= Y > P[28] ? pow(Y / P[28], .3 * P[27] * room) : 1;
    if (Y > k)
        Y = k + (Y - k) / (1 + (Y - k) / max(peak - k, 1e-3));
    o *= Y / max(is, 1e-4);
    float top = max(o.r, max(o.g, o.b));
    if (top > peak)
        o = mix(o * (peak / top), float3(min(Y, peak)), .25);
    return half4(half3(mix(float3(1), clamp(o / max(float3(b), 1e-3), 0.0, 40.0), city)), city);
}
// cinema mode
// P: 43 how far in (0..1), 44 corner shadow, 45 contrast, 46 exposure, 47 near, 48 far, 49/50 tan of half the view up/across, 51
// shutter (part of a frame), 52 f-number (0 = all sharp), 53 focus in m (0 = what is in the middle), 54 corner falloff, 55 grain,
// 56-59 ridden object in view space + its radius (does not smear), 60-75 view space -> last frame's screen, 76 seconds since the
// last frame, 77 colour crosstalk, 78 most exposure gained in the dark, 79 bar height, 80 grain seed, 81 fade to black, 82-84
// tail of the ridden object in view space (56-58 its nose)
static float eye(depth2d<float> z, int2 c, constant float *P) {
    return 1 / (z.read(uint2(c)) * (1 / P[47] - 1 / P[48]) + 1 / P[48]);
}
static float3 pos(depth2d<float> z, int2 c, float2 sz, constant float *P) {
    float e = eye(z, c, P);
    float2 n = (float2(c) + .5) / sz * 2 - 1;
    return float3(n.x * P[50] * e, n.y * P[49] * e, -e);
}
static float ign(float2 p) { return fract(52.9829189 * fract(dot(p, float2(.06711056, .00583715)))); }
// exposure and autofocus
kernel void meter(texture2d<float> scene [[texture(0)]], depth2d<float> z [[texture(1)]], device float4 *m [[buffer(1)]],
                  constant float *P [[buffer(0)]], uint i [[thread_position_in_grid]]) {
    float a = 0, w = 0;
    float2 sz = float2(scene.get_width(), scene.get_height());
    for (int y = 0; y < 18; y++)
        for (int x = 0; x < 32; x++) {
            float2 g = (float2(x, y) + .5) / float2(32, 18), d = g - .5;
            float3 c = min(scene.read(uint2(g * sz)).rgb, 4.0);
            float k = exp(-3 * dot(d, d));
            a += k * log2(dot(c, float3(.2126, .7152, .0722)) + 1e-3);
            w += k;
        }
    a /= w;
    float f = 1e9;
    for (int y = -2; y <= 2; y++)
        for (int x = -2; x <= 2; x++) {
            float e = eye(z, int2(sz * .5 + float2(x, y) * sz.y * .02), P);
            f = min(f, e);
        }
    if (P[53] > 0)
        f = P[53];
    f = log2(clamp(f, .5, 20000.0));
    bool first =
        m[0].y < .5 || (as_type<uint>(m[0].x) & 0x7f800000) == 0x7f800000 || (as_type<uint>(m[0].z) & 0x7f800000) == 0x7f800000;

    m[0] =
        first ? float4(a, 1, f, 0) : float4(mix(m[0].x, a, 1 - exp(-P[76] / 1.2)), 1, mix(m[0].z, f, 1 - exp(-P[76] / .28)), 0);
}
// ambient occlusion
fragment float2 aos(V in [[stage_in]], depth2d<float> z [[texture(0)]], constant float *P [[buffer(0)]]) {
    float2 sz = float2(z.get_width(), z.get_height());
    int2 q = int2(in.p.xy) * 2, hi = int2(sz) - 1;
    float3 p = pos(z, q, sz, P);
    float e = -p.z;
    if (e > 2500)
        return float2(1, e);
    float3 r = pos(z, min(q + int2(2, 0), hi), sz, P) - p, l = p - pos(z, max(q - int2(2, 0), int2(0)), sz, P),
           u = pos(z, min(q + int2(0, 2), hi), sz, P) - p, d = p - pos(z, max(q - int2(0, 2), int2(0)), sz, P);
    float3 dx = abs(r.z) < abs(l.z) ? r : l, dy = abs(u.z) < abs(d.z) ? u : d, n = normalize(cross(dx, dy));
    float a0 = ign(in.p.xy) * 6.2831853, sum = 0;
    for (int k = 0; k < 2; k++) {
        float R = k ? clamp(e * .16, 4.0, 30.0) : clamp(e * .03, .5, 5.0), px = R / (e * P[49]) * sz.y * .5, s = 0;
        for (int i = 0; i < 8; i++) {
            float t = (i + .5) / 8, a = a0 + i * 2.3999632 + k * 1.3;
            int2 c = q + int2(float2(cos(a), sin(a)) * px * sqrt(t));
            if (any(c < 0) || any(c > hi))
                continue;
            float3 v = pos(z, c, sz, P) - p;
            float vv = dot(v, v), f = saturate(1 - vv / (R * R));
            s += f * saturate((dot(v, n) - .0015 * e) / sqrt(vv + 1e-3) - .06);
        }
        sum += s / 8 * (k ? 3.6 : 3.0);
    }
    return float2(exp(-1.15 * sum), e);
}
fragment float2 aob(V in [[stage_in]], texture2d<float> a [[texture(0)]]) {
    int2 q = int2(in.p.xy), hi = int2(a.get_width(), a.get_height()) - 1;
    float e = a.read(uint2(q)).g, s = 0, w = 0;
    for (int y = -2; y <= 2; y++)
        for (int x = -2; x <= 2; x++) {
            float2 t = a.read(uint2(clamp(q + int2(x, y), int2(0), hi))).rg;
            float k = exp(-abs(t.g - e) / (e * .015 + .05) * 1.5) * (1 - .12 * (abs(x) + abs(y)));
            s += t.r * k;
            w += k;
        }
    return float2(s / w, e);
}
constant float3x3 one3 = float3x3(1);
static float3 expose(float3 s, float n, float pk) {
    float3 x = pow(max(s, 0.0), n);
    return pk * x / (x + 2.698 * pk / 3.4);
}
// cinema pass
fragment half4 cs(V in [[stage_in]], texture2d<half> sdr [[texture(0)]], texture2d<float> scene [[texture(1)]],
                  depth2d<float> z [[texture(2)]], texture2d<half> bare [[texture(3)]], texture2d<float> ao [[texture(4)]],
                  constant float *P [[buffer(0)]], constant float4 *m [[buffer(1)]]) {
    int2 q = int2(in.p.xy), sz = int2(scene.get_width(), scene.get_height()), c = int2(q.x, sz.y - 1 - q.y);
    half3 b = bare.read(uint2(q)).rgb, d3 = abs(enc(sdr.read(uint2(q) + uint2(P[6], P[7])).rgb) - enc(b));
    float city = 1 - smoothstep(P[19], P[20], float(max(d3.r, max(d3.g, d3.b))));
    float3 s = min(scene.read(uint2(c)).rgb, 48.0);
    float L = dot(s, float3(.2126, .7152, .0722));
    if (P[44] > 0) {
        float e = eye(z, c, P), w = 0, t = 0;
        float2 h = (float2(c) + .5) / 2 - .5;
        int2 h0 = int2(floor(h)), hh = int2(ao.get_width(), ao.get_height()) - 1;
        float2 f = fract(h);
        for (int i = 0; i < 4; i++) {
            int2 o = int2(i & 1, i >> 1);
            float2 a = ao.read(uint2(clamp(h0 + o, int2(0), hh))).rg;
            float k = ((o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y) + .02) * exp(-abs(a.g - e) / (e * .02 + .05));
            t += a.r * k;
            w += k;
        }
        float a = w > 1e-4 ? t / w : 1;
        a = mix(1.0, a, P[44] * (1 - .7 * smoothstep(.3, 1.1, L)) * (1 - smoothstep(900.0, 2400.0, e)));
        if (P[23] > 1.5)
            return half4(half3(half(a)), 1);
        s *= a;
    }
    float2 u = (in.p.xy / float2(sz) - .5) * float2(1, float(sz.y) / sz.x);
    float fall = 1 / pow(1 + dot(u, u) * 4 * P[54], 2.0), pk = max(min(P[17], P[0] * .95), 1.0);
    float E = P[46] * clamp(exp2((-2.6 - m[0].x) * .28), 1.0, P[78]) * fall, k = P[77];
    s = mix(s, float3(L), 0.0);
    float g = dot(s, float3(.25, .5, .25));
    s = mix(s, float3(g), k * smoothstep(.2, 4.0, g * E));
    float3 o = expose(s * E, P[45], pk);
    float Y = dot(o, float3(.2126, .7152, .0722)), hi = Y * (1 + .9 * smoothstep(.3, 1.2, Y));
    hi = hi / pow(1 + pow(hi / pk, 4.0), .25);
    o *= hi / max(Y, 1e-4);
    return half4(half3(o), city);
}
// after FXAA 3.11
static float ey(float3 c) {
    c = c / (1 + c);
    return sqrt(dot(c, float3(.299, .587, .114)));
}
fragment half4 aa(V in [[stage_in]], texture2d<half> t [[texture(0)]]) {
    float2 px = 1 / float2(t.get_width(), t.get_height()), p = in.p.xy * px;
    half4 C = t.sample(li, p);
#define Y(o) ey(float3(t.sample(li, p + (o) * px).rgb))
    float m = ey(float3(C.rgb)), n = Y(float2(0, -1)), s = Y(float2(0, 1)), e = Y(float2(1, 0)), w = Y(float2(-1, 0)),
          hi = max(m, max(max(n, s), max(e, w))), lo = min(m, min(min(n, s), min(e, w))), range = hi - lo;
    if (range < max(.03, hi * .1))
        return C;
    float nw = Y(float2(-1, -1)), ne = Y(float2(1, -1)), sw = Y(float2(-1, 1)), se = Y(float2(1, 1));
    bool hz = abs(nw + sw - 2 * w) + 2 * abs(n + s - 2 * m) + abs(ne + se - 2 * e) >=
              abs(nw + ne - 2 * n) + 2 * abs(w + e - 2 * m) + abs(sw + se - 2 * s);
    float a = hz ? n : w, b = hz ? s : e, ga = abs(a - m), gb = abs(b - m), step = ga >= gb ? -1 : 1,
          half_ = .5 * (m + (ga >= gb ? a : b)), g = max(ga, gb) * .25;
    float2 dir = hz ? float2(1, 0) : float2(0, 1), nrm = hz ? float2(0, 1) : float2(1, 0);
    float2 on = nrm * step;
    float d0 = 0, d1 = 0, l0 = 0, l1 = 0;
    bool e0 = false, e1 = false;
    const float S[7] = {1, 1, 1, 2, 2, 4, 8};
    for (int i = 0; i < 7; i++) {
        if (!e0) {
            d0 += S[i];
            l0 = .5 * (Y(-dir * d0) + Y(on - dir * d0)) - half_;
            e0 = abs(l0) >= g;
        }
        if (!e1) {
            d1 += S[i];
            l1 = .5 * (Y(dir * d1) + Y(on + dir * d1)) - half_;
            e1 = abs(l1) >= g;
        }
        if (e0 && e1)
            break;
    }
    float dn = min(d0, d1), shift = ((d0 < d1 ? l0 : l1) < 0) != (m - half_ < 0) ? .5 - dn / (d0 + d1) : 0;
    float sub = saturate(abs((2 * (n + s + e + w) + nw + ne + sw + se) / 12 - m) / range);
    sub = sub * sub * (3 - 2 * sub);
    shift = max(shift, sub * sub * .6);
    half3 N = t.sample(li, p + nrm * step * px).rgb, r = mix(sqrt(C.rgb), sqrt(N), half(shift));
    return half4(r * r, C.a);
}
// depth of field and motion blur
fragment half4 lens(V in [[stage_in]], texture2d<half> t [[texture(0)]], depth2d<float> z [[texture(2)]],
                    constant float *P [[buffer(0)]], constant float4 *m [[buffer(1)]]) {
    int2 q = int2(in.p.xy), sz = int2(t.get_width(), t.get_height());
    half4 C = t.read(uint2(q));
    if (C.a < .5h)
        return C;
    float2 fs = float2(sz);
    float3 p = pos(z, int2(q.x, sz.y - 1 - q.y), fs, P);
    float e = -p.z, foc = exp2(m[0].z), f = .012 / P[49],
          k = P[52] > 0 ? f * f / (P[52] * max(foc - f, .1)) / .024 * fs.y * .5 : 0;
#define COC(d) min(k *abs((d) - foc) / (d), fs.y * .012)
    float c = COC(e);
    float2 vel = 0;
    if (P[51] > 0) {
        float4x4 M = float4x4(float4(P[60], P[61], P[62], P[63]), float4(P[64], P[65], P[66], P[67]),
                              float4(P[68], P[69], P[70], P[71]), float4(P[72], P[73], P[74], P[75]));
        float4 o = M * float4(p, 1);
        if (o.w > .05) {
            float2 b = (o.xy / o.w * .5 + .5) * fs;
            vel = (float2(q.x + .5, sz.y - q.y - .5) - b) * P[51];
            vel.y = -vel.y;
            float l = length(vel), mx = fs.y * .035;
            if (l > mx)
                vel *= mx / l;
        }
        if (P[59] > 0) {
            float3 a = float3(P[56], P[57], P[58]), b = float3(P[82], P[83], P[84]) - a;
            float u = saturate(dot(p - a, b) / max(dot(b, b), .01));
            vel *= smoothstep(P[59], P[59] * 1.35, distance(p, a + b * u));
        }
    }
    float near = 0;
    if (k > .5)
        for (int i = 0; i < 6; i++) {
            float a = i * 1.0472 + .3;
            int2 n = clamp(q + int2(float2(cos(a), sin(a)) * fs.y * .007), int2(0), sz - 1);
            float d = eye(z, int2(n.x, sz.y - 1 - n.y), P);
            if (d < e * .95)
                near = max(near, COC(d));
        }
    float R = max(c, near);
    if (R < .6 && dot(vel, vel) < .5)
        return C;
    float2 sh = fmod(P[80], 61.0) * float2(5.588238, 3.11);
    float r0 = ign(in.p.xy + sh), a0 = ign(in.p.yx + 17.3 + sh) * 6.2831853;
    float3 s = float3(C.rgb);
    float w = 1;
    const int N = 24;
    for (int i = 0; i < N; i++) {
        float rr = sqrt((i + .5) / N) * R, a = a0 + i * 2.3999632, tm = (fract(i * .6180340 + r0) - .5);
        float2 o = float2(cos(a), sin(a)) * rr;
        float2 at_ = (in.p.xy + o + vel * tm) / fs;
        int2 n = clamp(int2(at_ * fs), int2(0), sz - 1);
        float d = eye(z, int2(n.x, sz.y - 1 - n.y), P), cd = COC(d), use = d < e ? cd : min(cd, c + 1.0),
              g = saturate(use - rr + 1);
        half4 v = t.sample(li, at_);
        g *= v.a;
        s += float3(v.rgb) * g;
        w += g;
    }
    return half4(half3(s / w), C.a);
}
// 9 tap Catmull-Rom
static half3 up(texture2d<half> t, float2 pos, float a) {
    float2 sz = float2(t.get_width(), t.get_height()), c = floor(pos - .5) + .5, f = pos - c, f2 = f * f, f3 = f2 * f;
    float2 w0 = a * (-f3 + 2 * f2 - f), w1 = (2 - a) * f3 + (a - 3) * f2 + 1, w2 = (a - 2) * f3 + (3 - 2 * a) * f2 + a * f,
           w3 = a * (f3 - f2), w = w1 + w2;
    float2 p0 = (c - 1) / sz, p1 = (c + w2 / w) / sz, p3 = (c + 2) / sz;
    half3 m = t.sample(li, p1).rgb;
    half3 r = half(w.x * w.y) * m + half(w0.x * w.y) * t.sample(li, float2(p0.x, p1.y)).rgb +
              half(w3.x * w.y) * t.sample(li, float2(p3.x, p1.y)).rgb + half(w.x * w0.y) * t.sample(li, float2(p1.x, p0.y)).rgb +
              half(w.x * w3.y) * t.sample(li, float2(p1.x, p3.y)).rgb;
    r /= half(w.x * w.y + w0.x * w.y + w3.x * w.y + w.x * w0.y + w.x * w3.y);
    uint2 b = uint2(c);
    uint2 e = min(b + 1, uint2(sz) - 1);
    half3 A = t.read(b).rgb, B = t.read(uint2(e.x, b.y)).rgb, C = t.read(uint2(b.x, e.y)).rgb, D = t.read(e).rgb;
    return clamp(r, min(min(A, B), min(C, D)), max(max(A, B), max(C, D)));
}
fragment half4 fs(V in [[stage_in]], texture2d<half> sdr [[texture(0)]], texture2d<half> gain [[texture(1)]],
                  texture2d<half> film [[texture(2)]], constant float *P [[buffer(0)]]) {
    float2 full = float2(sdr.get_width(), sdr.get_height()), uv = in.p.xy / float2(P[25], P[26]), pos = uv * full;
    if (P[24] > 0 && uv.x < P[24])
        return half4(sdr.sample(li, uv).rgb, 1);
    half3 c = up(sdr, pos, P[22]);
    if (P[2] < .5)
        return half4(c, 1);
    half3 shot = 0;
    half sa = 0;
    if (P[43] > 0) {
        float2 w = (pos - float2(P[6], P[7])) / float2(P[8], P[9]), bar = P[79] * P[43];
        if (all(w >= 0) && all(w <= 1)) {
            sa = film.sample(li, w).a;
            shot = up(film, w * float2(P[8], P[9]), P[22]);
            float y0 = max(float(lum(shot)), 0.0),
                  n0 = fract(sin(dot(floor(in.p.xy * .75) + P[80], float2(12.9898, 78.233))) * 43758.5453) - .5;
            shot += half(n0 * P[55] * sqrt(y0 + .0004) * .5 / (1 + y0));
            if (w.y < bar.x || w.y > 1 - bar.x)
                shot = mix(shot, half3(0), sa);
            shot *= half(1 - P[81]);
            if (sa < .996h)
                shot = mix(c, shot, sa);
        } else {
            shot = c;
        }
        if (P[43] >= 1)
            return half4(shot, 1);
    }
    float2 v = (pos - float2(P[6], P[7])) / float2(P[8], P[9]);
    if (any(v < 0) || any(v > 1))
        return half4(c, 1);
    half4 ga = gain.sample(li, v);
    half3 g = ga.rgb;
    if (P[23] > .5) {
        half k = max(g.r, max(g.g, g.b));
        return half4(ga.a < .5h ? half3(1, 0, 0) : k > 1.02h ? half3(0, .2h + log2(k) / 3, 0) : c * .4h, 1);
    }
    half3 o = c * g;
    half y = lum(o);
    o = mix(half3(y), o, 1 + half(P[29]) * ga.a);
    float n = fract(52.9829189 * fract(dot(in.p.xy, float2(.06711056, .00583715)))) - .5;
    o += half(n * .012) * ga.a * sqrt(max(y, 0.h) + .001h) * .5h;
    if (P[43] > 0)
        o = mix(o * half(1 - P[81]), shot, half(P[43]));
    return half4(o, 1);
}
