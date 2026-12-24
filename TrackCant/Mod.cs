using ColossalFramework;
using ICities;

namespace TrackCant
{
    public class Mod : IUserMod
    {
        public string Name => "Track Cant";
        public string Description => "Train and monorail tracks lean into curves.";

        public void OnEnabled() => Core.Apply();

        public void OnDisabled()
        {
            Core.Remove();
            if (!Core.InGame)
                return;
            Singleton<SimulationManager>.instance.AddAction(() =>
            {
                Core.Refresh();
                Core.GroundAll(true);
            });
        }

        public void OnSettingsUI(UIHelperBase ui)
        {
            Core.Load();
            ui.AddSlider("Monorail max angle", 0, 12, .5f, Core.MaxDeg, v =>
            {
                Core.MaxDeg = v;
                Changed();
            });
            ui.AddSlider("Train max angle", 0, 8, .5f, Core.TrainDeg, v =>
            {
                Core.TrainDeg = v;
                Changed();
            });
        }

        static void Changed()
        {
            Core.Save();
            if (!Core.InGame)
                return;
            Singleton<SimulationManager>.instance.AddAction(() =>
            {
                Core.Refresh();
                Core.GroundAll(false);
            });
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnCreated(ILoading loading)
        {
            Core.Reset();
            Core.Apply();
        }

        public override void OnLevelUnloading() => Core.Reset();

        public override void OnLevelLoaded(LoadMode mode) => Singleton<SimulationManager>.instance.AddAction(() => Core.Refresh());
    }
}
