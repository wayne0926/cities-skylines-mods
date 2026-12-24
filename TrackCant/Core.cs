using System;
using System.IO;
using System.Reflection;
using ColossalFramework;
using UnityEngine;

namespace TrackCant
{
    public static class Core
    {
        public const string HarmonyId = "trackcant";
        public static float MaxDeg = 10f;
        public static float TrainDeg = 6f;
        const float Speed = 22.2f,
            G = 9.81f; // 80 km/h
        const float Twist = .0052f; // max change per metre
        const float TrainTwist = .0026f;
        public static int Errors,
            Rolled;
        public static float LastRoll;
        public static Action<string> Logger = s => Debug.Log("[TrackCant] " + s);
        static string Cfg
        {
            get { return Path.Combine(ColossalFramework.IO.DataLocation.localApplicationData, "TrackCant.txt"); }
        }

        // 1 = monorail, 2 = train, -1 = leave alone
        static readonly sbyte[] kind = new sbyte[65536];

        public static void Reset()
        {
            Array.Clear(kind, 0, kind.Length);
        }

        static int Kind(ref NetSegment s)
        {
            sbyte k = kind[s.m_infoIndex];
            if (k == 0)
            {
                var i = s.Info;
                if (i == null || i.m_lanes == null)
                    return -1;
                int beams = 0,
                    rails = 0;
                bool stop = false;
                foreach (var l in i.m_lanes)
                {
                    if (l.m_vehicleType == VehicleInfo.VehicleType.Monorail)
                        beams++;
                    if (l.m_vehicleType == VehicleInfo.VehicleType.Train)
                        rails++;
                    if (l.m_stopType != VehicleInfo.VehicleType.None)
                        stop = true;
                }
                kind[s.m_infoIndex] = k = (sbyte)(
                    stop ? -1
                    : i.m_netAI is MonorailTrackAI && beams == 2 ? 1
                    : (i.m_netAI is TrainTrackAI || i.m_netAI is TrainTrackBridgeAI)
                    && rails > 0
                    && !i.name.Contains("Cargo")
                    && !i.name.Contains("Station")
                        ? 2
                    : -1
                );
            }
            return (s.m_flags & (NetSegment.Flags.Created | NetSegment.Flags.Deleted)) == NetSegment.Flags.Created ? k : -1;
        }

        static bool Plain(ref NetSegment s)
        {
            return Kind(ref s) > 0;
        }

        static float Max(int kind)
        {
            return Mathf.Tan((kind == 2 ? TrainDeg : MaxDeg) * Mathf.Deg2Rad);
        }

        // left positive
        static float Curvature(ref NetSegment s, ushort from)
        {
            var N = Singleton<NetManager>.instance.m_nodes.m_buffer;
            bool st = s.m_startNode == from;
            Vector3 a = st ? s.m_startDirection : s.m_endDirection,
                b = st ? -s.m_endDirection : -s.m_startDirection;
            float len = Mathf.Max(8f, Vector2.Distance(VectorXZ(N[s.m_startNode].m_position), VectorXZ(N[s.m_endNode].m_position)));
            return Mathf.Atan2(a.x * b.z - a.z * b.x, a.x * b.x + a.z * b.z) / len;
        }

        static Vector2 VectorXZ(Vector3 v)
        {
            return new Vector2(v.x, v.z);
        }

