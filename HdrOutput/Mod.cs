using System;
using System.Reflection;
using ColossalFramework.Plugins;
using ICities;

namespace HdrOutput
{
    public class Mod : IUserMod
    {
        public string Name => "HDR Output (Mac)";
        public string Description => "Real HDR on XDR/HDR displays, plus a cinema camera.";

        static string Dir()
        {
            var p = PluginManager.instance.FindPluginInfo(Assembly.GetExecutingAssembly());
            return p?.modPath;
        }

        public void OnEnabled() => Core.Start(Dir());

        public void OnDisabled() => Core.Stop();

        public void OnSettingsUI(UIHelperBase h)
        {
            var s = Core.S;
            var g = h.AddGroup("HDR");
            g.AddCheckbox(Core.T("On (Ctrl+Shift+H)", "开启 (Ctrl+Shift+H)"), s.on, v => Set(() => s.on = v));
            Slider(g, "Peak", "峰值", 2, 10, .5f, s.peak, v => s.peak = v);
            Slider(g, "Highlights", "高光", 0, 1.5f, .05f, s.strength, v => s.strength = v);
            Slider(g, "Depth", "层次", 0, 2, .1f, s.depth, v => s.depth = v);
            Slider(g, "Colour", "鲜艳", 0, .5f, .05f, s.vivid, v => s.vivid = v);
            Slider(g, "Sharpness", "锐度", .5f, 1, .05f, s.sharp, v => s.sharp = v);

            var c = h.AddGroup(Core.T("Cinema mode (Ctrl+Shift+C)", "电影模式 (Ctrl+Shift+C)"));
            c.AddCheckbox(Core.T("Black bars (B)", "宽银幕 (B)"), s.bars, v => Set(() => s.bars = v));
            Slider(c, "Contrast", "对比", 1.1f, 1.7f, .05f, s.tone, v => s.tone = v);
            Slider(c, "Exposure", "曝光", .6f, 1.6f, .05f, s.light, v => s.light = v);
            Slider(c, "Camera shake", "手持晃动", 0, 2, .1f, s.hand, v => s.hand = v);
            Slider(c, "Motion blur", "动态模糊", 0, .6f, .05f, s.shutter, v => s.shutter = v);
        }

        static void Set(Action a)
        {
            a();
            Core.Changed();
        }

        static void Slider(UIHelperBase g, string en, string zh, float min, float max, float step, float val, Action<float> set)
        {
            g.AddSlider(Core.T(en, zh), min, max, step, val, v => Set(() => set(v)));
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode) => Core.Patch(true);
    }
}
