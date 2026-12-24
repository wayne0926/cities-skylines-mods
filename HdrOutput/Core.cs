using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using ColossalFramework;
using UnityEngine;
using UnityEngine.Rendering;
using Lut = ColossalFramework.ColorCorrectionLut;
using ToneMapping = ColossalFramework.ToneMapping;

namespace HdrOutput
{
    public class Settings_
    {
        public bool on = true;
        public float peak = 6,
            strength = 1,
            sharp = .75f,
            push = 0,
            colour = .5f,
            depth = 1.1f,
            from = .045f,
            vivid = .1f;
        public bool bars = false;
        public float lens = 35,
            hand = 1,
            aperture = 2.8f,
            shutter = .5f,
            corner = .85f,
            tone = 1.45f,
            light = 1,
            vignette = .1f,
            grain = .012f,
            dusk = 1.9f,
            buttonX = .953f,
            buttonY = .8f,
            shade = 1;

        [NonSerialized]
        public float go;
    }

    // Feeds the native side: scene before tone mapping, picture before the UI, and the current tone curve.
    public class Rig : MonoBehaviour
    {
        public static Rig I;
        readonly float[] P = new float[92];
        Camera cam;
        CommandBuffer cb;
        RenderTexture rt,
            bare,
            ramp,
            mid,
            curve;
        Texture2D rampSrc;
        Lut[] luts;
        ToneMapping tm;
        bool busy,
            lit,
            failed;
        float curveAt = -1;
        int seen = -99;
        const BindingFlags NP = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly MethodInfo tmM = typeof(ToneMapping).GetMethod("OnRenderImage", NP),
            luM = typeof(Lut).GetMethod("OnRenderImage", NP);

        void Awake()
        {
            I = this;
        }

        void Update()
        {
            if (failed)
                return;
            try
            {
                if (
                    Input.GetKeyDown(KeyCode.H)
                    && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                    && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                )
                {
                    Core.S.on = !Core.S.on;
                    Core.Changed();
                }
                if (!Core.S.on)
                    return;
                Core.tick();
                var c = Camera.main;
                var t = c != null ? c.GetComponent<ToneMapping>() : null;
                if (t == null)
                {
                    if (cam != null || rt != null)
                        Drop();
                    cam = null;
                    tm = null;
                }
                else
                {
                    int w = c.pixelWidth,
                        h = c.pixelHeight;
                    if (c != cam || rt == null || rt.width != w || rt.height != h || !rt.IsCreated() || !bare.IsCreated())
                    {
                        Drop();
                        cam = c;
                        tm = t;
                        Make(w, h);
                    }
                    var r = cam.pixelRect;
                    P[2] = r.x;
                    P[3] = Screen.height - r.y - r.height;
                    P[4] = w;
                    P[5] = h;
                }
                bool now = rt != null && Time.frameCount - seen <= 2;
                if (now != lit)
                {
                    lit = now;
                    Core.scene(now ? rt.GetNativeTexturePtr() : IntPtr.Zero);
                }
                P[6] = Screen.width;
                P[7] = Screen.height;
                var s = Core.S;
                P[12] = s.strength;
                P[13] = s.peak;
                P[14] = s.push;
                P[15] = .01f;
                P[16] = .1f;
                P[17] = s.colour;
                P[18] = s.sharp;
                P[23] = s.depth;
                P[24] = s.from;
                P[25] = s.vivid;
                P[38] = Cine > 0 || Core.DepthWanted > 0 ? 1 : 0;
                P[39] = Cine;
                if (Cine > 0)
                {
                    P[40] = s.corner;
                    P[41] = s.tone;
                    P[42] = s.light;
                    P[47] = s.shutter;
                    P[48] = s.aperture;
                    P[50] = s.vignette;
                    P[51] = s.grain;
                    P[73] = .35f;
                    P[74] = s.dusk;
                    bar = Mathf.MoveTowards(bar, s.bars ? 1 : 0, Time.unscaledDeltaTime / .6f);
                    P[75] = bar * bar * (3 - 2 * bar) * Mathf.Max(0, (1 - (float)Screen.width / Screen.height / 2.39f) / 2);
                }
                Core.prm(P, 92);
            }
            catch (Exception e)
            {
                failed = true;
                Core.Log("stopped: " + e);
                Core.off();
            }
        }

        static RenderTexture New(int w, int h, RenderTextureFormat f, RenderTextureReadWrite rw, string n)
        {
            var t = new RenderTexture(w, h, 0, f, rw)
            {
                name = "HDR Output " + n,
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };
            t.Create();
            return t;
        }