        static float Wanted(ushort node, ushort a, out ushort next)
        {
            var nm = Singleton<NetManager>.instance;
            next = 0;
            ushort b = 0;
            for (int i = 0; i < 8; i++)
            {
                ushort s = nm.m_nodes.m_buffer[node].GetSegment(i);
                if (s == 0 || s == a)
                    continue;
                if (b != 0 || !Plain(ref nm.m_segments.m_buffer[s]))
                    return 0f;
                b = s;
            }
            if (b == 0)
                return 0f;
            int kd = Kind(ref nm.m_segments.m_buffer[a]);
            if (Kind(ref nm.m_segments.m_buffer[b]) != kd)
                return 0f;
            next = b;
            float kb = Curvature(ref nm.m_segments.m_buffer[b], node),
                ka = -Curvature(ref nm.m_segments.m_buffer[a], node),
                k = (ka + kb) * .5f;
            // S bends pass through level
            if (ka * kb < 0f)
                k =
                    Mathf.Sign(k)
                    * Mathf.Max(0f, Mathf.Max(Mathf.Abs(ka), Mathf.Abs(kb)) - 3f * Mathf.Min(Mathf.Abs(ka), Mathf.Abs(kb)))
                    * .5f;
            float max = Max(kd);
            return Mathf.Clamp(k * Speed * Speed / G, -max, max);
        }

        // cross slope at a node, limited so the track never twists too fast
        public static float Cant(ushort node, out Vector3 right)
        {
            right = Vector3.right;
            if (node == 0)
                return 0f;
            var nm = Singleton<NetManager>.instance;
            ushort a = 0,
                b;
            for (int i = 0; i < 8 && a == 0; i++)
                a = nm.m_nodes.m_buffer[node].GetSegment(i);
            if (a == 0 || !Plain(ref nm.m_segments.m_buffer[a]))
                return 0f;
            float c = Wanted(node, a, out b);
            if (b == 0)
                return 0f;
            Vector3 d = nm.m_segments.m_buffer[b].GetDirection(node) - nm.m_segments.m_buffer[a].GetDirection(node);
            d.y = 0;
            d.Normalize();
            right = new Vector3(d.z, 0f, -d.x);
            float left = Mathf.Max(0f, c),
                other = Mathf.Max(0f, -c),
                twist = Kind(ref nm.m_segments.m_buffer[a]) == 2 ? TrainTwist : Twist,
                reach = Max(Kind(ref nm.m_segments.m_buffer[a])) / twist;
            for (int way = 0; way < 2; way++)
            {
                ushort s = way == 0 ? b : a,
                    n = node;
                float gone = 0f;
                int guard = 0;
                while (s != 0 && guard++ < 16)
                {
                    ushort m = nm.m_segments.m_buffer[s].GetOtherNode(n);
                    gone += Vector2.Distance(VectorXZ(nm.m_nodes.m_buffer[n].m_position), VectorXZ(nm.m_nodes.m_buffer[m].m_position));
                    if (gone >= reach)
                        break;
                    ushort next;
                    float w = Wanted(m, s, out next);
                    if (way == 1)
                        w = -w;
                    left = Mathf.Min(left, Mathf.Max(0f, w) + twist * gone);
                    other = Mathf.Min(other, Mathf.Max(0f, -w) + twist * gone);
                    n = m;
                    s = next;
                }
            }
            return left - other;
        }

        public static void CornerPostfix(ref NetSegment __instance, bool start, ref Vector3 cornerPos)
        {
            try
            {
                if (!Plain(ref __instance))
                    return;
                ushort n = start ? __instance.m_startNode : __instance.m_endNode;
                Vector3 r;
                float c = Cant(n, out r);
                if (c == 0f)
                    return;
                Vector3 o = cornerPos - Singleton<NetManager>.instance.m_nodes.m_buffer[n].m_position;
                cornerPos.y += c * (o.x * r.x + o.z * r.z);
            }
            catch (Exception e)
            {
                if (Errors++ == 0)
                    Logger(e.ToString());
            }
        }

