using System;
using System.Collections.Generic;
using System.Reflection;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;

namespace HdrOutput
{
    public class Cinema : MonoBehaviour
    {
        public enum Shot
        {
            Free,
            Cab,
            Chase,
            Side,
            Road,
        }

        public static Cinema I;
        public bool On
        {
            get { return phase != 0; }
        }

        static string T(string en, string zh) => Core.T(en, zh);

        static string[] Names =>
            new[] { T("Free", "自由镜头"), T("Cab", "车头视角"), T("Chase", "跟拍"), T("Side", "侧面跟拍"), T("Roadside", "路边机位") };
        int phase; // 0 off, 1 on, 2 leaving
        float mix,
            black,
            blackTo,
            hint,
            idle,
            shotAge;
        string hintText = "";
        Action atBlack;
        Camera cam;
        CameraController cc;
        Vector3 pos,
            vel,
            home;
        Quaternion homeRot;
        float homeFov,
            homeNear,
            homeShadow,
            homeHeight;
        ToolBase homeTool;
        InfoManager.InfoMode homeInfo;
        InfoManager.SubInfoMode homeSub;
        readonly List<MonoBehaviour> quiet = new List<MonoBehaviour>();
        float yaw,
            yawV,
            yawT,
            pitch,
            pitchV,
            pitchT,
            mm = 35,
            mmV,
            mmT = 35,
            outT;
        Vector3 outPos;
        Quaternion outRot;
        float outFov;

        Shot shot;
        InstanceID who;
        bool fresh,
            director,
            below;
        int only;
        float avYaw,
            avYawV,
            avTilt,
            avTiltV,
            seek;
        int avoid;
        Vector3 fp,
            fv;
        float dir,
            dirV,
            slope,
            slopeV,
            bank,
            lean,
            leanV,
            lookYaw,
            lookPitch,
            lookYawT,
            lookPitchT,
            half = 2,
            tall = 2;
        Vector3 tripod,
            nose,
            end;
        float thick = 1,
            pace = 1;
        Vector3 lastMouse;
        readonly System.Random rnd = new System.Random();
        Font font;
        GUIStyle style;
        List<string> trace;

        void Awake()
        {
            I = this;
        }

        void OnDestroy()
        {
            if (phase != 0)
            {
                try
                {
                    Land();
                }
                catch { }
                Restore();
            }
            if (button != null)
                Destroy(button.gameObject);
            if (I == this)
                I = null;
        }

        static float Ease(float dt, float tau)
        {
            return 1 - Mathf.Exp(-dt / tau);
        }

        public void Toggle()
        {
            if (phase == 0)
                Enter();
            else if (phase == 1)
                Leave();
        }

        void Enter()
        {
            cam = Camera.main;
            cc = ToolsModifierControl.cameraController;
            if (cam == null || cc == null || !Singleton<LoadingManager>.instance.m_loadingComplete)
                return;
            if (!cc.enabled)
            {
                CloseOther();
                if (!cc.enabled)
                {
                    Core.Log("another camera is in use");
                    return;
                }
            }
            var target = cc.GetTarget();
            home = cam.transform.position;
            homeRot = cam.transform.rotation;
            homeFov = cam.fieldOfView;
            homeNear = cam.nearClipPlane;
            homeShadow = QualitySettings.shadowDistance;
            homeHeight = Singleton<RenderManager>.instance.CameraHeight;
            homeTool = ToolsModifierControl.toolController.CurrentTool;
            homeInfo = Singleton<InfoManager>.instance.NextMode;
            homeSub = Singleton<InfoManager>.instance.NextSubMode;
            ToolsModifierControl.SetTool<CameraTool>();
            if (homeInfo != InfoManager.InfoMode.None)
                Singleton<InfoManager>.instance.SetCurrentMode(InfoManager.InfoMode.None, InfoManager.SubInfoMode.Default);
            cc.enabled = false;
            Interface(false);
            quiet.Clear();
            foreach (var c in cam.GetComponents<MonoBehaviour>())
            {
                var n = c != null && c.enabled ? c.GetType().Name : "";
                if (n == "SMAA" || n == "TiltShiftEffect" || n == "DepthOfField" || n == "FilmGrainEffect")
                {
                    c.enabled = false;
                    quiet.Add(c);
                }
            }
            pos = home;
            vel = Vector3.zero;
            var e = homeRot.eulerAngles;
            yaw = yawT = e.y;
            pitch = pitchT = e.x > 180 ? e.x - 360 : e.x;
            yawV = pitchV = mmV = 0;
            mm = Mm(homeFov);
            mmT = Core.S.lens;
            shot = Shot.Free;
            director = false;
            black = blackTo = 0;
            atBlack = null;
            phase = 1;
            idle = 0;
            lastMouse = Input.mousePosition;
            if (target.Type == InstanceType.Vehicle || target.Type == InstanceType.Citizen || target.Type == InstanceType.CitizenInstance)
                Ride(target, Shot.Chase);
            Say(
                T(
                    "WASD move   QE up/down   Shift faster   right drag look   wheel zoom\nclick a vehicle or person to follow   V camera   R random   G director   B bars   Esc exit",
                    "WASD 移动   QE 升降   Shift 加速   右键拖动 转向   滚轮 焦距\n点一下车或人 跟拍   V 换机位   R 随机   G 自动导演   B 宽银幕   Esc 退出"
                ),
                7
            );
        }

        void Leave()
        {
            if (phase != 1)
                return;
            director = false;
            hint = 0;
            phase = 2;
            outT = 0;
            outPos = cam.transform.position;
            outRot = cam.transform.rotation;
            outFov = cam.fieldOfView;
            bool under = outPos.y < Ground(outPos) - 1;
            Land();
            if (under || (outPos - home).sqrMagnitude > 250f * 250f)
                Cut(() =>
                {
                    outPos = home;
                    outRot = homeRot;
                    outFov = homeFov;
                    outT = 1;
                }); // too far to fly back
            shot = Shot.Free;
        }

