using System.Collections.Generic;

namespace QuayWalk
{
    // Quay paths have speed 1, same as a metro line. Sidewalks have 0.25.
    public static class Core
    {
        const float Sidewalk = 0.25f;
        static readonly Dictionary<NetInfo.Lane, float> old = new Dictionary<NetInfo.Lane, float>();

        public static int Apply()
        {
            for (uint i = 0; i < PrefabCollection<NetInfo>.LoadedCount(); i++)
            {
                var info = PrefabCollection<NetInfo>.GetLoaded(i);
                if (info == null || !(info.m_netAI is QuayAI))
                    continue;
                foreach (var lane in info.m_lanes)
                {
                    if (lane.m_laneType != NetInfo.LaneType.Pedestrian || lane.m_speedLimit <= Sidewalk || old.ContainsKey(lane))
                        continue;
                    old[lane] = lane.m_speedLimit;
                    lane.m_speedLimit = Sidewalk;
                }
            }
            return old.Count;
        }

        public static void Restore()
        {
            foreach (var p in old)
                p.Key.m_speedLimit = p.Value;
            old.Clear();
        }
    }
}
