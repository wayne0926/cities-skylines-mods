using ICities;

namespace QuayWalk
{
    public class Mod : IUserMod
    {
        public string Name
        {
            get { return "Quay Walk Fix"; }
        }
        public string Description
        {
            get { return "People stop walking for miles along quays."; }
        }
    }

    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode)
        {
            Core.Apply();
        }

        public override void OnLevelUnloading()
        {
            Core.Restore();
        }
    }
}