        void Land()
        {
            var tm = Singleton<TerrainManager>.instance;
            var at = cam.transform.position;
            var e = cam.transform.eulerAngles;
            float tilt = e.x > 180 ? e.x - 360 : e.x,
                size;
            if (shot != Shot.Free)
            {
                at = fp;
                size = Mathf.Clamp(60 + half * 6, 80, 200);
            }
            else
            {
                float up = Mathf.Max(5, at.y - Ground(at)),
                    far = tilt > 4 ? Mathf.Min(up / Mathf.Sin(tilt * Mathf.Deg2Rad), 900) : Mathf.Min(up * 4, 300);
                var flat = cam.transform.forward;
                at += flat * far;
                size = Mathf.Clamp(far, 60, 1500);
            }
            Singleton<GameAreaManager>.instance.ClampPoint(ref at);
            float h = tm.SampleRawHeightSmoothWithWater(at, true, 2);
            tilt = Mathf.Clamp(tilt, 30, 85);
            cc.ClearTarget();
            cc.m_targetSize = cc.m_currentSize = size;
            cc.m_targetHeight = cc.m_currentHeight = h;
            cc.m_targetPosition = cc.m_currentPosition = new Vector3(at.x, h + size * .05f + cc.m_minDistance / 4, at.z);
            cc.m_targetAngle = new Vector2(Mathf.DeltaAngle(0, e.y), tilt);
            float seen = cc.m_freeCamera ? tilt : 90 - (90 - tilt) * (cc.m_maxTiltDistance * .5f / (cc.m_maxTiltDistance * .5f + size));
            cc.m_currentAngle = new Vector2(cc.m_targetAngle.x, seen);
            float back = size * Mathf.Max(0, 1 - h / cc.m_maxDistance) / Mathf.Tan(homeFov * Mathf.Deg2Rad);
            homeRot = Quaternion.Euler(seen, e.y, 0);
            home = cc.m_currentPosition - homeRot * Vector3.forward * back;
            home.y += CameraController.CalculateCameraHeightOffset(home, back);
            homeHeight = Mathf.Max(20, home.y - h);
        }

        void Restore()
        {
            phase = 0;
            mix = black = blackTo = 0;
            atBlack = null;
            Rig.Cine = 0;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            try
            {
                foreach (var c in quiet)
                    if (c != null)
                        c.enabled = true;
                quiet.Clear();
                if (cam != null)
                {
                    cam.fieldOfView = homeFov;
                    cam.nearClipPlane = homeNear;
                    cam.transform.position = home;
                    cam.transform.rotation = homeRot;
                }
                QualitySettings.shadowDistance = homeShadow;
                Singleton<RenderManager>.instance.CameraHeight = homeHeight;
                Interface(true);
                if (cc != null)
                    cc.enabled = true;
                if (homeTool != null)
                {
                    ToolsModifierControl.toolController.CurrentTool = homeTool;
                    if (homeInfo != InfoManager.InfoMode.None)
                        Singleton<InfoManager>.instance.SetCurrentMode(homeInfo, homeSub);
                }
            }
            catch (Exception e)
            {
                Core.Log("leaving cinema mode: " + e);
                Interface(true);
                if (cc != null)
                    cc.enabled = true;
            }
        }

        static void Interface(bool show)
        {
            UIView.Show(show);
            Singleton<NotificationManager>.instance.NotificationsVisible = show;
            Singleton<GameAreaManager>.instance.BordersVisible = show;
            Singleton<DistrictManager>.instance.NamesVisible = show;
            Singleton<PropManager>.instance.MarkersVisible = show;
            Singleton<GuideManager>.instance.TutorialDisabled = !show;
            Singleton<DisasterManager>.instance.MarkersVisible = show;
            Singleton<NetManager>.instance.RoadNamesVisible = show;
            if (Camera.main != null)
                Camera.main.rect = show ? CameraController.kFullScreenWithoutMenuBarRect : CameraController.kFullScreenRect;
        }

        static void CloseOther() // let First Person Camera close first
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "FPSCamera")
                {
                    try
                    {
                        var t = a.GetType("FPSCamera.Cam.Controller.FPSCamController");
                        var o = t.GetProperty("Instance").GetValue(null, null);
                        if (o != null)
                        {
                            t.GetMethod("OnEsc").Invoke(o, null);
                            t.GetMethod("AfterTransition", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(o, null);
                        }
                    }
                    catch (Exception e)
                    {
                        Core.Log("first person camera: " + e.Message);
                    }
                }
        }

        float turned,
            lastCut,
            underFor;

        void Cut(Action a)
        {
            atBlack = a;
            blackTo = 1;
            lastCut = Time.unscaledTime;
        }

        bool MayCut(float gap)
        {
            return atBlack == null && Time.unscaledTime - lastCut > gap;
        }

        void Say(string s, float sec)
        {
            hintText = s;
            hint = sec;
        }

        static float Mm(float fov)
        {
            return 12 / Mathf.Tan(fov * Mathf.Deg2Rad / 2);
        }

        static float Fov(float f)
        {
            return 2 * Mathf.Atan(12 / f) * Mathf.Rad2Deg;
        }

        static Vehicle[] V
        {
            get { return Singleton<VehicleManager>.instance.m_vehicles.m_buffer; }
        }

        bool Where(out Vector3 p, out Quaternion r)
        {
            p = Vector3.zero;
            r = Quaternion.identity;
            if (who.Type == InstanceType.Vehicle)
            {
                ushort id = who.Vehicle;
                if ((V[id].m_flags & Vehicle.Flags.Spawned) == 0)
                    return false;
                ushort lead = (V[id].m_flags & Vehicle.Flags.Reversed) != 0 ? V[id].GetLastVehicle(id) : V[id].GetFirstVehicle(id);
                if (lead != 0 && lead != id)
                {
                    who.Vehicle = id = lead;
                    Size();
                }
                V[id].GetSmoothPosition(id, out p, out r);
                bool rev = (V[id].m_flags & Vehicle.Flags.Reversed) != 0;
                // the game turns inverted cars around the world axis, which mirrors roll and pitch. Undo that.
                if ((V[id].m_flags & Vehicle.Flags.Inverted) != 0)
                    r = Quaternion.AngleAxis(180, Vector3.up) * r;
                if (rev)
                    r *= Quaternion.Euler(0, 180, 0);
                ushort tail = rev ? V[id].GetFirstVehicle(id) : V[id].GetLastVehicle(id);
                var mid = Vector3.up * tall * .5f;
                nose = p + mid + r * Vector3.forward * half;
                if (tail == id || tail == 0)
                    end = p + mid - r * Vector3.forward * half;
                else
                    end = V[tail].GetSmoothPosition(tail) + mid + (V[tail].GetSmoothPosition(tail) - p).normalized * half;
                return true;
            }
            var cm = Singleton<CitizenManager>.instance;
            ushort ci = who.Type == InstanceType.Citizen ? cm.m_citizens.m_buffer[who.Citizen].m_instance : who.CitizenInstance;
            uint c = who.Type == InstanceType.Citizen ? who.Citizen : cm.m_instances.m_buffer[ci].m_citizen;
            if (c != 0 && cm.m_citizens.m_buffer[c].m_vehicle != 0)
            {
                who = new InstanceID { Vehicle = cm.m_citizens.m_buffer[c].m_vehicle };
                fresh = true;
                Size();
                return Where(out p, out r);
            }
            if (ci == 0 || (cm.m_instances.m_buffer[ci].m_flags & CitizenInstance.Flags.Character) == 0)
                return false;
            cm.m_instances.m_buffer[ci].GetSmoothPosition(ci, out p, out r);
            nose = p + Vector3.up * 1.5f;
            end = p + Vector3.up * .3f;
            return true;
        }

