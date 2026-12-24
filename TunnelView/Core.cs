using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using ColossalFramework;
using ColossalFramework.Math;
using UnityEngine;

namespace TunnelView
{
    // Adds walls, ceiling, rails and lamps to the tunnel prefabs and draws the real traffic in them.
    // Only active while the camera is below ground.
    public static class Core
    {
        // FindLoaded crashes with Loading Screen Mod if the name is missing
        static NetInfo SafeNet(string name)
        {
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                var p = PrefabCollection<NetInfo>.GetLoaded(i);
                if (p != null && p.name == name)
                    return p;
            }
            return null;
        }

        public const string HarmonyId = "tunnelview";
        public static bool Active,
            Built;
        public static int Errors,
            Lamps,
            Cars,
            RailNodes;
        public static string Info = "";
        public static float Street = -.5f,
            Far = 700f,
            LampEvery = 18f,
            LampPower = 2.2f,
            LampRange = 17f,
            LampReach = 220f,
            Glow = 1f;
        public static bool Force,
            Headlights = true,
            Haze = false;
        public static Action<string> Logger = s => Debug.Log("[TunnelView] " + s);

        class Family
        {
            public NetInfo Tunnel,
                Slope;
            public NetInfo.Segment[] Seg0;
            public NetInfo.Node[] Node0;
            public bool Direct0;
            public NetInfo.ConnectGroup Groups0;
            public float Half,
                Height;
        }

        class Mouth
        {
            public NetInfo.Segment S;
            public Mesh Closed,
                Open;
        }

        static readonly List<Family> families = new List<Family>();
        static readonly List<Mouth> mouths = new List<Mouth>();
        static readonly List<KeyValuePair<NetInfo, NetInfo.Node[]>> slopes = new List<KeyValuePair<NetInfo, NetInfo.Node[]>>();
        static readonly List<NetInfo.Segment> segs = new List<NetInfo.Segment>();
        static readonly List<NetInfo.Node> nodes = new List<NetInfo.Node>();
        static readonly Dictionary<int, Family> byIndex = new Dictionary<int, Family>();
        static readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>();
        static Mesh lampMesh;
        static Material lampMat;
        static MaterialPropertyBlock block;
        static int road,
            under,
            idColor,
            idIndex;
        static Action<LightSystem, float> setDay;

        struct Edge
        {
            public Vector2 A,
                B;
            public float Ua,
                Ub,
                Va,
                Vb;
        } // one strip of the cross section

        const float Deep = -32f;