        public static void StepPostfix(TrainAI __instance, ref Vehicle.Frame frameData)
        {
            try
            {
                if (__instance.m_info == null)
                    return;
                var t = __instance.m_info.m_vehicleType;
                if (t != VehicleInfo.VehicleType.Monorail && t != VehicleInfo.VehicleType.Train)
                    return;
                if (t == VehicleInfo.VehicleType.Train && frameData.m_underground)
                    return;
                float roll =
                    t == VehicleInfo.VehicleType.Train
                        ? RollTrain(frameData.m_position, frameData.m_rotation * Vector3.forward)
                        : Roll(frameData.m_position, frameData.m_rotation * Vector3.forward);
                if (roll == 0f)
                    return;
                frameData.m_rotation = frameData.m_rotation * Quaternion.Euler(0f, 0f, roll);
                Rolled++;
                LastRoll = roll;
            }
            catch (Exception e)
            {
                if (Errors++ == 0)
                    Logger(e.ToString());
            }
        }

        static bool Beams(ref NetSegment s, out uint a, out uint b)
        {
            var L = Singleton<NetManager>.instance.m_lanes.m_buffer;
            var info = s.Info;
            uint id = s.m_lanes;
            a = b = 0;
            for (int i = 0; i < info.m_lanes.Length && id != 0; i++, id = L[id].m_nextLane)
                if (info.m_lanes[i].m_vehicleType == VehicleInfo.VehicleType.Monorail)
                {
                    if (a == 0)
                        a = id;
                    else
                        b = id;
                }
            return b != 0;
        }

        // roll in degrees, right side up positive
        public static float Roll(Vector3 p, Vector3 forward)
        {
            var nm = Singleton<NetManager>.instance;
            var S = nm.m_segments.m_buffer;
            var L = nm.m_lanes.m_buffer;
            float best = 9f;
            Vector3 across = Vector3.zero;
            int x0 = Mathf.Clamp((int)(p.x / 64f + 135f) - 1, 0, 269),
                z0 = Mathf.Clamp((int)(p.z / 64f + 135f) - 1, 0, 269);
            for (int z = z0; z <= Mathf.Min(z0 + 2, 269); z++)
            for (int x = x0; x <= Mathf.Min(x0 + 2, 269); x++)
            {
                ushort s = nm.m_segmentGrid[z * 270 + x];
                int guard = 0;
                while (s != 0 && guard++ < 36864)
                {
                    uint a,
                        b;
                    if (Kind(ref S[s]) == 1 && S[s].m_bounds.SqrDistance(p) < 144f && Beams(ref S[s], out a, out b))
                    {
                        Vector3 pa,
                            pb;
                        float o;
                        L[a].GetClosestPosition(p, out pa, out o);
                        L[b].GetClosestPosition(p, out pb, out o);
                        float e = Mathf.Min(Vector3.SqrMagnitude(pa - p), Vector3.SqrMagnitude(pb - p));
                        if (e < best)
                        {
                            best = e;
                            across = pb - pa;
                        }
                    }
                    s = S[s].m_nextGridSegment;
                }
            }
            float side = across.x * forward.z - across.z * forward.x;
            if (Mathf.Abs(side) < .5f)
                return 0f;
            return Mathf.Atan(across.y / side * Mathf.Sqrt(forward.x * forward.x + forward.z * forward.z)) * Mathf.Rad2Deg;
        }