        // roll of the train
        float Lean(Quaternion q)
        {
            if (who.Type != InstanceType.Vehicle || V[who.Vehicle].Info == null || !(V[who.Vehicle].Info.m_vehicleAI is TrainAI))
                return 0;
            float z = q.eulerAngles.z;
            if (z > 180)
                z -= 360;
            return Mathf.Abs(z) > 30 ? 0 : z;
        }

        void Size()
        {
            half = .4f;
            tall = 1.75f;
            if (who.Type == InstanceType.Vehicle)
            {
                var i = V[who.Vehicle].Info;
                if (i != null)
                {
                    half = Mathf.Max(1, i.m_generatedInfo.m_size.z / 2);
                    tall = Mathf.Clamp(i.m_generatedInfo.m_size.y, 1.2f, 30);
                    thick = new Vector2(i.m_generatedInfo.m_size.x, i.m_generatedInfo.m_size.y).magnitude / 2 + .1f;
                }
            }
            else
                thick = .7f;
        }

        void Ride(InstanceID id, Shot s)
        {
            who = id;
            Size();
            fresh = true;
            below = Under();
            carried = 1;
            tunnel = -1;
            SetShot(s);
        }

        void SetShot(Shot s)
        {
            shot = s;
            shotAge = 0;
            avoid = 0;
            avYaw = avTilt = avYawV = avTiltV = 0;
            seek = -1;
            lookYaw = lookPitch = lookYawT = lookPitchT = 0;
            tripod = Vector3.zero;
            mmT = mm =
                s == Shot.Cab ? 26
                : s == Shot.Chase ? 35
                : s == Shot.Side ? 42
                : s == Shot.Road ? 50
                : Core.S.lens;
            mmV = 0;
        }

        void Stay()
        {
            var e = cam.transform.eulerAngles;
            pos = cam.transform.position;
            vel = fv * .5f;
            lean = Mathf.DeltaAngle(0, e.z);
            leanV = 0;
            yaw = yawT = e.y;
            pitch = pitchT = e.x > 180 ? e.x - 360 : e.x;
            yawV = pitchV = 0;
            shot = Shot.Free;
            mmT = mm;
        }

        // anything between camera and subject?
        static float Blocked(Vector3 a, Vector3 b)
        {
            Vector3 h;
            uint t;
            ushort i;
            var d = b - a;
            float l = d.magnitude;
            if (l < 1)
                return 0;
            d /= l;
            var s = new ColossalFramework.Math.Segment3(a, b + d * 2.5f);
            float c = 0;
            if (
                Singleton<BuildingManager>.instance.RayCast(
                    s,
                    ItemClass.Service.None,
                    ItemClass.SubService.None,
                    ItemClass.Layer.Default,
                    Building.Flags.None,
                    out h,
                    out i
                )
            )
                c += 2;
            if (
                Singleton<TreeManager>.instance.RayCast(
                    s,
                    ItemClass.Service.None,
                    ItemClass.SubService.None,
                    ItemClass.Layer.None,
                    TreeInstance.Flags.None,
                    out h,
                    out t
                )
            )
                c += 1;
            if (Ground(b) > b.y - .3f || Singleton<TerrainManager>.instance.RayCast(new ColossalFramework.Math.Segment3(a, b), out h))
                c += 2;
            return c;
        }

        static readonly float[] AvTilt = { 0, 8, 18, 32, 50 };

        void Arm(bool side, Vector3 at, float dir, float yawOff, float tiltOff, out Vector3 centre, out Vector3 eye)
        {
            var fw = Quaternion.Euler(0, dir, 0) * Vector3.forward;
            float back = (side ? 6 + Mathf.Max(half * 1.5f, tall * 2.4f) : Mathf.Min(half * 1.15f, 14) + 5.5f) + tiltOff * .12f,
                up = side ? Mathf.Max(1.5f, tall * .55f) : tall * .8f,
                tilt = Mathf.Clamp((side ? 3 : 9) + lookPitch + tiltOff, -8, 78);
            centre = at + Vector3.up * up + fw * (side ? half * .15f : 1.5f);
            eye = centre - Quaternion.Euler(tilt, dir + lookYaw + (side ? -68 : 0) + yawOff, 0) * Vector3.forward * back;
        }

        void Seek(bool side) // look 1.5 s ahead for a free view
        {
            float best = 1e9f;
            int pick = avoid;
            int n = side ? 10 : 5;
            for (int i = 0; i < n; i++)
            {
                float cost = AvTilt[i % 5] * .022f + (i == avoid ? 0 : .35f) + (i / 5 != avoid / 5 ? .9f : 0);
                for (int k = 0; k < 4 && cost < best; k++)
                {
                    float t = k * .55f;
                    Vector3 c,
                        e;
                    Arm(side, fp + fv * (t * pace), dir + dirV * t * .6f, i >= 5 ? 136 : 0, AvTilt[i % 5], out c, out e);
                    cost += Blocked(c, e) * (k == 0 ? .7f : 1);
                }
                if (cost < best)
                {
                    best = cost;
                    pick = i;
                }
            }
            if (seek >= 0 && pick != avoid && Time.unscaledTime - turned < (pick / 5 != avoid / 5 ? 5 : 1.5f))
            {
                seek = .3f;
                return;
            }
            if (pick != avoid)
                turned = Time.unscaledTime;
            if (seek < 0)
            {
                avYaw = pick >= 5 ? 136 : 0;
                avTilt = AvTilt[pick % 5];
            }
            avoid = pick;
            seek = .3f;
        }

