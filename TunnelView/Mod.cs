using ColossalFramework;
using ICities;

namespace TunnelView
{
    public class Mod : IUserMod
    {
        public string Name
        {
            get { return "Tunnel View"; }
        }
        public string Description
        {
            get { return "See the inside of tunnels when the camera follows a vehicle."; }
        }

        public void OnEnabled()
        {
            if (Singleton<LoadingManager>.exists && Singleton<LoadingManager>.instance.m_loadingComplete)
                Loading.Start();
        }

        public void OnDisabled()
        {
            Loading.Stop();
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public static void Start()
        {
            Core.Logger(Core.Build() + " / " + Core.Apply());
            Singleton<SimulationManager>.instance.AddAction(() => Core.Logger(Core.RefreshRails()));
        }

        public static void Stop()
        {
            Core.Remove();
            bool was = Core.Built;
            Core.Unbuild();
            if (was && Singleton<LoadingManager>.exists && Singleton<LoadingManager>.instance.m_loadingComplete)
                Singleton<SimulationManager>.instance.AddAction(() => Core.RefreshRails());
        }

        public override void OnLevelLoaded(LoadMode mode)
        {
            if (
                mode == LoadMode.LoadGame
                || mode == LoadMode.NewGame
                || mode == LoadMode.LoadScenario
                || mode == LoadMode.NewGameFromScenario
            )
                Start();
        }

        public override void OnLevelUnloading()
        {
            Core.Remove();
            Core.Unbuild();
        }
    }
}