        public static float RollTrain(Vector3 p, Vector3 forward)
        {
            var nm = Singleton<NetManager>.instance;
            var S = nm.m_segments.m_buffer;
            var L = nm.m_lanes.m_buffer;
            float best = 9f,
                at = 0f;
            ushort seg = 0;
            int x0 = Mathf.Clamp((int)(p.x / 64f + 135f) - 1, 0, 269),
                z0 = Mathf.Clamp((int)(p.z / 64f + 135f) - 1, 0, 269);
            for (int z = z0; z <= Mathf.Min(z0 + 2, 269); z++)
            for (int x = x0; x <= Mathf.Min(x0 + 2, 269); x++)
            {
                ushort s = nm.m_segmentGrid[z * 270 + x];
                int guard = 0;
                while (s != 0 && guard++ < 36864)
                {
                    var info = S[s].Info;
                    if (info != null && (info.m_vehicleTypes & VehicleInfo.VehicleType.Train) != 0 && S[s].m_bounds.SqrDistance(p) < 9f)
                    {
                        uint id = S[s].m_lanes;
                        for (int i = 0; i < info.m_lanes.Length && id != 0; i++, id = L[id].m_nextLane)
                        {
                            if (info.m_lanes[i].m_vehicleType != VehicleInfo.VehicleType.Train)
                                continue;
                            Vector3 q;
                            float o;
                            L[id].GetClosestPosition(p, out q, out o);
                            float e = Vector3.SqrMagnitude(q - p);
                            if (e < best)
                            {
                                best = e;
                                at = o;
                                seg = s;
                            }
                        }
                    }
                    s = S[s].m_nextGridSegment;
                }
            }
            if (seg == 0 || Kind(ref S[seg]) != 2)
                return 0f;
            Vector3 ra,
                rb;
            float a = Cant(S[seg].m_startNode, out ra),
                b = Cant(S[seg].m_endNode, out rb);
            if (a == 0f && b == 0f)
                return 0f;
            a *= Mathf.Sign(ra.x * forward.z - ra.z * forward.x);
            b *= Mathf.Sign(rb.x * forward.z - rb.z * forward.x);
            return Mathf.Atan(Mathf.Lerp(a, b, at * at * (3f - 2f * at))) * Mathf.Rad2Deg;
        }

        // sim thread
        public static string Refresh()
        {
            var nm = Singleton<NetManager>.instance;
            var S = nm.m_segments.m_buffer;
            var L = nm.m_lanes.m_buffer;
            var N = nm.m_nodes.m_buffer;
            int[] n = new int[3],
                lean = new int[3];
            float[] top = new float[3];
            var keep = new System.Collections.Generic.List<int>();
            for (int i = 1; i < S.Length; i++)
            {
                int k = S[i].m_flags == NetSegment.Flags.None ? -1 : Kind(ref S[i]);
                if (k < 1)
                    continue;
                keep.Clear();
                int g = 0;
                for (uint id = S[i].m_lanes; id != 0 && g++ < 64; id = L[id].m_nextLane)
                    keep.Add(L[id].m_firstTarget << 8 | L[id].m_lastTarget);
                S[i].UpdateLanes((ushort)i, true);
                g = 0;
                for (uint id = S[i].m_lanes; id != 0 && g < keep.Count; id = L[id].m_nextLane)
                {
                    L[id].m_firstTarget = (byte)(keep[g] >> 8);
                    L[id].m_lastTarget = (byte)keep[g++];
                }
                nm.UpdateSegmentRenderer((ushort)i, true);
                n[k]++;
                Vector3 r;
                float c = Mathf.Max(Mathf.Abs(Cant(S[i].m_startNode, out r)), Mathf.Abs(Cant(S[i].m_endNode, out r)));
                if (c > .002f)
                    lean[k]++;
                top[k] = Mathf.Max(top[k], c);
            }
            for (int i = 1; i < N.Length; i++)
            {
                Vector3 r;
                if (N[i].m_flags != NetNode.Flags.None && Cant((ushort)i, out r) != 0f)
                    nm.UpdateNodeRenderer((ushort)i, true);
            }
            return "monorail "
                + lean[1]
                + " of "
                + n[1]
                + " lean, up to "
                + (Mathf.Atan(top[1]) * Mathf.Rad2Deg).ToString("0.0")
                + " deg; railway "
                + lean[2]
                + " of "
                + n[2]
                + ", up to "
                + (Mathf.Atan(top[2]) * Mathf.Rad2Deg).ToString("0.0")
                + " deg";
        }