        bool Under()
        {
            Vector3 p;
            Quaternion r;
            if (who.Type == InstanceType.Vehicle)
            {
                if ((V[who.Vehicle].m_flags & Vehicle.Flags.Underground) != 0)
                    return true;
                p = V[who.Vehicle].GetSmoothPosition(who.Vehicle);
            }
            else if (!Where(out p, out r))
                return false;
            return p.y + tall < Singleton<TerrainManager>.instance.SampleDetailHeightSmooth(p) - (below ? 0 : 1);
        }

        // Tunnel View, if installed
        delegate bool InsideFn(Vector3 target, Quaternion view, float want, out Vector3 pos, out Quaternion rot);
        delegate bool HoldFn(Vector3 from, Vector3 to, out Vector3 kept);
        static InsideFn inside;
        static HoldFn hold;
        static FieldInfo built;
        static float asked = -9;

        static bool Tunnels()
        {
            if (built != null && (bool)built.GetValue(null))
                return true;
            if (Time.unscaledTime - asked < 1)
                return false;
            asked = Time.unscaledTime;
            built = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                try
                {
                    var t = a.GetType("TunnelView.Core", false);
                    if (t == null)
                        continue;
                    var f = t.GetField("Built");
                    var m = t.GetMethod("Inside");
                    var h = t.GetMethod("Hold");
                    if (f == null || m == null || h == null || !(bool)f.GetValue(null))
                        continue;
                    inside = (InsideFn)Delegate.CreateDelegate(typeof(InsideFn), m);
                    hold = (HoldFn)Delegate.CreateDelegate(typeof(HoldFn), h);
                    built = f;
                    return true;
                }
                catch { }
            return false;
        }

        float tunnel = -1,
            tunnelV,
            carried = 1;
        Vector3 carryPos;
        Quaternion carryRot;

        static float OnTrack(Vector3 p)
        {
            Vector3 h;
            ushort n,
                g;
            var nm = Singleton<NetManager>.instance;
            if (
                !nm.RayCast(
                    null,
                    new ColossalFramework.Math.Segment3(p + Vector3.up * 2, p - Vector3.up * 14),
                    0,
                    false,
                    ItemClass.Service.None,
                    ItemClass.Service.None,
                    ItemClass.SubService.None,
                    ItemClass.SubService.None,
                    ItemClass.Layer.Default,
                    ItemClass.Layer.None,
                    NetNode.Flags.None,
                    NetSegment.Flags.None,
                    out h,
                    out n,
                    out g
                )
            )
                return 0;
            var i =
                g != 0 ? nm.m_segments.m_buffer[g].Info
                : n != 0 ? nm.m_nodes.m_buffer[n].Info
                : null;
            return i == null ? 0
                : i.m_class.m_service == ItemClass.Service.Road ? .3f
                : 1.5f;
        }

        bool Random_()
        {
            var kinds = new Dictionary<int, List<ushort>>();
            var b = V;
            for (int i = 1; i < b.Length; i++)
            {
                var f = b[i].m_flags;
                if (
                    (f & Vehicle.Flags.Spawned) == 0
                    || b[i].m_leadingVehicle != 0
                    || (
                        f
                        & (
                            (Tunnels() ? 0 : Vehicle.Flags.Underground)
                            | Vehicle.Flags.WaitingPath
                            | Vehicle.Flags.Stopped
                            | Vehicle.Flags.WaitingSpace
                        )
                    ) != 0
                    || b[i].Info == null
                )
                    continue;
                var t = b[i].Info.m_vehicleType;
                if (
                    (
                        t
                        & (
                            VehicleInfo.VehicleType.Car
                            | VehicleInfo.VehicleType.Metro
                            | VehicleInfo.VehicleType.Train
                            | VehicleInfo.VehicleType.Ship
                            | VehicleInfo.VehicleType.Tram
                            | VehicleInfo.VehicleType.Ferry
                            | VehicleInfo.VehicleType.Monorail
                            | VehicleInfo.VehicleType.Trolleybus
                            | VehicleInfo.VehicleType.Blimp
                            | VehicleInfo.VehicleType.Helicopter
                        )
                    ) == 0
                    || b[i].GetLastFrameVelocity().sqrMagnitude < 4
                    || (only != 0 && (int)t != only)
                )
                    continue;
                int k = (int)t;
                if (t == VehicleInfo.VehicleType.Car && b[i].Info.m_vehicleAI is BusAI)
                    k = -1;
                List<ushort> l;
                if (!kinds.TryGetValue(k, out l))
                    kinds[k] = l = new List<ushort>();
                l.Add((ushort)i);
            }
            if (kinds.Count == 0)
                return false;
            var ks = new List<int>();
            foreach (var k in kinds.Keys)
            {
                ks.Add(k);
                if (k == 2048 || k == 4 || k == 2)
                    ks.Add(k);
            }
            var pick = kinds[ks[rnd.Next(ks.Count)]];
            ushort v = pick[rnd.Next(pick.Count)];
            int w = rnd.Next(10);
            var s = director
                ? (
                    w < 3 ? Shot.Road
                    : w < 6 ? Shot.Chase
                    : w < 8 ? Shot.Side
                    : Shot.Cab
                )
                : Shot.Chase;
            Cut(() => Ride(new InstanceID { Vehicle = v }, s));
            return true;
        }