        void Make(int w, int h)
        {
            rt = New(w, h, RenderTextureFormat.RGB111110Float, RenderTextureReadWrite.Linear, "light");
            bare = New(w, h, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, "bare");
            Core.bare(bare.GetNativeTexturePtr());
            cb = new CommandBuffer { name = "HDR Output: picture before the interface" };
            cb.Blit(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget), bare);
            cam.AddCommandBuffer(CameraEvent.AfterImageEffects, cb);
            rampSrc = new Texture2D(256, 1, TextureFormat.RGBAHalf, false, true)
            {
                filterMode = FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var c = new Color[256];
            for (int i = 0; i < 256; i++)
            {
                float v = Mathf.Pow(2f, -8f + 14f * i / 255f);
                c[i] = new Color(v, v, v, 1f);
            }
            rampSrc.SetPixels(c);
            rampSrc.Apply(false, false);
            ramp = New(256, 1, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear, "ramp");
            mid = New(256, 1, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear, "mid");
            curve = New(256, 1, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear, "curve");
            Core.curve(curve.GetNativeTexturePtr());
            luts = cam.GetComponents<Lut>();
            curveAt = -1;
            seen = -99;
            lit = false;
        }

        public void Drop()
        {
            lit = false;
            Core.scene(IntPtr.Zero);
            Core.curve(IntPtr.Zero);
            Core.bare(IntPtr.Zero);
            if (cb != null)
            {
                if (cam != null)
                    cam.RemoveCommandBuffer(CameraEvent.AfterImageEffects, cb);
                cb.Release();
                cb = null;
            }
            foreach (var t in new[] { rt, bare, ramp, mid, curve })
                if (t != null)
                {
                    t.Release();
                    Destroy(t);
                }
            if (rampSrc != null)
                Destroy(rampSrc);
            rt = bare = ramp = mid = curve = null;
            rampSrc = null;
        }

        public void Before(ToneMapping self, RenderTexture source)
        {
            if (busy || failed || !Core.S.on || self != tm || rt == null || !rt.IsCreated())
                return;
            var old = RenderTexture.active;
            busy = true;
            try
            {
                Graphics.Blit(source, rt);
                if (Cine > 0 || Core.DepthWanted > 0)
                    Lens();
                if (Time.frameCount % 8 == 0 || Mathf.Abs(curveAt - tm.m_Luminance) > .01f)
                { // sample the tone curve
                    curveAt = tm.m_Luminance;
                    Lut lu = null;
                    foreach (var l in luts)
                        if (l != null && l.enabled)
                        {
                            lu = l;
                            break;
                        }
                    Graphics.Blit(rampSrc, ramp);
                    tmM.Invoke(tm, new object[] { ramp, lu != null ? mid : curve });
                    if (lu != null)
                        luM.Invoke(lu, new object[] { mid, curve });
                }
                seen = Time.frameCount;
            }
            catch (Exception e)
            {
                failed = true;
                Core.Log("stopped: " + e);
                Core.off();
            }
            finally
            {
                busy = false;
                RenderTexture.active = old;
            }
        }

        public static float Cine,
            Focus,
            Black;
        public static Vector4 Keep;
        public static Vector3 Tail;
        Matrix4x4 was;
        int wasAt = -9;
        float bar;

        void Lens() // camera and motion for the lens effects
        {
            if (Core.DepthWanted > 0)
                Core.DepthWanted--;
            var vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            var m = (wasAt == Time.frameCount - 1 ? was : vp) * cam.cameraToWorldMatrix;
            was = vp;
            wasAt = Time.frameCount;
            float t = Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2);
            P[43] = cam.nearClipPlane;
            P[44] = cam.farClipPlane;
            P[45] = t;
            P[46] = t * cam.aspect;
            for (int i = 0; i < 16; i++)
                P[56 + i] = m[i];
            var k = cam.worldToCameraMatrix.MultiplyPoint(Keep);
            P[52] = k.x;
            P[53] = k.y;
            P[54] = k.z;
            P[55] = Keep.w;
            k = cam.worldToCameraMatrix.MultiplyPoint(Tail);
            P[78] = k.x;
            P[79] = k.y;
            P[80] = k.z;
            P[49] = Focus;
            P[72] = Time.unscaledDeltaTime;
            P[76] = Time.frameCount % 997;
            P[77] = Black;
            Core.prm(P, 92);
        }

        void OnApplicationQuit()
        {
            Core.off();
        }