        static Mesh Extrude(List<Edge> edges, int slices, string name, float w = 0f, float rim = 0f, float h = 0f)
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var tan = new List<Vector4>();
            var t = new List<int>();
            foreach (var e in edges)
            {
                Vector2 d = e.B - e.A;
                if (d.sqrMagnitude < 1e-6f)
                    continue;
                var no = new Vector3(-d.y, d.x, 0f).normalized;
                int b = v.Count;
                for (int i = 0; i <= slices; i++)
                {
                    float z = -32f + 64f * i / slices,
                        k = (32f - z) / 64f,
                        tile = Mathf.PingPong(k * 4f, 1f);
                    v.Add(new Vector3(e.A.x, e.A.y, z));
                    v.Add(new Vector3(e.B.x, e.B.y, z));
                    n.Add(no);
                    n.Add(no);
                    var ta = new Vector4(d.normalized.x, d.normalized.y, 0f, -1f);
                    tan.Add(ta);
                    tan.Add(ta);
                    float vv =
                        e.Vb < 0f ? k
                        : e.Vb > 1f ? k * e.Vb
                        : Mathf.Lerp(e.Va, e.Vb, tile);
                    uv.Add(new Vector2(e.Ua, vv));
                    uv.Add(new Vector2(e.Ub, vv));
                    if (i == slices)
                        break;
                    int q = b + i * 2;
                    Vector3 c = Vector3.Cross(v[q + 1] - v[q], new Vector3(0f, 0f, 1f));
                    if (Vector3.Dot(c, no) > 0f)
                    {
                        t.Add(q);
                        t.Add(q + 1);
                        t.Add(q + 2);
                        t.Add(q + 1);
                        t.Add(q + 3);
                        t.Add(q + 2);
                    }
                    else
                    {
                        t.Add(q);
                        t.Add(q + 2);
                        t.Add(q + 1);
                        t.Add(q + 1);
                        t.Add(q + 2);
                        t.Add(q + 3);
                    }
                }
            }
            if (rim > w)
                for (int end = -1; end <= 1; end += 2)
                for (int side = -1; side <= 1; side += 2) // step to a wider tunnel
                {
                    int b = v.Count;
                    var no = new Vector3(0f, 0f, end);
                    foreach (
                        var c in new[] { new Vector2(w, 0f), new Vector2(rim, 0f), new Vector2(rim, h + .3f), new Vector2(w, h + .3f) }
                    )
                    {
                        v.Add(new Vector3(c.x * side, c.y, 31.99f * end));
                        n.Add(no);
                        uv.Add(new Vector2(.675f + .06f * c.y / h, .74f + .1f * c.x / rim));
                        tan.Add(new Vector4(1f, 0f, 0f, -1f));
                    }
                    if (Vector3.Dot(Vector3.Cross(v[b + 1] - v[b], v[b + 2] - v[b]), no) > 0f)
                        t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                    else
                        t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                }
            if (rim > w)
                for (int end = -1; end <= 1; end += 2)
                for (int side = -1; side <= 1; side += 2)
                {
                    float bevel = Mathf.Min(.7f, w * .2f);
                    int b = v.Count;
                    var no = new Vector3(0f, 0f, end);
                    foreach (
                        var c in new[]
                        {
                            new Vector2(w, h - bevel),
                            new Vector2(w, h + .3f),
                            new Vector2(w - bevel, h + .3f),
                            new Vector2(w - bevel, h),
                        }
                    )
                    {
                        v.Add(new Vector3(c.x * side, c.y, 31.99f * end));
                        n.Add(no);
                        uv.Add(new Vector2(.52f + .05f * c.y / h, .1f));
                        tan.Add(new Vector4(1f, 0f, 0f, -1f));
                    }
                    if (Vector3.Dot(Vector3.Cross(v[b + 1] - v[b], v[b + 2] - v[b]), no) > 0f)
                        t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                    else
                        t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
                }
            var m = new Mesh
            {
                name = name,
                vertices = v.ToArray(),
                normals = n.ToArray(),
                uv = uv.ToArray(),
                tangents = tan.ToArray(),
                triangles = t.ToArray(),
            };
            m.bounds = new Bounds(new Vector3(0f, 2f, 0f), new Vector3(128f, 58f, 128f));
            made.Add(m);
            return m;
        }

        static Edge Clip(Edge e, float w)
        {
            if (Mathf.Abs(e.A.x - e.B.x) < .01f)
                return e;
            Edge r = e;
            float a = Mathf.InverseLerp(e.A.x, e.B.x, Mathf.Clamp(e.A.x, -w, w)),
                b = Mathf.InverseLerp(e.A.x, e.B.x, Mathf.Clamp(e.B.x, -w, w));
            r.A = Vector2.Lerp(e.A, e.B, a);
            r.B = Vector2.Lerp(e.A, e.B, b);
            r.Ua = Mathf.Lerp(e.Ua, e.Ub, a);
            r.Ub = Mathf.Lerp(e.Ua, e.Ub, b);
            return r;
        }

        // floor strips and their UVs
        static List<Edge> Floor(Mesh m, float half, bool plain)
        {
            var r = new List<Edge>();
            var v = m.vertices;
            var n = m.normals;
            var uv = m.uv;
            var t = m.triangles;
            for (int i = 0; i < t.Length; i += 3)
            {
                int a = -1,
                    b = -1;
                float far = Deep;
                for (int k = 0; k < 3; k++)
                {
                    int p = t[i + k];
                    if (Mathf.Abs(v[p].z - Deep) < .3f)
                    {
                        if (a < 0)
                            a = p;
                        else
                            b = p;
                    }
                    else
                        far = Mathf.Max(far, v[p].z);
                }
                if (a < 0 || b < 0 || far < Deep + 1.9f)
                    continue;
                if (
                    Mathf.Min(v[a].x, v[b].x) > half - .02f
                    || Mathf.Max(v[a].x, v[b].x) < .02f - half
                    || (Mathf.Abs(v[a].x - v[b].x) < .05f && Mathf.Abs(v[a].x) > half + .02f)
                    || v[a].y > 1.3f
                    || v[b].y > 1.3f
                    || v[a].y < -.6f
                    || v[b].y < -.6f
                )
                    continue;
                var no = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).normalized;
                if (no.y < -.3f || Mathf.Abs(no.z) > .5f)
                    continue;
                if (plain && Mathf.Abs(no.x) > .5f && no.x * v[a].x > 0f)
                    continue;
                Vector2 A = v[a],
                    B = v[b];
                bool swap = -(B.y - A.y) * no.x + (B.x - A.x) * no.y < 0f;
                int s = swap ? b : a,
                    e = swap ? a : b;
                var ed = new Edge
                {
                    A = v[s],
                    B = v[e],
                    Ua = plain ? .55f : uv[s].x,
                    Ub = plain ? .55f + Mathf.Min(.4f, (v[a] - v[b]).magnitude / 10f) : uv[e].x,
                    Vb = plain ? 8f : -1f,
                };
                r.Add(Clip(ed, half));
            }
            return r;
        }

        delegate void Strip6(float x0, float y0, float x1, float y1, float a, float b);

        static void Shell(List<Edge> e, float w, float h)
        {
            float c = Mathf.Min(.7f, w * .2f),
                r = Mathf.Min(1f, w / 10f);
            const float V = 8f; // wall is the left half of the texture, ceiling the right
            Strip6 add = (x0, y0, x1, y1, a, b) =>
                e.Add(
                    new Edge
                    {
                        A = new Vector2(x0, y0),
                        B = new Vector2(x1, y1),
                        Ua = a,
                        Ub = b,
                        Vb = V,
                    }
                );
            add(w, -.4f, w, h - c, .004f, .496f);
            add(w, h - c, w - c, h, .504f, .54f);
            add(w - c, h, 0f, h, .54f, .54f + .44f * r);
            add(0f, h, c - w, h, .54f + .44f * r, .54f);
            add(c - w, h, -w, h - c, .54f, .504f);
            add(-w, h - c, -w, -.4f, .496f, .004f);
            add(-w, -.36f, 0f, -.36f, .55f, .55f + .4f * r);
            add(0f, -.36f, w, -.36f, .55f + .4f * r, .55f); // bed

            float o = .3f;
            add(-w - o, h + o, w + o, h + o, .55f, .95f);
            add(w + o, h + o, w + o, -.4f, .55f, .8f);
            add(-w - o, -.4f, -w - o, h + o, .8f, .55f); // keeps the sun out
        }

        // lining texture from the mouth's concrete
        static readonly Dictionary<bool, Texture2D> lining = new Dictionary<bool, Texture2D>();

        static Material Lining(Material mouth, bool rail, bool node)
        {
            Texture2D t;
            if (!lining.TryGetValue(rail, out t) || t == null)
            {
                const int W = 512,
                    H = 512,
                    SW = 128,
                    SH = 256;
                var rt = RenderTexture.GetTemporary(SW, SH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var src = mouth.GetTexture("_MainTex");
                var blit = new Material(Shader.Find("Unlit/Texture") ?? Shader.Find("Hidden/BlitCopy"));
                blit.mainTexture = src;
                blit.mainTextureOffset = new Vector2(.675f, .74f);
                blit.mainTextureScale = new Vector2(.06f, .23f);
                var old = RenderTexture.active;
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.gray);
                GL.PushMatrix();
                GL.LoadOrtho();
                blit.SetPass(0);
                GL.Begin(GL.QUADS);
                GL.TexCoord2(.675f, .74f);
                GL.Vertex3(0, 0, 0);
                GL.TexCoord2(.735f, .74f);
                GL.Vertex3(1, 0, 0);
                GL.TexCoord2(.735f, .97f);
                GL.Vertex3(1, 1, 0);
                GL.TexCoord2(.675f, .97f);
                GL.Vertex3(0, 1, 0);
                GL.End();
                GL.PopMatrix();
                var g = new Texture2D(SW, SH, TextureFormat.RGB24, false);
                g.ReadPixels(new Rect(0, 0, SW, SH), 0, 0);
                g.Apply();
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(blit);
                var s = g.GetPixels();
                UnityEngine.Object.Destroy(g);
                Color mean = Color.black;
                foreach (var q in s)
                    mean += q;
                mean /= s.Length;
                if (mean.grayscale < .05f || mean.grayscale > .9f)
                    mean = new Color(.36f, .32f, .30f);
                var p = new Color[W * H];
                for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    bool wall = x < W / 2;
                    float along = 8f * y / H,
                        up = wall ? 5.3f * x / (W / 2) : 0f;
                    int sy = y < SH ? y : H - 1 - y,
                        sx = wall ? x / 2 : (W - 1 - x) / 2;
                    var c = s[Mathf.Clamp(sy, 0, SH - 1) * SW + Mathf.Clamp(sx, 0, SW - 1)];
                    c = Color.Lerp(mean, c, .75f);
                    float k = 1f;
                    float joint = Mathf.Min(along, 8f - along);
                    if (joint < .035f)
                        k *= .55f;
                    if (wall && !rail)
                    {
                        if (up < 3.1f)
                        {
                            float g0 = c.grayscale;
                            c = Color.Lerp(c, new Color(g0, g0 * .99f, g0 * .95f), .6f) * 1.75f;
                            float pj = Mathf.Abs(Mathf.Repeat(along + 1f, 2f) - 1f);
                            if (pj < .02f)
                                k *= .7f;
                            if (Mathf.Abs(up - 1.55f) < .02f)
                                k *= .8f;
                        }
                        else if (up < 3.2f)
                            k *= .45f;
                        if (up < .7f)
                            k *= Mathf.Lerp(.55f, 1f, up / .7f);
                    }
                    if (wall && rail)
                    {
                        foreach (float q in new[] { 1.9f, 2.05f, 2.2f, 3.6f })
                            if (Mathf.Abs(up - q) < .035f)
                                k *= .35f;
                            else if (up < q && up > q - .1f)
                                k *= .8f; // cables
                        if (Mathf.Abs(Mathf.Repeat(along + 1f, 2f) - 1f) < .04f && up > 1.8f && up < 2.3f)
                            k *= .5f;
                        if (up < 1f)
                            k *= Mathf.Lerp(.5f, 1f, up);
                    }
                    if (!wall)
                        k *= .9f;
                    c *= k;
                    c.a = 1f;
                    p[y * W + x] = c;
                }
                t = new Texture2D(W, H, TextureFormat.RGB24, true)
                {
                    name = "tunnel lining",
                    wrapMode = TextureWrapMode.Repeat,
                    anisoLevel = 8,
                };
                t.SetPixels(p);
                t.Apply(true);
                made.Add(t);
                lining[rail] = t;
            }
            var m = new Material(mouth);
            made.Add(m);
            m.SetTexture("_MainTex", t);
            if (m.HasProperty("_APRMap"))
                m.SetTexture("_APRMap", Flat(new Color(0f, 1f, 0f)));
            if (m.HasProperty("_XYSMap"))
                m.SetTexture("_XYSMap", Flat(new Color(.5f, .5f, 1f)));
            if (node)
            {
                m.DisableKeyword("NET_SEGMENT");
                m.EnableKeyword("NET_NODE");
            }
            return m;
        }

        static bool FindInside(Mesh m, out float half, out float height)
        {
            half = height = 0f;
            if (m == null || !m.isReadable)
                return false;
            var v = m.vertices;
            var n = m.normals;
            for (int i = 0; i < v.Length; i++)
                if (Mathf.Abs(v[i].z - Deep) < .3f && n[i].y < -.9f && v[i].y > 4f)
                {
                    half = Mathf.Max(half, Mathf.Abs(v[i].x));
                    height = v[i].y;
                }
            return half > 1f;
        }

        static float UAt(List<Edge> f, float x)
        {
            foreach (var e in f)
                if (Mathf.Abs(e.A.y - e.B.y) < .05f && Mathf.Min(e.A.x, e.B.x) <= x && Mathf.Max(e.A.x, e.B.x) >= x)
                    return Mathf.Lerp(e.Ua, e.Ub, Mathf.InverseLerp(e.A.x, e.B.x, x));
            return .7f;
        }

        static Mesh OpenMouth(Mesh m)
        {
            var o = UnityEngine.Object.Instantiate(m);
            o.name = m.name + " open";
            var v = m.vertices;
            var t = m.triangles;
            var k = new List<int>();
            for (int i = 0; i < t.Length; i += 3)
            {
                Vector3 a = v[t[i]],
                    b = v[t[i + 1]],
                    c = v[t[i + 2]];
                if (a.z < Deep + .3f && b.z < Deep + .3f && c.z < Deep + .3f && (b - a).magnitude > 3f)
                    continue;
                k.Add(t[i]);
                k.Add(t[i + 1]);
                k.Add(t[i + 2]);
            }
            o.triangles = k.ToArray();
            o.bounds = m.bounds;
            made.Add(o);
            return o;
        }

        static NetInfo.Segment Seg(Mesh m, Material mat)
        {
            var s = new NetInfo.Segment
            {
                m_mesh = m,
                m_segmentMesh = m,
                m_material = mat,
                m_segmentMaterial = mat,
                m_layer = road,
                m_lodRenderDistance = 0f,
            };
            segs.Add(s);
            return s;
        }

        static NetInfo.Node Nod(Mesh m, Material mat, NetInfo.Node like)
        {
            var s = new NetInfo.Node
            {
                m_mesh = m,
                m_nodeMesh = m,
                m_material = mat,
                m_nodeMaterial = mat,
                m_layer = road,
                m_lodRenderDistance = 0f,
            };
            if (like != null)
            {
                s.m_directConnect = like.m_directConnect;
                s.m_connectGroup = like.m_connectGroup;
                s.m_flagsRequired = like.m_flagsRequired;
                s.m_flagsRequired2 = like.m_flagsRequired2;
                s.m_flagsForbidden = like.m_flagsForbidden;
                s.m_flagsForbidden2 = like.m_flagsForbidden2;
                s.m_requireSurfaceMaps = like.m_requireSurfaceMaps;
            }
            nodes.Add(s);
            return s;
        }

        static T[] Join<T>(T[] a, List<T> b)
        {
            var l = new List<T>(a ?? new T[0]);
            l.AddRange(b);
            return l.ToArray();
        }

        static string FieldName(string n, NetInfo i)
        {
            var f = i.m_netAI.GetType().GetField(n);
            var v = f == null ? null : f.GetValue(i.m_netAI) as NetInfo;
            return v == null ? null : v.name;
        }

        static void Strip()
        {
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                var g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || g.m_segments == null || g.m_nodes == null)
                    continue;
                int a = -1,
                    b = -1;
                for (int k = 0; k < g.m_segments.Length && a < 0; k++)
                {
                    var m = g.m_segments[k].m_segmentMesh;
                    if (m == null || m.name.EndsWith(" inside"))
                        a = k;
                }
                for (int k = 0; k < g.m_nodes.Length && b < 0; k++)
                {
                    var m = g.m_nodes[k].m_nodeMesh;
                    if (m == null || m.name.EndsWith(" inside node"))
                        b = k;
                }
                if (a < 0 && b >= 0)
                {
                    Array.Resize(ref g.m_nodes, b);
                    continue;
                }
                if (a < 0 || b < 0 || g.m_netAI == null || !g.m_netAI.IsUnderground())
                    continue;
                Array.Resize(ref g.m_segments, a);
                Array.Resize(ref g.m_nodes, b);
                g.m_requireDirectRenderers = false;
                g.m_nodeConnectGroups = NetInfo.ConnectGroup.None;
                foreach (var n in g.m_nodes)
                    if (n.m_directConnect)
                    {
                        g.m_requireDirectRenderers = true;
                        g.m_nodeConnectGroups |= n.m_connectGroup & NetInfo.ConnectGroup.AllGroups;
                    }
            }
        }

        // main thread
        public static string Build()
        {
            Unbuild();
            road = LayerMask.NameToLayer("Road");
            under = LayerMask.NameToLayer("MetroTunnels");
            idColor = Shader.PropertyToID("_Color");
            idIndex = Shader.PropertyToID("_ObjectIndex");
            block = new MaterialPropertyBlock();
            Strip();
            var pair = new Dictionary<NetInfo, NetInfo>();
            NetInfo metroSlope = null;
            int count = PrefabCollection<NetInfo>.LoadedCount();
            for (uint i = 0; i < count; i++)
            {
                var g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || g.m_netAI == null || g.m_netAI is PedestrianPathAI || g.m_netAI is PedestrianWayAI)
                    continue;
                string t = FieldName("m_tunnelInfo", g),
                    s = FieldName("m_slopeInfo", g);
                if (t == null)
                    continue;
                var ti = SafeNet(t);
                var si = s == null ? null : SafeNet(s);
                if (ti == null || pair.ContainsKey(ti) && pair[ti] != null)
                    continue;
                pair[ti] = si;
                if (
                    si != null
                    && g.m_netAI is MetroTrackAI
                    && (metroSlope == null || (ti.m_connectGroup & NetInfo.ConnectGroup.DoubleMetro) != 0)
                )
                    metroSlope = si;
            }
            for (uint i = 0; i < count; i++) // station track
            {
                var g = PrefabCollection<NetInfo>.GetLoaded(i);
                if (g == null || pair.ContainsKey(g) || !(g.m_netAI is MetroTrackTunnelAI) || g == metroSlope || g.m_segments == null)
                    continue;
                bool real = false;
                foreach (var s in g.m_segments)
                    if (s.m_layer == road)
                        real = true;
                if (!real && metroSlope != null)
                    pair[g] = metroSlope;
            }
            int made0 = 0,
                bad = 0;
            var opened = new HashSet<NetInfo>();
            foreach (var kv in pair)
            {
                try
                {
                    NetInfo tun = kv.Key,
                        slope = kv.Value;
                    if (slope == null || tun.m_segments == null || tun.m_segments.Length == 0)
                    {
                        bad++;
                        continue;
                    }
                    NetInfo.Segment mouth = null;
                    float w = 0f,
                        h = 6f;
                    foreach (var s in slope.m_segments)
                        if (s.m_layer == road && FindInside(s.m_segmentMesh, out w, out h))
                        {
                            mouth = s;
                            break;
                        }
                    if (mouth == null)
                    {
                        bad++;
                        continue;
                    }
                    bool own = FieldName("m_tunnelInfo", tun) == null && !tun.name.Contains("Station");
                    var floor = own ? Floor(mouth.m_segmentMesh, w, false) : null;
                    if (floor == null || floor.Count == 0)
                    {
                        w = tun.m_halfWidth;
                        floor = Floor(tun.m_segments[0].m_segmentMesh, w, true);
                        own = false;
                    }
                    var F = new Family
                    {
                        Tunnel = tun,
                        Slope = slope,
                        Seg0 = tun.m_segments,
                        Node0 = tun.m_nodes,
                        Direct0 = tun.m_requireDirectRenderers,
                        Groups0 = tun.m_nodeConnectGroups,
                        Half = w,
                        Height = h,
                    };
                    bool rail = !(tun.m_netAI is RoadTunnelAI);
                    var es = new List<Edge>();
                    Shell(es, w, h);
                    if (!own)
                        es.AddRange(floor);
                    var add = new List<NetInfo.Segment>
                    {
                        Seg(Extrude(es, 16, tun.name + " inside", w, tun.m_halfWidth, h), Lining(mouth.m_segmentMaterial, rail, false)),
                    };
                    if (own)
                        add.Add(Seg(Extrude(floor, 16, tun.name + " floor"), mouth.m_segmentMaterial));
                    foreach (var s in slope.m_segments)
                        if (s != mouth && s.m_layer == road)
                            add.Add(Seg(s.m_segmentMesh, s.m_segmentMaterial));
                    float ua = own ? UAt(floor, w * .30f) : .55f,
                        ub = own ? UAt(floor, w * .41f) : .95f,
                        lv = own ? .9f : 8f,
                        fw = tun.m_halfWidth; // node shader bends both halves, so split the floor
                    var f0 = new Edge
                    {
                        A = new Vector2(-fw, 0f),
                        B = new Vector2(0f, 0f),
                        Ua = ua,
                        Ub = ub,
                        Va = .1f,
                        Vb = lv,
                    };
                    var f1 = new Edge
                    {
                        A = new Vector2(0f, 0f),
                        B = new Vector2(fw, 0f),
                        Ua = ub,
                        Ub = ua,
                        Va = .1f,
                        Vb = lv,
                    };
                    var en = new List<Edge>();
                    Shell(en, w, h);
                    if (!own)
                    {
                        en.Add(f0);
                        en.Add(f1);
                    }
                    NetInfo.ConnectGroup groups = NetInfo.ConnectGroup.None;
                    var addn = new List<NetInfo.Node>
                    {
                        Nod(
                            Extrude(en, 8, tun.name + " inside node", w, tun.m_halfWidth, h),
                            Lining(mouth.m_segmentMaterial, rail, true),
                            null
                        ),
                    };
                    if (own)
                        addn.Add(
                            Nod(
                                Extrude(new List<Edge> { f0, f1 }, 8, tun.name + " floor node"),
                                NodeMaterial(tun, slope, mouth.m_segmentMaterial),
                                null
                            )
                        );
                    foreach (var s in slope.m_nodes)
                        if (s.m_directConnect && s.m_layer == road)
                        {
                            addn.Add(Nod(s.m_nodeMesh, s.m_nodeMaterial, s));
                            groups |= s.m_connectGroup & NetInfo.ConnectGroup.AllGroups;
                        }
                    tun.m_segments = Join(tun.m_segments, add);
                    tun.m_nodes = Join(tun.m_nodes, addn);
                    if (groups != NetInfo.ConnectGroup.None && tun.m_connectGroup != NetInfo.ConnectGroup.None)
                    {
                        tun.m_requireDirectRenderers = true;
                        tun.m_nodeConnectGroups |= groups;
                    }
                    families.Add(F);
                    byIndex[tun.m_prefabDataIndex] = F;
                    made0++;
                    if (opened.Add(slope))
                    {
                        mouths.Add(
                            new Mouth
                            {
                                S = mouth,
                                Closed = mouth.m_segmentMesh,
                                Open = OpenMouth(mouth.m_segmentMesh),
                            }
                        );
                        var at = new List<NetInfo.Node>();
                        foreach (var q in addn)
                            if (!q.m_directConnect)
                            {
                                var z = Nod(q.m_nodeMesh, q.m_nodeMaterial, null);
                                z.m_flagsRequired = NetNode.Flags.Underground;
                                at.Add(z);
                            }
                        mouthIndex.Add(slope.m_prefabDataIndex);
                        slopes.Add(new KeyValuePair<NetInfo, NetInfo.Node[]>(slope, slope.m_nodes));
                        slope.m_nodes = Join(slope.m_nodes, at);
                    }
                }
                catch (Exception e)
                {
                    bad++;
                    Logger(kv.Key.name + ": " + e);
                }
            }
            Lamp();
            Built = true;
            Switch(false);
            Info = made0 + " tunnel types, " + bad + " skipped";
            return Info;
        }

        static Material NodeMaterial(NetInfo tun, NetInfo slope, Material m)
        {
            var r = new Material(m);
            r.DisableKeyword("NET_SEGMENT");
            r.EnableKeyword("NET_NODE");
            made.Add(r);
            return r;
        }

        static Texture2D Flat(Color c)
        {
            var t = new Texture2D(4, 4, TextureFormat.ARGB32, false, true);
            var p = new Color[16];
            for (int i = 0; i < 16; i++)
                p[i] = c;
            t.SetPixels(p);
            t.Apply();
            made.Add(t);
            return t;
        }

        static void Lamp()
        {
            var sh = Shader.Find("Custom/Props/Prop/Default");
            if (sh == null)
                return;
            lampMat = new Material(sh);
            made.Add(lampMat);
            lampMat.SetTexture("_MainTex", Flat(new Color(1f, .93f, .80f)));
            lampMat.SetTexture("_XYSMap", Flat(new Color(.5f, .5f, 1f)));
            lampMat.SetTexture("_ACIMap", Flat(new Color(0f, 0f, 1f)));
            float x = .16f,
                y = .07f,
                z = .75f;
            Vector3[] c =
            {
                new Vector3(-x, -y, -z),
                new Vector3(x, -y, -z),
                new Vector3(x, -y, z),
                new Vector3(-x, -y, z),
                new Vector3(-x, y, -z),
                new Vector3(x, y, -z),
                new Vector3(x, y, z),
                new Vector3(-x, y, z),
            };
            int[][] f = { new[] { 0, 1, 2, 3 }, new[] { 0, 4, 5, 1 }, new[] { 1, 5, 6, 2 }, new[] { 2, 6, 7, 3 }, new[] { 3, 7, 4, 0 } };
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var uv = new List<Vector2>();
            var tg = new List<Vector4>();
            var t = new List<int>();
            foreach (var q in f)
            {
                int b = v.Count;
                Vector3 no = Vector3.Cross(c[q[1]] - c[q[0]], c[q[2]] - c[q[0]]).normalized,
                    mid = (c[q[0]] + c[q[2]]) * .5f;
                bool ok = Vector3.Dot(no, mid) > 0f;
                if (!ok)
                    no = -no;
                foreach (int k in q)
                {
                    v.Add(c[k]);
                    n.Add(no);
                    uv.Add(new Vector2(.5f, .5f));
                    tg.Add(new Vector4(1f, 0f, 0f, -1f));
                }
                if (ok)
                    t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                else
                    t.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
            }
            lampMesh = new Mesh
            {
                name = "tunnel lamp",
                vertices = v.ToArray(),
                normals = n.ToArray(),
                uv = uv.ToArray(),
                tangents = tg.ToArray(),
                triangles = t.ToArray(),
            };
            lampMesh.RecalculateBounds();
            made.Add(lampMesh);
        }

        public static void Unbuild()
        {
            Switch(false);
            foreach (var f in families)
                if (f.Tunnel != null)
                {
                    f.Tunnel.m_segments = f.Seg0;
                    f.Tunnel.m_nodes = f.Node0;
                    f.Tunnel.m_requireDirectRenderers = f.Direct0;
                    f.Tunnel.m_nodeConnectGroups = f.Groups0;
                }
            foreach (var q in slopes)
                if (q.Key != null)
                    q.Key.m_nodes = q.Value;
            slopes.Clear();
            families.Clear();
            mouths.Clear();
            segs.Clear();
            nodes.Clear();
            byIndex.Clear();
            mouthIndex.Clear();
            Built = false;
            foreach (var o in made)
                if (o != null)
                    UnityEngine.Object.Destroy(o);
            made.Clear();
            lining.Clear();
            lampMesh = null;
            lampMat = null;
        }

        // sim thread. Counts joined rail pairs at tunnel nodes
        public static string RefreshRails()
        {
            var nm = Singleton<NetManager>.instance;
            var N = nm.m_nodes.m_buffer;
            var S = nm.m_segments.m_buffer;
            int changed = 0;
            for (int n = 1; n < N.Length; n++)
            {
                if (
                    (N[n].m_flags & (NetNode.Flags.Created | NetNode.Flags.Deleted)) != NetNode.Flags.Created
                    || (N[n].m_flags & NetNode.Flags.Junction) == 0
                )
                    continue;
                bool mine = false;
                int c = 0;
                for (int j = 0; j < 8; j++)
                {
                    ushort a = N[n].GetSegment(j);
                    if (a == 0)
                        continue;
                    var ia = S[a].Info;
                    if (ia == null)
                        continue;
                    if (byIndex.ContainsKey(ia.m_prefabDataIndex) || ia.m_netAI is TrainTrackTunnelAI || ia.m_netAI is MetroTrackTunnelAI)
                        mine = true;
                    var ca = ia.GetConnectionClass();
                    Vector3 da = S[a].m_startNode == n ? S[a].m_startDirection : S[a].m_endDirection;
                    for (int k = j + 1; k < 8; k++)
                    {
                        ushort b = N[n].GetSegment(k);
                        if (b == 0)
                            continue;
                        var ib = S[b].Info;
                        if (ib == null)
                            continue;
                        var cb = ib.GetConnectionClass();
                        if (
                            !(
                                (
                                    cb.m_service == ca.m_service
                                    && (
                                        (!ib.m_onlySameConnectionGroup && !ia.m_onlySameConnectionGroup)
                                        || (ib.m_connectGroup & ia.m_connectGroup) != 0
                                    )
                                )
                                || (ib.m_nodeConnectGroups & ia.m_connectGroup) != 0
                                || (ia.m_nodeConnectGroups & ib.m_connectGroup) != 0
                            )
                        )
                            continue;
                        Vector3 db = S[b].m_startNode == n ? S[b].m_startDirection : S[b].m_endDirection;
                        if (da.x * db.x + da.z * db.z >= .01f - Mathf.Min(ia.m_maxTurnAngleCos, ib.m_maxTurnAngleCos))
                            continue;
                        if (
                            (
                                ia.m_requireDirectRenderers
                                && (
                                    ia.m_nodeConnectGroups == NetInfo.ConnectGroup.None || (ia.m_nodeConnectGroups & ib.m_connectGroup) != 0
                                )
                            )
                            || (
                                ib.m_requireDirectRenderers
                                && (
                                    ib.m_nodeConnectGroups == NetInfo.ConnectGroup.None || (ib.m_nodeConnectGroups & ia.m_connectGroup) != 0
                                )
                            )
                        )
                            c++;
                    }
                }
                if (!mine || N[n].m_connectCount == c)
                    continue;
                N[n].m_connectCount = (byte)c;
                nm.UpdateNodeRenderer((ushort)n, false);
                changed++;
            }
            RailNodes = changed;
            return changed + " rail nodes";
        }

        static void Switch(bool on)
        {
            Active = on;
            float d = on ? Far : 0f;
            for (int i = 0; i < segs.Count; i++)
                segs[i].m_lodRenderDistance = d;
            for (int i = 0; i < nodes.Count; i++)
                nodes[i].m_lodRenderDistance = d;
            for (int i = 0; i < mouths.Count; i++)
            {
                var m = mouths[i];
                if (m.S != null)
                    m.S.m_segmentMesh = on ? m.Open : m.Closed;
            }
        }

        public static void CameraPostfix(RenderManager.CameraInfo ___m_cameraInfo)
        {
            if (!Built)
                return;
            try
            {
                var c = ___m_cameraInfo;
                var p = c.m_position;
                bool on = Force || p.y < Singleton<TerrainManager>.instance.SampleRawHeightSmooth(p) + Street;
                if (on != Active || (segs.Count > 0 && segs[0].m_lodRenderDistance != (on ? Far : 0f)))
                    Switch(on);
                drawn = c.m_camera;
                Dark = on ? Cover(p) * DarkTo : 0f;
                if (on)
                {
                    c.m_layerMask |= 1 << under;
                    Cars = 0;
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        public static int Followed;
        static Vector3 cineTarget;
        static float cineWant;
        static int cineFrame = -9;
        static readonly List<ushort> around = new List<ushort>();
        static readonly HashSet<int> mouthIndex = new HashSet<int>();

        static void Around(Vector3 p)
        {
            around.Clear();
            var nm = Singleton<NetManager>.instance;
            var S = nm.m_segments.m_buffer;
            int cx = Mathf.Clamp((int)(p.x / 64f + 135f), 0, 269),
                cz = Mathf.Clamp((int)(p.z / 64f + 135f), 0, 269);
            for (int z = Mathf.Max(0, cz - 2); z <= Mathf.Min(269, cz + 2); z++)
            for (int x = Mathf.Max(0, cx - 2); x <= Mathf.Min(269, cx + 2); x++)
            {
                ushort s = nm.m_segmentGrid[z * 270 + x];
                int guard = 0;
                while (s != 0 && guard++ < 36864)
                {
                    if (
                        (byIndex.ContainsKey(S[s].m_infoIndex) || mouthIndex.Contains(S[s].m_infoIndex))
                        && Mathf.Abs(S[s].m_middlePosition.y - p.y) < 40f
                        && (S[s].m_middlePosition - p).sqrMagnitude < 160f * 160f
                    )
                        around.Add(s);
                    s = S[s].m_nextGridSegment;
                }
            }
        }

        // is the point inside a tunnel
        static bool In(Vector3 p, float gap, bool mouth, out Vector3 dir)
        {
            dir = Vector3.forward;
            var S = Singleton<NetManager>.instance.m_segments.m_buffer;
            float best = 1e9f;
            for (int i = 0; i < around.Count; i++)
            {
                ushort s = around[i];
                Family f;
                float half = 3.5f,
                    h = 6f;
                if (byIndex.TryGetValue(S[s].m_infoIndex, out f))
                {
                    half = f.Half;
                    h = f.Height;
                }
                else if (!mouth)
                    continue;
                else
                    half = S[s].Info.m_halfWidth - 2f;
                Vector3 q,
                    d;
                S[s].GetClosestPositionAndDirection(p, out q, out d);
                float up = p.y - q.y;
                q.y = p.y;
                float side = (q - p).magnitude;
                if (up < -1.5f + gap || up > h - gap || side > half - gap || side >= best)
                    continue;
                best = side;
                dir = d;
            }
            return best < 1e8f;
        }

        public static bool Inside(Vector3 target, Quaternion view, float want, out Vector3 pos, out Quaternion rot)
        {
            pos = target;
            rot = view;
            Around(target);
            Vector3 axis;
            if (around.Count == 0 || !In(target, 0f, true, out axis))
                return false;
            Vector3 e = view.eulerAngles;
            float pitch = Mathf.DeltaAngle(0f, e.x),
                yaw = e.y,
                ax = Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
            if (Mathf.Abs(Mathf.DeltaAngle(ax, yaw)) > 90f)
                ax += 180f;
            float slope = -Mathf.Asin(Mathf.Clamp(axis.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg, ax)) > 90f)
                slope = -slope;
            yaw = ax + Mathf.Clamp(Mathf.DeltaAngle(ax, yaw), -20f, 20f);
            pitch = slope + Mathf.Clamp(pitch, 2f, 12f);
            rot = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 eye = target + Vector3.up * 2.2f,
                back = rot * Vector3.back,
                none;
            float lo = 0f,
                hi = want;
            for (float d = 1f; d <= want; d += 1f)
            {
                if (!In(eye + back * d, .6f, true, out none))
                {
                    hi = d;
                    break;
                }
                lo = d;
            }
            if (hi > lo)
                for (int i = 0; i < 4; i++)
                {
                    float d = (lo + hi) * .5f;
                    if (In(eye + back * d, .6f, true, out none))
                        lo = d;
                    else
                        hi = d;
                }
            pos = eye + back * lo;
            return true;
        }

        // free camera: keep it inside the walls
        public static bool Hold(Vector3 from, Vector3 to, out Vector3 kept)
        {
            kept = to;
            Vector3 axis,
                none;
            Around(from);
            if (around.Count == 0 || !In(from, .3f, true, out axis))
                return false;
            if (In(to, .5f, true, out none))
                return true;
            axis.Normalize();
            kept = from + axis * Vector3.Dot(to - from, axis);
            if (!In(kept, .4f, true, out none))
                kept = from;
            return true;
        }

        public static void CinePostfix(Vector3 position, float distance)
        {
            cineTarget = position;
            cineWant = distance;
            cineFrame = Time.frameCount;
        }

        public static void Settle()
        {
            if (!Built)
                return;
            try
            {
                Vector3 target;
                float want;
                var cc = ToolsModifierControl.cameraController;
                if (cc == null)
                    return;
                if (cc.enabled)
                {
                    var id = InstanceManager.GetLocation(cc.GetTarget());
                    if (id.Type != InstanceType.Vehicle && id.Type != InstanceType.CitizenInstance)
                        return;
                    Quaternion r;
                    Vector3 size;
                    if (!InstanceManager.GetPosition(id, out target, out r, out size))
                        return;
                    want = cc.m_currentSize * .3f + size.z * .5f;
                }
                else if (Time.frameCount - cineFrame <= 1)
                {
                    target = cineTarget;
                    want = cineWant * .3f;
                }
                else
                    return;
                Vector3 pos;
                Quaternion rot;
                var t = cc.transform;
                if (!Inside(target, t.rotation, Mathf.Clamp(want, 6f, 28f), out pos, out rot))
                    return;
                t.position = pos;
                t.rotation = rot;
                cc.m_camera.nearClipPlane = .8f;
                Followed++;
                foreach (var f in blur)
                {
                    var b = f.GetValue(cc) as Behaviour;
                    if (b != null)
                        b.enabled = false;
                }
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        static readonly List<FieldInfo> blur = new List<FieldInfo>();

        public static void LampPrefix(RenderManager.CameraInfo cameraInfo)
        {
            if (!Active)
                return;
            try
            {
                var nm = Singleton<NetManager>.instance;
                var S = nm.m_segments.m_buffer;
                var N = nm.m_nodes.m_buffer;
                var ls = Singleton<RenderManager>.instance.lightSystem;
                Vector3 cam = cameraInfo.m_position;
                int n = 0;
                const float R = 400f;
                int x0 = Mathf.Clamp((int)((cam.x - R) / 64f + 135f), 0, 269),
                    x1 = Mathf.Clamp((int)((cam.x + R) / 64f + 135f), 0, 269),
                    z0 = Mathf.Clamp((int)((cam.z - R) / 64f + 135f), 0, 269),
                    z1 = Mathf.Clamp((int)((cam.z + R) / 64f + 135f), 0, 269);
                Color col = new Color(1f, .86f, .66f);
                block.Clear();
                block.SetColor(idColor, Color.white);
                block.SetVector(idIndex, new Vector4(0f, 0f, Glow, 0f));
                for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    ushort s = nm.m_segmentGrid[z * 270 + x];
                    int guard = 0;
                    while (s != 0 && guard++ < 36864)
                    {
                        Family f;
                        if (
                            (S[s].m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created
                            && byIndex.TryGetValue(S[s].m_infoIndex, out f)
                        )
                        {
                            Bezier3 b;
                            b.a = N[S[s].m_startNode].m_position;
                            b.d = N[S[s].m_endNode].m_position;
                            NetSegment.CalculateMiddlePoints(
                                b.a,
                                S[s].m_startDirection,
                                b.d,
                                S[s].m_endDirection,
                                true,
                                true,
                                out b.b,
                                out b.c
                            );
                            int k = Mathf.Max(1, Mathf.RoundToInt(S[s].m_averageLength / LampEvery));
                            for (int i = 0; i < k; i++)
                            {
                                float t = (i + .5f) / k;
                                Vector3 mid = b.Position(t),
                                    tg = b.Tangent(t),
                                    side = new Vector3(tg.z, 0f, -tg.x).normalized;
                                mid.y += f.Height - .1f;
                                int rows = f.Half > 7f ? 2 : 1;
                                for (int row = 0; row < rows; row++)
                                {
                                    Vector3 p = rows == 1 ? mid : mid + side * (f.Half * (row == 0 ? -.45f : .45f));
                                    float d = (p - cam).sqrMagnitude;
                                    if (d > R * R || !cameraInfo.Intersect(p, LampRange))
                                        continue;
                                    if (lampMesh != null && d < 300f * 300f)
                                        Graphics.DrawMesh(lampMesh, p, Quaternion.LookRotation(tg), lampMat, road, null, 0, block);
                                    if (d < LampReach * LampReach)
                                    {
                                        float fade = Mathf.Clamp01((LampReach - Mathf.Sqrt(d)) / 60f);
                                        ls.DrawLight(
                                            LightType.Point,
                                            p + Vector3.down * .7f,
                                            Vector3.down,
                                            Vector3.zero,
                                            col,
                                            LampPower * fade,
                                            LampRange,
                                            0f,
                                            0f,
                                            Haze
                                        );
                                        n++;
                                    }
                                }
                            }
                        }
                        s = S[s].m_nextGridSegment;
                    }
                }
                Lamps = n;
            }
            catch (Exception e)
            {
                Fail(e);
            }
        }

        // draw the real vehicle instead of the ghost
        public static void CarPrefix(ref bool underground, ref bool overground, ref Vehicle.Flags flags, ref float __state)
        {
            __state = -1f;
            if (!Active || !underground)
                return;
            overground = true;
            underground = false;
            flags &= ~Vehicle.Flags.Underground;
            Cars++;
            if (Headlights && setDay != null)
            {
                var ls = Singleton<RenderManager>.instance.lightSystem;
                __state = ls.DayLightIntensity;
                setDay(ls, 0f);
            }
        }

        public static void CarPostfix(float __state)
        {
            if (__state >= 0f)
                setDay(Singleton<RenderManager>.instance.lightSystem, __state);
        }

        // stairs have no model, hide people there
        public static bool WalkerPrefix(ref CitizenInstance __instance, ref bool __result)
        {
            if (!Active || __instance.m_path == 0u)
                return true;
            PathUnit.Position pos;
            int i = __instance.m_pathPositionIndex;
            if (i == 255)
                i = 0;
            if (!Singleton<PathManager>.instance.m_pathUnits.m_buffer[__instance.m_path].GetPosition(i >> 1, out pos) || pos.m_segment == 0)
                return true;
            var nm = Singleton<NetManager>.instance;
            var info = nm.m_segments.m_buffer[pos.m_segment].Info;
            if (info == null)
                return true;
            if (byIndex.ContainsKey(info.m_prefabDataIndex))
            {
                float y0 = nm.m_nodes.m_buffer[nm.m_segments.m_buffer[pos.m_segment].m_startNode].m_position.y,
                    y1 = nm.m_nodes.m_buffer[nm.m_segments.m_buffer[pos.m_segment].m_endNode].m_position.y;
                if (__instance.GetLastFramePosition().y < Mathf.Max(y0, y1) + 1.4f)
                    return true;
            }
            else if (!((info.m_netAI is PedestrianPathAI || info.m_netAI is PedestrianWayAI) && info.m_netAI.IsUnderground()))
                return true;
            __result = false;
            return false;
        }

        public static void PersonPrefix(ref bool underground)
        {
            if (Active)
                underground = false;
        }

        // far people
        public static bool CrowdPrefix(RenderManager.CameraInfo cameraInfo, CitizenInfo info)
        {
            if (!Active)
                return true;
            try
            {
                for (int i = 0; i < info.m_undergroundLodCount; i++)
                {
                    info.m_lodLocations[info.m_lodCount] = info.m_undergroundLodLocations[i];
                    var c = info.m_undergroundLodColors[i];
                    if (info.m_hasFourColorChannelsLod)
                        for (int k = 0; k < 4; k++)
                            info.m_lodColors[info.m_lodCount * 4 + k] = c;
                    else
                        info.m_lodColors[info.m_lodCount] = c;
                    info.m_lodMin = Vector3.Min(info.m_lodMin, info.m_undergroundLodMin);
                    info.m_lodMax = Vector3.Max(info.m_lodMax, info.m_undergroundLodMax);
                    if (++info.m_lodCount == info.m_lodLocations.Length)
                        CitizenInstance.RenderLod(cameraInfo, info);
                }
                info.m_undergroundLodCount = 0;
                info.m_undergroundLodMin = new Vector3(100000f, 100000f, 100000f);
                info.m_undergroundLodMax = new Vector3(-100000f, -100000f, -100000f);
                if (info.m_lodCount != 0)
                    CitizenInstance.RenderLod(cameraInfo, info);
            }
            catch (Exception e)
            {
                Fail(e);
            }
            return false;
        }

        public static float Dark,
            DarkTo = .9f;
        static UnityEngine.Rendering.SphericalHarmonicsL2 probe;
        static Color sky,
            equator,
            ground,
            flat;
        static float dayLight,
            sunS,
            moonS;
        static bool dimmed;
        static Light sun,
            moon;

        static bool Mine(Camera c)
        {
            return c != null && Dark > .001f && (c == drawn || c.CompareTag("MainCamera"));
        }

        static Camera drawn;

        public static void PreDraw(Camera c)
        {
            if (dimmed || !Active || !Mine(c))
                return;
            dimmed = true;
            float k = 1f - Dark;
            probe = RenderSettings.ambientProbe;
            sky = RenderSettings.ambientSkyColor;
            equator = RenderSettings.ambientEquatorColor;
            ground = RenderSettings.ambientGroundColor;
            flat = RenderSettings.ambientLight;
            dayLight = Shader.GetGlobalFloat(idDay);
            RenderSettings.ambientLight = flat * k;
            RenderSettings.ambientSkyColor = sky * k;
            RenderSettings.ambientEquatorColor = equator * k;
            RenderSettings.ambientGroundColor = ground * k;
            RenderSettings.ambientProbe = probe * k;
            Shader.SetGlobalFloat(idDay, dayLight * k);
            var dn = DayNightProperties.instance;
            sun = dn == null ? null : dn.sunLightSource;
            moon = dn == null ? null : dn.moonLightSource;
            if (sun != null)
            {
                sunS = sun.shadowStrength;
                sun.shadowStrength = Mathf.Lerp(sunS, 1f, Dark / DarkTo);
            }
            if (moon != null)
            {
                moonS = moon.shadowStrength;
                moon.shadowStrength = Mathf.Lerp(moonS, 1f, Dark / DarkTo);
            }
        }

        public static void PostDraw(Camera c)
        {
            if (!dimmed || !(c == drawn || c.CompareTag("MainCamera")))
                return;
            dimmed = false;
            RenderSettings.ambientLight = flat;
            RenderSettings.ambientSkyColor = sky;
            RenderSettings.ambientEquatorColor = equator;
            RenderSettings.ambientGroundColor = ground;
            RenderSettings.ambientProbe = probe;
            Shader.SetGlobalFloat(idDay, dayLight);
            if (sun != null)
                sun.shadowStrength = sunS;
            if (moon != null)
                moon.shadowStrength = moonS;
        }

        static readonly int idDay = Shader.PropertyToID("_GiantMarshmallow");

        // 0 outside, 1 well inside
        static float Cover(Vector3 p)
        {
            var tm = Singleton<TerrainManager>.instance;
            float s = 0f;
            for (int i = 0; i < 9; i++)
            {
                float a = i * Mathf.PI / 4f,
                    r = i == 8 ? 0f : 30f;
                s += Mathf.Clamp01((tm.SampleRawHeightSmooth(p + new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r)) - p.y - 1f) / 4f);
            }
            return Mathf.Clamp01((s / 9f - .55f) / .4f);
        }

        static void Fail(Exception e)
        {
            if (Errors++ == 0)
                Logger(e.ToString());
            if (Errors > 50)
            {
                Active = false;
                Built = false;
            }
        }

        static object harmony;

        static Type HarmonyType()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try
                {
                    t = asm.GetType("HarmonyLib.Harmony", false);
                }
                catch { }
                if (t != null && t.GetMethod("Patch") != null)
                    return t;
            }
            return null;
        }

        public static string Apply()
        {
            var ht = HarmonyType();
            if (ht == null)
                return "Harmony not loaded";
            Remove();
            Errors = 0;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo car = null,
                person = null,
                walker = null;
            foreach (var m in typeof(Vehicle).GetMethods(all))
                if (m.Name == "RenderInstance" && m.IsStatic)
                {
                    var ps = m.GetParameters();
                    if (ps[ps.Length - 1].Name == "overground")
                        car = m;
                }
            foreach (var m in typeof(CitizenInfo).GetMethods(all))
                if (m.Name == "SetRenderParameters")
                    foreach (var q in m.GetParameters())
                        if (q.Name == "underground")
                            person = m;
            foreach (var m in typeof(CitizenInstance).GetMethods(all))
                if (m.Name == "RenderInstance" && !m.IsStatic)
                    walker = m;
            var cam = typeof(RenderManager).GetMethod("UpdateCameraInfo", all);
            var pass = typeof(VehicleManager).GetMethod("EndRenderingImpl", all);
            var crowd = typeof(CitizenInstance).GetMethod("RenderUndergroundLod", all);
            var day = typeof(LightSystem).GetField("m_DayLightIntensity", all);
            if (car == null || person == null || walker == null || cam == null || pass == null || crowd == null || day == null)
                return "target method not found";
            var dm = new DynamicMethod("SetDay", null, new[] { typeof(LightSystem), typeof(float) }, typeof(Core), true);
            var il = dm.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, day);
            il.Emit(OpCodes.Ret);
            setDay = (Action<LightSystem, float>)dm.CreateDelegate(typeof(Action<LightSystem, float>));
            var h = Activator.CreateInstance(ht, HarmonyId);
            var hm = ht.Assembly.GetType("HarmonyLib.HarmonyMethod");
            var patch = ht.GetMethod("Patch", new[] { typeof(MethodBase), hm, hm, hm, hm });
            Func<string, object> mine = n => Activator.CreateInstance(hm, typeof(Core).GetMethod(n));
            MethodInfo late = null,
                cine = null;
            foreach (var m in typeof(CameraController).GetMethods(all))
                if (m.Name == "LateUpdate" || m.Name == "FpsBoosterLateUpdate")
                    late = m; // FPS Booster renames it
            foreach (var m in typeof(CinematicCameraController).GetMethods(all))
                if (m.Name == "TargetCamera")
                    cine = m;
            if (late == null || cine == null)
                return "camera methods not found";
            blur.Clear();
            foreach (var n in new[] { "m_DepthOfField", "m_TiltShift" })
            {
                var f = typeof(CameraController).GetField(n, all);
                if (f != null)
                    blur.Add(f);
            }
            patch.Invoke(h, new object[] { late, null, mine("Settle"), null, null });
            patch.Invoke(h, new object[] { cine, null, mine("CinePostfix"), null, null });
            patch.Invoke(h, new object[] { cam, mine("Settle"), mine("CameraPostfix"), null, null });
            patch.Invoke(h, new object[] { pass, mine("LampPrefix"), null, null, null });
            patch.Invoke(h, new object[] { car, mine("CarPrefix"), mine("CarPostfix"), null, null });
            patch.Invoke(h, new object[] { person, mine("PersonPrefix"), null, null, null });
            patch.Invoke(h, new object[] { walker, mine("WalkerPrefix"), null, null, null });
            patch.Invoke(h, new object[] { crowd, mine("CrowdPrefix"), null, null, null });
            Camera.onPreCull += PreDraw;
            Camera.onPostRender += PostDraw;
            harmony = h;
            return "ok";
        }

        public static void Remove()
        {
            Camera.onPreCull -= PreDraw;
            Camera.onPostRender -= PostDraw;
            Switch(false);
            var ht = HarmonyType();
            if (ht == null)
                return;
            var h = harmony ?? Activator.CreateInstance(ht, HarmonyId);
            var un = ht.GetMethod("UnpatchAll", new[] { typeof(string) });
            if (un != null)
                un.Invoke(h, new object[] { HarmonyId });
            harmony = null;
        }

        public static string Status()
        {
            string f = "";
            foreach (var x in families)
                f += x.Tunnel.name + " " + x.Half + "x" + x.Height + "; ";
            return "active="
                + Active
                + " built="
                + Built
                + " "
                + Info
                + " dark="
                + Dark.ToString("0.00")
                + " lamps="
                + Lamps
                + " cars="
                + Cars
                + " followed="
                + Followed
                + " railNodes="
                + RailNodes
                + " errors="
                + Errors
                + " | "
                + f;
        }
    }
}