        void Pick(Vector3 m)
        {
            float best = 70 * Screen.height / 1080f;
            var id = InstanceID.Empty;
            Vector3 p;
            Quaternion r;
            var c = cam.transform.position;
            var b = V;
            bool down = c.y < Ground(c) - 1;
            for (int i = 1; i < b.Length; i++)
                if (
                    (b[i].m_flags & (Vehicle.Flags.Spawned | Vehicle.Flags.Underground))
                    == (down ? Vehicle.Flags.Spawned | Vehicle.Flags.Underground : Vehicle.Flags.Spawned)
                )
                {
                    var q = b[i].GetLastFramePosition();
                    if ((q - c).sqrMagnitude > 1.5e6f)
                        continue;
                    b[i].GetSmoothPosition((ushort)i, out p, out r);
                    var s = cam.WorldToScreenPoint(p + Vector3.up);
                    if (s.z <= 0)
                        continue;
                    s.z = 0;
                    float d = (s - m).magnitude;
                    if (d < best)
                    {
                        best = d;
                        id = new InstanceID { Vehicle = (ushort)i };
                    }
                }
            var n = Singleton<CitizenManager>.instance.m_instances.m_buffer;
            for (int i = 1; i < n.Length; i++)
                if ((n[i].m_flags & CitizenInstance.Flags.Character) != 0)
                {
                    var q = n[i].GetLastFramePosition();
                    if ((q - c).sqrMagnitude > 4e4f)
                        continue;
                    var s = cam.WorldToScreenPoint(q + Vector3.up);
                    if (s.z <= 0)
                        continue;
                    s.z = 0;
                    float d = (s - m).magnitude + 8;
                    if (d < best)
                    {
                        best = d;
                        id = new InstanceID { CitizenInstance = (ushort)i };
                    }
                }
            if (!id.IsEmpty)
            {
                director = false;
                Cut(() => Ride(id, Shot.Chase));
                Say(T("V: next camera", "V 换机位"), 3);
            }
        }