        // sim thread. A few segments per call, returns where to go on, 0 = done
        public static int Ground(int from, int most)
        {
            var nm = Singleton<NetManager>.instance;
            var S = nm.m_segments.m_buffer;
            var N = nm.m_nodes.m_buffer;
            for (int i = Mathf.Max(1, from); i < S.Length; i++)
            {
                if (S[i].m_flags == NetSegment.Flags.None || Kind(ref S[i]) != 2 || !S[i].Info.m_flattenTerrain)
                    continue;
                Vector3 r;
                ushort a = S[i].m_startNode,
                    b = S[i].m_endNode;
                if (!all && Cant(a, out r) == 0f && Cant(b, out r) == 0f)
                    continue;
                if (most-- <= 0)
                    return i;
                var m = S[i].m_bounds;
                TerrainModify.UpdateArea(m.min.x, m.min.z, m.max.x, m.max.z, true, true, false);
            }
            return 0;
        }

        public static bool all;

        public static void GroundAll(bool everything)
        {
            all = everything;
            Next(1, ++job);
        }

        static int job;

        static void Next(int from, int id)
        {
            Singleton<SimulationManager>.instance.AddAction(() =>
            {
                if (id != job)
                    return;
                int n = Ground(from, 2);
                if (n != 0)
                    Next(n, id);
                else
                    all = false;
            });
        }

        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

        public static bool InGame => Singleton<LoadingManager>.exists && Singleton<LoadingManager>.instance.m_loadingComplete;

        public static void Load()
        {
            try
            {
                float f;
                if (!File.Exists(Cfg))
                    return;
                var l = File.ReadAllText(Cfg).Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                if (l.Length > 0 && float.TryParse(l[0], System.Globalization.NumberStyles.Float, Inv, out f))
                    MaxDeg = Mathf.Clamp(f, 0f, 15f);
                if (l.Length > 1 && float.TryParse(l[1], System.Globalization.NumberStyles.Float, Inv, out f))
                    TrainDeg = Mathf.Clamp(f, 0f, 8f);
            }
            catch (Exception e)
            {
                Logger(e.Message);
            }
        }

        public static void Save()
        {
            try
            {
                File.WriteAllText(Cfg, MaxDeg.ToString(Inv) + "\n" + TrainDeg.ToString(Inv));
            }
            catch (Exception e)
            {
                Logger(e.Message);
            }
        }

        public static string Status()
        {
            return "{\"patched\":"
                + (harmony != null ? "true" : "false")
                + ",\"max\":"
                + MaxDeg.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"train\":"
                + TrainDeg.ToString(Inv)
                + ",\"rolled\":"
                + Rolled
                + ",\"lastRoll\":"
                + LastRoll.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"errors\":"
                + Errors
                + "}";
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
            Load();
            MethodInfo corner = null,
                step = null;
            foreach (var m in typeof(NetSegment).GetMethods())
                if (m.Name == "CalculateCorner" && !m.IsStatic && m.GetParameters().Length == 8)
                    corner = m;
            foreach (var m in typeof(TrainAI).GetMethods())
                if (m.Name == "SimulationStep" && m.DeclaringType == typeof(TrainAI) && m.GetParameters().Length == 6)
                    step = m;
            if (corner == null || step == null)
                return "target method not found";
            var h = Activator.CreateInstance(ht, HarmonyId);
            var hm = ht.Assembly.GetType("HarmonyLib.HarmonyMethod");
            var patch = ht.GetMethod("Patch", new[] { typeof(MethodBase), hm, hm, hm, hm });
            patch.Invoke(
                h,
                new object[] { corner, null, Activator.CreateInstance(hm, typeof(Core).GetMethod("CornerPostfix")), null, null }
            );
            patch.Invoke(h, new object[] { step, null, Activator.CreateInstance(hm, typeof(Core).GetMethod("StepPostfix")), null, null });
            harmony = h;
            return "ok";
        }

        public static void Remove()
        {
            var ht = HarmonyType();
            if (ht == null)
                return;
            var h = harmony ?? Activator.CreateInstance(ht, HarmonyId);
            var un = ht.GetMethod("UnpatchAll", new[] { typeof(string) });
            if (un != null)
                un.Invoke(h, new object[] { HarmonyId });
            harmony = null;
        }
    }
}