        void OnDestroy()
        {
            Drop();
            if (I == this)
                I = null;
        }
    }

    public static class Core
    {
        const string Id = "hdroutput";
        public static Settings_ S = new Settings_();

        [DllImport("/usr/lib/libSystem.B.dylib")]
        static extern IntPtr dlopen(string p, int f);

        [DllImport("/usr/lib/libSystem.B.dylib")]
        static extern IntPtr dlsym(IntPtr h, string s);

        [DllImport("/usr/lib/libSystem.B.dylib")]
        static extern IntPtr dlerror();

        delegate int DI();
        delegate void DV();
        delegate void DS(string s);
        delegate void DP(IntPtr p);
        delegate void DF(float[] f, int n);
        delegate int DB(byte[] b, int n);
        static IntPtr lib;
        static DI _on;
        static DV _off,
            _tick;
        static DS _shader,
            _dump;
        static DP _scene,
            _curve,
            _bare;
        static DF _prm;
        static DB _st;
        static GameObject go;

        public static void tick()
        {
            _tick();
        }

        public static void scene(IntPtr p)
        {
            _scene(p);
        }

        public static void curve(IntPtr p)
        {
            _curve(p);
        }

        public static void bare(IntPtr p)
        {
            _bare(p);
        }

        public static int DepthWanted;

        public static void prm(float[] f, int n)
        {
            _prm(f, n);
        }

        public static void off()
        {
            if (_off != null)
                _off();
        }

        public static void Dump(string b)
        {
            if (DepthWanted > 0 || Rig.I == null)
                _dump(b);
            else
                Rig.I.StartCoroutine(Soon(b));
        }

        static System.Collections.IEnumerator Soon(string b)
        {
            DepthWanted = 6;
            yield return null;
            yield return null;
            _dump(b);
        }

        static T Get<T>(string n)
            where T : class
        {
            var p = dlsym(lib, n);
            if (p == IntPtr.Zero)
                throw new Exception("missing " + n);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        public static string T(string en, string zh)
        {
            try
            {
                return ColossalFramework.Globalization.LocaleManager.instance.language == "zh" ? zh : en;
            }
            catch
            {
                return en;
            }
        }

        public static void Log(string s)
        {
            Debug.Log("[HdrOutput] " + s);
        }

        static string Cfg
        {
            get { return Path.Combine(ColossalFramework.IO.DataLocation.localApplicationData, "HdrOutput.txt"); }
        }

        static void Load()
        {
            try
            {
                if (!File.Exists(Cfg))
                    return;
                foreach (var l in File.ReadAllLines(Cfg))
                {
                    var a = l.Split('=');
                    var f = a.Length == 2 ? typeof(Settings_).GetField(a[0].Trim()) : null;
                    if (f != null)
                        f.SetValue(
                            S,
                            f.FieldType == typeof(bool) ? (object)(a[1].Trim() == "true") : float.Parse(a[1], CultureInfo.InvariantCulture)
                        );
                }
            }
            catch (Exception e)
            {
                Log("settings: " + e.Message);
            }
        }

        static void Save()
        {
            try
            {
                var o = new List<string>();
                foreach (var f in typeof(Settings_).GetFields())
                {
                    if (f.Name == "go")
                        continue;
                    var v = f.GetValue(S);
                    o.Add(f.Name + "=" + (v is bool ? ((bool)v ? "true" : "false") : ((float)v).ToString(CultureInfo.InvariantCulture)));
                }
                File.WriteAllLines(Cfg, o.ToArray());
            }
            catch (Exception e)
            {
                Log("settings: " + e.Message);
            }
        }

        public static void Keep()
        {
            Save();
        }

        public static void Changed()
        {
            int d = (int)S.go;
            S.go = 0;
            if (d != 0)
            {
                if (Cinema.I != null)
                    Cinema.I.Do(d);
                return;
            }
            Save();
            if (go == null)
                return;
            if (S.on)
                _on();
            else
                _off();
        }

        public static void Start(string dir)
        {
            try
            {
                if (go != null)
                    return;
                Load();
                if (Application.platform != RuntimePlatform.OSXPlayer || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal)
                {
                    Log("needs macOS with Metal, not started");
                    return;
                }
                if (lib == IntPtr.Zero)
                {
                    lib = dlopen(Path.Combine(dir, "libcshdr.dylib"), 2);
                    if (lib == IntPtr.Zero)
                        throw new Exception(Marshal.PtrToStringAnsi(dlerror()));
                }
                _on = Get<DI>("cshdr_on");
                _off = Get<DV>("cshdr_off");
                _tick = Get<DV>("cshdr_tick");
                _shader = Get<DS>("cshdr_shader");
                _dump = Get<DS>("cshdr_dump");
                _scene = Get<DP>("cshdr_scene");
                _curve = Get<DP>("cshdr_curve");
                _bare = Get<DP>("cshdr_bare");
                _prm = Get<DF>("cshdr_params");
                _st = Get<DB>("cshdr_status");
                _shader(File.ReadAllText(Path.Combine(dir, "hdr.metal")));
                go = new GameObject("HDR Output") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.AddComponent<Rig>();
                go.AddComponent<Cinema>();
                Patch(true);
                if (S.on)
                    _on();
                Log("started: " + Status());
            }
            catch (Exception e)
            {
                Log("not started: " + e);
                Stop();
            }
        }

        public static void Stop()
        {
            try
            {
                if (_off != null)
                    _off();
                Patch(false);
            }
            catch (Exception e)
            {
                Log("stop: " + e.Message);
            }
            if (go != null)
                UnityEngine.Object.Destroy(go);
            go = null;
        }

        public static string Status()
        {
            if (_st == null)
                return "not loaded";
            var b = new byte[4096];
            int n = _st(b, b.Length);
            return (Cinema.I != null && Cinema.I.On ? "cinema " + Rig.Cine + " shadows " + QualitySettings.shadowDistance + " " : "")
                + System.Text.Encoding.UTF8.GetString(b, 0, Math.Min(n, b.Length - 1));
        }

        public static bool Follow(InstanceID __0)
        {
            try
            {
                return Cinema.I == null || !S.on || !Cinema.I.Board(__0);
            }
            catch (Exception e)
            {
                Log("boarding: " + e);
                return true;
            }
        }

        public static void Place()
        {
            if (Cinema.I != null)
                Cinema.I.Frame();
        }

        public static bool Escape()
        {
            return Cinema.I == null || !Cinema.I.Esc();
        }

        public static bool Shortcut(KeyCode keyCode)
        {
            return Cinema.I == null || !Cinema.I.On || keyCode == KeyCode.Space || (keyCode >= KeyCode.Alpha1 && keyCode <= KeyCode.Alpha3);
        }

        public static void Before(ToneMapping __instance, RenderTexture source)
        {
            if (Rig.I != null)
                Rig.I.Before(__instance, source);
        }

        public static void Patch(bool on)
        {
            Type ht = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = null;
                try
                {
                    t = a.GetType("HarmonyLib.Harmony", false);
                }
                catch { }
                if (t != null && t.GetMethod("Patch") != null)
                {
                    ht = t;
                    break;
                }
            }
            if (ht == null)
            {
                if (on)
                    Log("Harmony not loaded yet");
                return;
            } // retried in Loading
            var h = Activator.CreateInstance(ht, Id);
            ht.GetMethod("UnpatchAll", new[] { typeof(string) }).Invoke(h, new object[] { Id });
            if (!on || go == null)
                return;
            var hm = ht.Assembly.GetType("HarmonyLib.HarmonyMethod");
            var m = typeof(ToneMapping).GetMethod("OnRenderImage", BindingFlags.Instance | BindingFlags.NonPublic);
            ht.GetMethod("Patch", new[] { typeof(MethodBase), hm, hm, hm, hm })
                .Invoke(h, new object[] { m, Activator.CreateInstance(hm, typeof(Core).GetMethod("Before")), null, null, null });
            Action<string, string> put = (n, pre) =>
            {
                var o = (n == "UpdateCameraInfo" ? typeof(RenderManager) : typeof(GameKeyShortcuts)).GetMethod(
                    n,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
                );
                if (o != null)
                    ht.GetMethod("Patch", new[] { typeof(MethodBase), hm, hm, hm, hm })
                        .Invoke(h, new object[] { o, Activator.CreateInstance(hm, typeof(Core).GetMethod(pre)), null, null, null });
                else
                    Log("no " + n);
            };
            put("UpdateCameraInfo", "Place");
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var ft = a.GetType("FPSCamera.Cam.Controller.FPSCamController", false);
                var fm = ft != null ? ft.GetMethod("StartFollowing") : null;
                if (fm != null)
                {
                    ht.GetMethod("Patch", new[] { typeof(MethodBase), hm, hm, hm, hm })
                        .Invoke(h, new object[] { fm, Activator.CreateInstance(hm, typeof(Core).GetMethod("Follow")), null, null, null });
                    Log("took over the first-person buttons");
                }
            }
            put("Escape", "Escape");
            put("SteamEscape", "Escape");
            put("OnProcessKeyEvent", "Shortcut");
        }
    }
}