        void Keys(float dt)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                Leave();
                return;
            }
            bool turn = Input.GetMouseButton(1) || Input.GetMouseButton(2);
            float k = Mathf.Clamp(cam.fieldOfView / 45, .1f, 1.4f);
            Cursor.lockState = turn ? CursorLockMode.Locked : CursorLockMode.None;
            idle = turn || Input.mousePosition != lastMouse ? 0 : idle + dt;
            lastMouse = Input.mousePosition;
            Cursor.visible = !turn && idle < 2;
            float dx = turn ? Input.GetAxis("Mouse X") * 2.2f * k : 0,
                dy = turn ? -Input.GetAxis("Mouse Y") * 2.2f * k : 0;
            float a = 40 * dt * k;
            if (Input.GetKey(KeyCode.LeftArrow))
                dx -= a;
            if (Input.GetKey(KeyCode.RightArrow))
                dx += a;
            if (Input.GetKey(KeyCode.UpArrow))
                dy -= a;
            if (Input.GetKey(KeyCode.DownArrow))
                dy += a;
            if (shot == Shot.Free)
            {
                yawT += dx;
                pitchT = Mathf.Clamp(pitchT + dy, -85, 88);
            }
            else
            {
                lookYawT += dx;
                lookPitchT = Mathf.Clamp(lookPitchT + dy, -50, 60);
            }
            float w = Input.GetAxis("Mouse ScrollWheel");
            if (w != 0)
            {
                mmT = Mathf.Clamp(mmT * Mathf.Pow(2, Mathf.Clamp(w, -.5f, .5f)), 14, 300);
                if (shot == Shot.Free)
                    Core.S.lens = Mathf.Clamp(mmT, 18, 85);
                Say(Mathf.RoundToInt(mmT) + " mm", 1.2f);
            }
            if (Input.GetMouseButtonDown(0))
                Pick(Input.mousePosition);
            if (Input.GetKeyDown(KeyCode.V) && shot != Shot.Free)
            {
                var s = shot == Shot.Road ? Shot.Cab : shot + 1;
                director = false;
                Cut(() => SetShot(s));
                Say(Names[(int)s], 1.5f);
            }
            if (Input.GetKeyDown(KeyCode.R))
            {
                director = false;
                if (!Random_())
                    Say(T("No vehicle found", "没有找到在路上的车"), 2);
            }
            if (Input.GetKeyDown(KeyCode.G))
            {
                director = !director;
                Say(director ? T("Director", "自动导演") : T("Director off", "自动导演 关"), 1.5f);
                if (director)
                    Random_();
            }
            if (Input.GetKeyDown(KeyCode.F) && shot != Shot.Free)
            {
                director = false;
                Stay();
                Say(Names[0], 1.5f);
            }
            if (Input.GetKeyDown(KeyCode.B))
            {
                Core.S.bars = !Core.S.bars;
                Core.Keep();
            }
            if (
                shot != Shot.Free
                && (
                    Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.D)
                )
            )
            {
                director = false;
                Stay();
                Say(Names[0], 1.5f);
            }
        }

        static float Ground(Vector3 p)
        {
            var t = Singleton<TerrainManager>.instance;
            return Mathf.Max(t.SampleDetailHeightSmooth(p), t.SampleRawHeightSmoothWithWater(p, true, 0) - 2);
        }

        public void Do(int what)
        {
            if (what == 1 && phase == 0)
                Enter();
            else if (what == 2)
                Leave();
            else if (phase == 1)
            {
                if (what == 3)
                    Random_();
                else if (what >= 100)
                {
                    only = 1 << (what - 100);
                    Random_();
                    only = 0;
                }
                else if (what == 21)
                    Pick(new Vector3(Screen.width, Screen.height) / 2);
                else if (what == 20)
                    trace = new List<string>();
                else if (what >= 10 && what < 15 && shot != Shot.Free)
                    Cut(() => SetShot((Shot)(what - 10)));
                else if (what == 4)
                {
                    director = true;
                    Random_();
                }
            }
        }

        public bool Board(InstanceID id)
        {
            if (id.Type != InstanceType.Vehicle && id.Type != InstanceType.Citizen && id.Type != InstanceType.CitizenInstance)
                return false;
            var kept = who;
            who = id;
            Vector3 p;
            Quaternion r;
            bool there;
            Size();
            try
            {
                there = Where(out p, out r);
            }
            catch
            {
                there = false;
            }
            id = who;
            if (!there)
            {
                who = kept;
                return false;
            }
            if (phase == 0)
                Enter();
            if (phase != 1)
                return false;
            director = false;
            Ride(id, Shot.Cab);
            black = 1;
            blackTo = 0;
            atBlack = null;
            Say(T("V camera   right drag look   wheel zoom   Esc exit", "V 换机位   右键拖动 转向   滚轮 焦距   Esc 退出"), 4);
            return true;
        }

        public bool Esc()
        {
            if (phase == 0)
                return false;
            Leave();
            return true;
        }

        void Update()
        {
            if (
                (Input.GetKeyDown(KeyCode.C))
                && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            )
                Toggle();
            if (button == null && Time.frameCount % 120 == 0)
                MakeButton();
        }

        int done = -1;

        void LateUpdate()
        {
            Frame();
        }

        public void Frame() // before culling
        {
            if (phase == 0 || done == Time.frameCount)
                return;
            done = Time.frameCount;
            if (cam == null || cc == null)
            {
                Restore();
                return;
            }
            float raw = Time.unscaledDeltaTime,
                dt = Mathf.Min(raw, .05f);
            try
            {
                if (phase == 1 && !UIView.HasModalInput())
                    Keys(dt);
                if (phase == 0)
                    return;
                black = Mathf.MoveTowards(black, blackTo, dt / .16f);
                if (black >= 1 && atBlack != null)
                {
                    var a = atBlack;
                    atBlack = null;
                    a();
                    blackTo = 0;
                }
                mix = Mathf.MoveTowards(mix, phase == 2 ? 0 : 1, dt / .5f);
                shotAge += dt;
                if (director && shotAge > 13 && MayCut(6) && shot != Shot.Free)
                    Random_();
                Vector3 p;
                Quaternion r;
                float focus = 0;
                var keep = Vector4.zero;
                if (phase == 2)
                {
                    outT = Mathf.Min(1, outT + dt / .7f);
                    float e = outT * outT * (3 - 2 * outT);
                    p = Vector3.Lerp(outPos, home, e);
                    r = Quaternion.Slerp(outRot, homeRot, e);
                    cam.fieldOfView = Mathf.Lerp(outFov, homeFov, e);
                    cam.transform.position = p;
                    cam.transform.rotation = r;
                    Send(0, keep);
                    if (outT >= 1 && mix <= 0 && black <= 0 && atBlack == null)
                        Restore();
                    return;
                }
                mm = Mathf.Exp(Mathf.SmoothDamp(Mathf.Log(mm), Mathf.Log(mmT), ref mmV, .22f, 100, dt));
                if (shot == Shot.Free)
                    Fly(dt, out p, out r);
                else if (!Follow(Mathf.Min(raw, .2f), dt, out p, out r, out focus, out keep))
                {
                    if (director && MayCut(4))
                        Random_();
                    Stay();
                    Fly(dt, out p, out r);
                }
                // handheld shake
                float t = Time.unscaledTime * .35f,
                    h = Core.S.hand * (shot == Shot.Road ? .5f : 1) * Mathf.Min(1, 35 / mm);
                r *= Quaternion.Euler(
                    (Mathf.PerlinNoise(t, 3.1f) - .5f) * .55f * h,
                    (Mathf.PerlinNoise(7.7f, t * .9f) - .5f) * .6f * h,
                    (Mathf.PerlinNoise(t * .7f, 11.3f) - .5f) * .35f * h
                );
                p = CameraController.ClampCameraPosition(p);
                cam.transform.position = p;
                cam.transform.rotation = r;
                cam.fieldOfView = Fov(mm);
                float above = Mathf.Max(1, p.y - Ground(p));
                cam.nearClipPlane = shot == Shot.Free ? Mathf.Clamp(above * .05f, .6f, 5) : .4f;
                QualitySettings.shadowDistance =
                    Core.S.shade <= 0
                        ? homeShadow
                        : Core.S.shade
                            * Mathf.Min(
                                homeShadow > 100 ? Mathf.Max(homeShadow, 1600) : homeShadow,
                                Mathf.Lerp(700, 4000, Mathf.Clamp01(above / 600))
                            );
                Singleton<RenderManager>.instance.CameraHeight = Mathf.Max(above, 20);
                Send(focus, keep);
            }
            catch (Exception e)
            {
                Core.Log("cinema mode stopped: " + e);
                Restore();
            }
        }

        void Send(float focus, Vector4 keep)
        {
            Rig.Cine = Mathf.Max(mix, .0001f);
            Rig.Focus = focus;
            Rig.Keep = keep;
            Rig.Black = black;
        }

        void Fly(float dt, out Vector3 p, out Quaternion r)
        {
            yaw = Mathf.SmoothDamp(yaw, yawT, ref yawV, .16f, 1e4f, dt);
            pitch = Mathf.SmoothDamp(pitch, pitchT, ref pitchV, .16f, 1e4f, dt);
            lean = Mathf.SmoothDamp(lean, 0, ref leanV, .5f, 1e4f, dt);
            r = Quaternion.Euler(pitch, yaw, lean);
            var w = new Vector3(
                (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0),
                (Input.GetKey(KeyCode.E) ? 1 : 0) - (Input.GetKey(KeyCode.Q) ? 1 : 0),
                (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0)
            );
            if (w.sqrMagnitude > 1)
                w.Normalize();
            float g = Ground(pos),
                speed =
                    9
                    * Mathf.Clamp((pos.y - g) / 18, .45f, 14)
                    * (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 4 : 1);
            var flat = Quaternion.Euler(Mathf.Clamp(pitch, -60, 35), yaw, 0);
            var want = (flat * new Vector3(w.x, 0, w.z) + Vector3.up * w.y * .7f) * speed;
            vel = Vector3.Lerp(vel, want, Ease(dt, w.sqrMagnitude > 0 ? .45f : .35f));
            var was = pos;
            pos += vel * dt;
            float floor = Ground(pos) + 1.5f;
            Vector3 kept;
            if (pos.y < floor && Tunnels() && hold(was, pos, out kept))
                pos = kept;
            else if (pos.y < floor)
            {
                pos.y = Mathf.Lerp(pos.y, floor, Ease(dt, .12f));
                if (vel.y < 0)
                    vel.y = 0;
            }
            p = pos;
        }

        bool Follow(float raw, float dt, out Vector3 p, out Quaternion r, out float focus, out Vector4 keep)
        {
            Vector3 x;
            Quaternion q;
            p = pos;
            r = cam.transform.rotation;
            focus = 0;
            keep = Vector4.zero;
            if (!Where(out x, out q))
                return false;
            bool paused =
                Singleton<SimulationManager>.instance.SimulationPaused || Singleton<SimulationManager>.instance.ForcedSimulationPaused;
            float step = Singleton<SimulationManager>.instance.m_simulationTimeDelta;
            if (step > 0)
                pace = Mathf.Lerp(pace, Mathf.Clamp(step / Mathf.Max(raw, .001f), .2f, 10), .05f); // sim speed vs real time
            var e = q.eulerAngles;
            float qs = e.x > 180 ? e.x - 360 : e.x;
            if (fresh || (x - fp).sqrMagnitude > 900)
            {
                fp = x;
                fv = who.Type == InstanceType.Vehicle ? V[who.Vehicle].GetSmoothVelocity(who.Vehicle) : Vector3.zero;
                dir = e.y;
                slope = qs;
                dirV = slopeV = bank = leanV = 0;
                lean = Lean(q);
                tripod = Vector3.zero;
                fresh = false;
            }
            // vehicles move in jerks, follow a smoothed path
            if (!paused)
            {
                if (step > 0)
                {
                    float b = Mathf.Exp(-5.5f * step / pace);
                    fp += fv * step;
                    var res = x - fp;
                    fp += res * (1 - b * b);
                    fv += res * ((1 - b) * (1 - b) / step);
                }
            }
            else
            {
                fp = Vector3.Lerp(fp, x, Ease(dt, .3f));
                fv = Vector3.Lerp(fv, Vector3.zero, Ease(dt, .3f));
            }
            float sp = new Vector2(fv.x, fv.z).magnitude,
                path = Mathf.Atan2(fv.x, fv.z) * Mathf.Rad2Deg,
                w = Mathf.Clamp01((sp - 1.5f) / 3);
            if (paused || Mathf.Abs(Mathf.DeltaAngle(path, e.y)) > 60)
                w = 0;
            float aim = e.y + Mathf.DeltaAngle(e.y, path) * w;
            float soft =
                shot == Shot.Cab ? .22f
                : shot == Shot.Chase ? .55f
                : .4f;
            dir = Mathf.SmoothDampAngle(dir, aim, ref dirV, soft, 1e4f, dt);
            slope = Mathf.SmoothDamp(slope, Mathf.Clamp(qs, -25, 25), ref slopeV, .45f, 1e4f, dt);
            lookYaw = Mathf.Lerp(lookYaw, lookYawT, Ease(dt, .14f));
            lookPitch = Mathf.Lerp(lookPitch, lookPitchT, Ease(dt, .14f));
            bank = Mathf.Lerp(bank, Mathf.Clamp(-dirV * sp * .004f, -1.6f, 1.6f), Ease(dt, .5f));
            // lean with the train
            lean = Mathf.SmoothDamp(lean, Lean(q), ref leanV, .15f, 1e4f, dt);
            bank *= 1 - Mathf.Clamp01(Mathf.Abs(lean));
            var tip = Quaternion.AngleAxis(lean, Quaternion.Euler(slope, dir, 0) * Vector3.forward);
            underFor = Under() != below ? underFor + dt : 0;
            if (underFor > .1f)
            {
                underFor = 0;
                below = !below;
                tunnel = -1;
                tripod = Vector3.zero;
                if (shot != Shot.Cab)
                {
                    carried = 0;
                    carryPos = cam.transform.position - fp;
                    carryRot = cam.transform.rotation;
                }
            }
            var f = Quaternion.Euler(0, dir, 0);
            Vector3 fw = f * Vector3.forward,
                rt = f * Vector3.right,
                body = fp + Vector3.up * tall * .5f;
            Vector3 tp;
            Quaternion tr;
            if (
                below
                && shot != Shot.Cab
                && Tunnels()
                && inside(fp, Quaternion.Euler(9 + lookPitch, dir + lookYaw, 0), Mathf.Min(half * 1.15f, 14) + 8, out tp, out tr)
            )
            { // in a tunnel
                var eye = fp + Vector3.up * 2.2f;
                float room = (tp - eye).magnitude;
                if (tunnel < 0)
                {
                    tunnel = room;
                    tunnelV = 0;
                }
                tunnel = Mathf.Min(room, Mathf.SmoothDamp(tunnel, room, ref tunnelV, .5f, 60, dt));
                p = eye - tr * Vector3.forward * tunnel;
                r = tr * Quaternion.Euler(0, 0, bank + lean);
                focus = Mathf.Max(3, (body - p).magnitude);
                keep = new Vector4(nose.x, nose.y, nose.z, thick);
                Rig.Tail = end;
            }
            else if (shot == Shot.Cab || below)
            { // cab
                float eye = who.Type == InstanceType.Vehicle ? Mathf.Clamp(tall * .72f, 1.15f, 3.2f) : 1.6f;
                p = fp + Quaternion.Euler(slope, dir, lean) * new Vector3(0, eye, half + (who.Type == InstanceType.Vehicle ? .35f : .15f));
                r = Quaternion.Euler(slope + lookPitch + 1, dir + Mathf.Clamp(dirV * .3f, -14, 14) + lookYaw, bank);
                r = tip * r;
                keep = new Vector4(body.x, body.y, body.z, 0);
            }
            else if (shot == Shot.Road)
            { // roadside
                float d = (tripod - fp).magnitude;
                if (tripod == Vector3.zero || (d > 70 && Vector3.Dot(fp - tripod, fv) > 0 && MayCut(6)))
                {
                    Action set = () =>
                    {
                        float best = 1e9f;
                        for (int i = 0; i < 24 && best > .3f; i++)
                        {
                            float a = (float)rnd.NextDouble(),
                                b = (float)rnd.NextDouble(),
                                g = (float)rnd.NextDouble(),
                                far = Mathf.Clamp(sp * pace * 3.2f, 18, 60) * (.6f + .6f * a);
                            var at = fp + fw * far + rt * (rnd.Next(2) == 0 ? 1 : -1) * (6 + half * .4f + 10 * b);
                            at.y = Mathf.Max(Ground(at) + 1.7f, fp.y + (fp.y - Ground(fp) > 4 && tall < 4 ? 2.4f : .6f) + 5 * g * g);
                            float cost = (b + g) * .12f + OnTrack(at);
                            for (int k = 0; k < 5 && cost < best; k++)
                                cost += Blocked(fp + fw * far * (k * .33f) + Vector3.up * tall * .6f, at) * (k == 2 ? 1.5f : 1);
                            if (cost < best)
                            {
                                best = cost;
                                tripod = at;
                            }
                        }
                    };
                    if (tripod == Vector3.zero)
                        set();
                    else if (!paused)
                        Cut(set);
                }
                p = tripod;
                var look = body + fw * half * .3f - p;
                r = Quaternion.LookRotation(look) * Quaternion.Euler(lookPitch, lookYaw, 0);
                mmT = Mathf.Clamp(look.magnitude * 1.5f, 28, 110);
                focus = look.magnitude;
                keep = new Vector4(nose.x, nose.y, nose.z, thick);
                Rig.Tail = end;
            }
            else
            {
                bool side = shot == Shot.Side;
                if (seek < 0)
                    Seek(side);
                else if (!paused && (seek -= dt) <= 0)
                {
                    seek = 0;
                    Seek(side);
                }
                avYaw = Mathf.SmoothDamp(avYaw, avoid >= 5 ? 136 : 0, ref avYawV, .9f, 90, dt);
                avTilt = Mathf.SmoothDamp(avTilt, AvTilt[avoid % 5], ref avTiltV, .6f, 60, dt);
                Vector3 centre;
                Arm(side, fp, dir, avYaw, avTilt, out centre, out p);
                p = fp + tip * (p - fp);
                centre = fp + tip * (centre - fp);
                if (p.y < Ground(p) + 1)
                    p.y = Ground(p) + 1;
                r =
                    Quaternion.LookRotation(centre + fw * (side ? sp * .12f : Mathf.Min(sp * .35f, 6)) - p, tip * Vector3.up)
                    * Quaternion.Euler(0, 0, bank);
                focus = (body - p).magnitude;
                keep = new Vector4(nose.x, nose.y, nose.z, thick);
                Rig.Tail = end;
            }
            if (trace != null)
            {
                trace.Add(
                    string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "{0:F4} {1:F3} {2:F3} {3:F3} {4:F3} {5:F3} {6:F3} {7:F3} {8:F3} {9:F3} {10:F3} {11}",
                        raw,
                        x.x,
                        x.y,
                        x.z,
                        e.y,
                        p.x,
                        p.y,
                        p.z,
                        r.eulerAngles.y,
                        r.eulerAngles.x,
                        qs,
                        (int)shot
                    )
                );
                if (trace.Count > 1500)
                {
                    System.IO.File.WriteAllLines(
                        System.IO.Path.Combine(ColossalFramework.IO.DataLocation.localApplicationData, "cinema_trace.txt"),
                        trace.ToArray()
                    );
                    trace = null;
                }
            }
            if (carried < 1)
            {
                carried = Mathf.Min(1, carried + dt / .8f);
                float k = carried * carried * (3 - 2 * carried);
                p = Vector3.Lerp(fp + carryPos, p, k);
                r = Quaternion.Slerp(carryRot, r, k);
            }
            pos = p;
            return true;
        }

        void OnGUI()
        {
            if (phase != 1 || hint <= 0)
                return;
            if (Event.current.type != EventType.Repaint)
                return;
            hint -= Time.unscaledDeltaTime;
            if (style == null)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "PingFang SC", "Hiragino Sans GB", "Helvetica" }, 20);
                style = new GUIStyle
                {
                    font = font,
                    fontSize = Mathf.RoundToInt(Screen.height / 62f),
                    alignment = TextAnchor.MiddleCenter,
                };
                var t = new Texture2D(1, 1);
                t.SetPixel(0, 0, new Color(0, 0, 0, .5f));
                t.Apply();
                t.hideFlags = HideFlags.HideAndDontSave;
                style.normal.background = t;
                style.normal.textColor = Color.white;
                int e = style.fontSize;
                style.padding = new RectOffset(e, e, e / 2, e / 2);
            }
            var z = style.CalcSize(new GUIContent(hintText));
            var was = GUI.color;
            GUI.color = new Color(1, 1, 1, Mathf.Clamp01(hint / .6f));
            GUI.Label(new Rect((Screen.width - z.x) / 2, Screen.height * (Core.S.bars ? .86f : .95f) - z.y, z.x, z.y), hintText, style);
            GUI.color = was;
        }

        UIButton button;
        bool moved;

        void MakeButton()
        {
            var v = UIView.GetAView();
            if (v == null || ToolsModifierControl.cameraController == null || !Singleton<LoadingManager>.instance.m_loadingComplete)
                return;
            button = v.AddUIComponent(typeof(UIButton)) as UIButton;
            button.name = "CinemaModeButton";
            button.size = new Vector2(44, 44);
            button.tooltip = T("Cinema mode (Ctrl+Shift+C), right drag to move", "电影模式 (Ctrl+Shift+C)，右键可拖动");
            button.normalBgSprite = "OptionBase";
            button.hoveredBgSprite = "OptionBaseHovered";
            button.pressedBgSprite = "OptionBasePressed";
            button.normalFgSprite = "InfoPanelIconFreecamera";
            button.scaleFactor = .8f;
            button.playAudioEvents = true;
            button.absolutePosition = new Vector3(
                Mathf.Clamp(Core.S.buttonX * v.fixedWidth, 0, v.GetScreenResolution().x - 44),
                Mathf.Clamp(Core.S.buttonY * v.fixedHeight, 0, v.GetScreenResolution().y - 44)
            );
            button.eventClick += (c, p) =>
            {
                if (p.buttons == UIMouseButton.Left)
                    Toggle();
            };
            button.eventMouseMove += (c, p) =>
            {
                if ((p.buttons & UIMouseButton.Right) != 0)
                {
                    var s = v.GetScreenResolution();
                    float k = s.y / Screen.height;
                    button.absolutePosition += new Vector3(p.moveDelta.x * k, -p.moveDelta.y * k);
                    moved = true;
                }
            };
            button.eventMouseUp += (c, p) =>
            {
                if (moved)
                {
                    moved = false;
                    Core.S.buttonX = button.absolutePosition.x / v.fixedWidth;
                    Core.S.buttonY = button.absolutePosition.y / v.fixedHeight;
                    Core.Keep();
                }
            };
        }
    }
}
