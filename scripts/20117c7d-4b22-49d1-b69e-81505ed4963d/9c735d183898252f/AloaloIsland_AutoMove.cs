using System;
using Newtonsoft.Json;
using System.Numerics;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;

using KodakkuAssist.Module.GameEvent;
using KodakkuAssist.Script;
using KodakkuAssist.Module.GameEvent.Struct;
using KodakkuAssist.Module.Draw;
using KodakkuAssist.Module.Draw.Manager;
using KodakkuAssist.Data;
using Dalamud.Utility.Numerics;
// using ECommons;
// using ECommons.GameFunctions;
// using ECommons.DalamudServices;
using Dalamud.Game;
// using Dalamud.Game.ClientState.Objects.Types;
// using Dalamud.Game.ClientState.Statuses;
// using IBattleCharaDalamud = Dalamud.Game.ClientState.Objects.Types.IBattleChara;
// using System.Reflection;
using Util = TsingNamespace.AloaloIslandAuto.TsingUtilities;
using static TsingNamespace.AloaloIslandAuto.ScriptExtensions_Tsing;
// using Status = Dalamud.Game.ClientState.Statuses.Status;
// using StatusList = Dalamud.Game.ClientState.Statuses.StatusList;

namespace TsingNamespace.AloaloIslandAuto
{

    [ScriptType(name: "异闻阿罗阿罗岛 · 机制走位", territorys: [1179, 1180], guid: "20117c7d-4b22-49d1-b69e-81505ed4963d", version: "0.1.0.4", author: "FA · 原作 Mao", note: noteStr)]
    public class AloaloIslandAutoScript
    {   
        const string noteStr =
        """
        猫猫窝打法，沿用可达鸭队序 MT / H1 / D1 / D2。老一默认融合法。
        新配置默认 FA Move TP，需要 /famove on。旧配置保留原移动方式。仅预览暂停移动与面向。
        海岸脱战仍躲旋风，进战跟随坦克。愤怒之海不进泡，四颗水晶爆炸后直接踩塔。六连黄圈缺点名仍避险，分摊分散需手动确认。
        海岸红色石区禁止落点，橙色为旋风前方预警，青色为落点。击退按已防位移处理。老二面向单独开启。
        """;
        [UserSetting("绘制机制范围")]
        public bool ShowAreas { get; set; } = true;
        [UserSetting("绘制落点与指路")]
        public bool ShowGuide { get; set; } = true;
        [UserSetting("仅预览（暂停自动移动和面向）")]
        public bool PreviewOnly
        {
            get => preview;
            set { if (preview == value) return; preview = value; Invalidate(); }
        }
        private volatile bool preview;
        [UserSetting("小怪自动避险与分摊")]
        public bool HandleTrash { get; set; } = true;
        [UserSetting("海岸战斗中跟随坦克（需开启小怪自动避险）")]
        public bool FollowTank { get; set; } = true;
        [UserSetting("开战接近和机制结束回位")]
        public bool KeepUptime { get; set; } = true;
        [UserSetting("指路时使用的颜色 => 类型: 立即前往")]
        public ScriptColor GuideColor_GoNow { get; set; } = new() { V4 = new(0, 1, 1, 2) };
        [UserSetting("指路时使用的颜色 => 类型: 稍后前往")]
        public ScriptColor GuideColor_GoLater { get; set; } = new() { V4 = new(1, 1, 0, 2) };
        [UserSetting("Vfx绘制时指路特效的宽度")]
        public float Guide_Width { get; set; } = 1.4f;
        [UserSetting("指路时使用的颜色深度")]
        public float GuideColorDensity { get; set; } = 2;

        [UserSetting("自动移动方式")]
        public AutoMoveBackendEnum AutoMoveBackend
        {
            get => _backend;
            set
            {
                if (_backend == value) return;
                _backend = value;
                Interlocked.Increment(ref _autoMoveGeneration);
                lock (_lock) whale=null;
            }
        }
        public enum AutoMoveBackendEnum { Off = 0, KodakkuNative = 1, PromeRotationGreenMove = 2, FAMoveTP = 3 }
        private volatile AutoMoveBackendEnum _backend = AutoMoveBackendEnum.FAMoveTP;
        private AutoMoveBackendEnum _walkingBackend;
        [UserSetting("FA Move TP 保留当前高度（关闭时使用指路点 XYZ）")]
        public bool FaMoveKeepY { get; set; } = true;
        [UserSetting("自动移动到达判定距离")]
        public float AutoMoveTolerance { get; set; } = 0.1f;
        [UserSetting("自动移动时手动操作是否取消")]
        public bool AutoMoveCancelOnManualInput { get; set; } = true;
        [UserSetting("旧指路提前量 ms（不影响实判换位）")]
        public int AutoMoveLeadMs { get; set; } = 0;
        [UserSetting("自动移动调试日志")]
        public bool AutoMoveDebugLog { get; set; } = false;
        [UserSetting("PromeRotation 移动速度倍率")]
        public float PromeRotationSpeedMultiplier { get; set; } = 1.0f;
        [UserSetting("PromeRotation 忽略Y轴")]
        public bool PromeRotationIgnoreY { get; set; } = true;
        [UserSetting("PromeRotation 移动前清空队列")]
        public bool PromeRotationClearQueueBeforeMove { get; set; } = true;
        [UserSetting("PromeRotation 移动最大读条等待ms")]
        public int PromeRotationMaxCastWaitMs { get; set; } = 2500;
        [UserSetting("PromeRotation 等待队列读条/滑步")]
        public bool PromeRotationWaitForQueuedCast { get; set; } = true;

        [UserSetting("Boss 1 第一次水晶机制指路依据")]
        public Boss1_WalkthroughEnum Boss1_Walkthrough { get; set; } = Boss1_WalkthroughEnum.RongHeFa;
        public enum Boss1_WalkthroughEnum { RongHeFa,NanBeiFa,PaiDuiFa }

        [UserSetting("Boss 2 平面魔纹战术(扫雷)强制移动面向修正（FA Move IPC）")]
        public bool Boss2_TowardsRound
        {
            get => _roundFacing;
            set
            {
                if (_roundFacing == value) return;
                Interlocked.Increment(ref _facingGeneration);
                _roundFacing = value;
            }
        }
        private volatile bool _roundFacing;
        private int _facingGeneration;
        private bool _warnedFaMove;

        [UserSetting("Boss 2 面向指示颜色深度增值")]
        public float Boss2_PizzaColorDeepen { get; set; } = 2;

        // Kod内部小队成员序号(与游戏内小队成员列表顺序无关，与指令/KTeam打开的窗口有关)与职能的对应关系。
        // 0-MT,1-H1,2-D1,3-D2
        // 小队成员序号序号从0开始
        [UserSetting("默认职能顺序")]
        public RoleMarksListEnum RoleMarks4 { get; set; }
        public enum RoleMarksListEnum { MT_H1_D1_D2 }
        public enum RoleMarkEnum { MT, H1, D1, D2 }

        // 用于存放触发器触发的时间戳
        private ConcurrentDictionary<string, long> invokeTimestamp = new ConcurrentDictionary<string, long>();
        // 自动移动调度代号，新的指路会淘汰旧的延时任务
        private int _autoMoveGeneration = 0;
        private object _greenMoveToPointSub;
        private MethodInfo _greenMoveToPointInvoke;
        private object _greenMoveClearQueueSub;
        private MethodInfo _greenMoveClearQueueInvoke;
        private object _greenMoveStopSub;
        private MethodInfo _greenMoveStopInvoke;
        private bool _warnedGreenMove;
        // 一个CancellationTokenSource 用于取消延时任务
        private CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
        private static readonly object _lock = new object();

        // Boss1水晶的计数,避免重复指路
        //private int springCrystalsCount = 0;

        // Boss1水晶安全区存储
        private List<Vector2> boss1_springCrystalsSafePoints = new List<Vector2>();

        // Boss1 鲸尾突风读条计数
        // private int boss1_flukeGaleCastingCount = 0;

        // Boss1 水化爆弹读条计数
        //private int boss1_hydrobombCastingCount = 0;

        // Boss1 标记小泡泡机制走位顺逆时针
        private bool boss1_bubbleIsClockwise = false;

        // Boss1 标记钢铁月环+大泡泡(标记的场地北侧靠近中间的两个泡泡的其中一个)
        private Vector3 boss1_twintidesBubbleType = new(0,0,0);

        // Boss1 标记是否已经到了小怪引导后的阶段
        private bool boss1_phaseAfterMob = false;


        // Boss2 boss2的ID
        private uint boss2_bossId = 0;

        // Boss2 散火法读条
        private uint boss2_InfernoTheoremCastingCount = 0;
        private bool boss2_InfernoTheoremCasted = false;

        // Boss2 扫雷机制的地雷位置
        private List<Vector3> boss2_ArcaneMinesList = new List<Vector3>();
        private Vector3 boss2_myTowardsPoint = new (200,-300,0);


        //Boss3 花式装填信息
        private List<uint> boss3_trickReloads = new List<uint>();
        private uint boss3_trickReloadsCount = 0 ;	

        //Boss3 炸弹
        private uint boss3_bombsRound = 0;
        //Boss3 炸弹到数字点距离信息
        private List<float[]> boss3_rad_distance = new List<float[]>
        {
            new float[]{-0.25f * MathF.PI,100},
            new float[]{0.25f * MathF.PI,100},
            new float[]{0.75f * MathF.PI,100},
            new float[]{-0.75f * MathF.PI,100}
        };
        //Boss3 第二次转盘相关数据
        private List<float> boss3_fireSpreadRotation = new List<float>();
        private List<uint> boss3_burningChainsPlayers = new List<uint>();
        private bool boss3_isFireBallClockwise = false;

        public void Init(ScriptAccessory accessory)
        {
            Interlocked.Increment(ref _facingGeneration);
            Interlocked.Increment(ref _autoMoveGeneration);
            _warnedFaMove = false;
            accessory.Log.Debug($"Initialize! => AloaloIslandScript");
            ResetMovement(accessory);
            dataId_entityIds.Clear();
            foreach (uint _dataId in Enum.GetValues(typeof(Mob_Bundle.IdData)))
            {
                List<uint> _entityIds = new List<uint>();
                dataId_entityIds.AddOrUpdate(_dataId, key => _entityIds, (key, oldValue) => _entityIds);
            }
            Woodens = new uint[4] {1,1,1,1}; 
            //springCrystalsCount = 0;
            boss1_springCrystalsSafePoints.Clear();
            // boss1_flukeGaleCastingCount = 0;
            //boss1_hydrobombCastingCount = 0;
            boss1_bubbleIsClockwise = false;
            boss1_twintidesBubbleType = new (0,0,0);
            boss1_phaseAfterMob = false;
            boss2_InfernoTheoremCastingCount = 0;
            boss2_InfernoTheoremCasted = false;
            boss2_ArcaneMinesList.Clear();
            boss2_myTowardsPoint = new (200,-300,0);
            boss3_trickReloads.Clear();
            boss3_trickReloadsCount = 0;
            //boss3_bombs.Clear();
            boss3_bombsRound = 0;
            boss3_rad_distance = new List<float[]>{new float[]{-0.25f * MathF.PI,100},new float[]{0.25f * MathF.PI,100},new float[]{0.75f * MathF.PI,100},new float[]{-0.75f * MathF.PI,100}};
            boss3_fireSpreadRotation.Clear();
            boss3_burningChainsPlayers.Clear();
            boss3_isFireBallClockwise = false;


            //清除触发时间戳记录+延时任务
            invokeTimestamp.Clear();
            cancellationTokenSource.Cancel();
            cancellationTokenSource = new CancellationTokenSource();
            StopAutoMove(accessory);
            _warnedGreenMove = false;
        }

        // 战斗轮次隔离延时任务。小怪的目标筛选表跨脱战保留，切图时由 Init 重建。
        private int session, trashTicket, marker;
        private bool managed, movementFailed;
        private long lastGuide;
        private static Vector2 XZ(Vector3 p) => new(p.X,p.Z);
        private static Vector3 At(Vector2 p,float y) => new(p.X,y,p.Y);
        private static bool Alive(IGameObject o) => o is IBattleChara b && !b.IsDead &&
            (b.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0;
        private static bool InFight(ScriptAccessory a,out IBattleChara player)
        {
            player = a.Data.Objects.SearchByEntityId(a.Data.Me) as IBattleChara;
            return Alive(player);
        }
        internal static int Area(Vector3 p)
        {
            bool Near(float x,float y,float z,float w,float h) =>
                Math.Abs(p.X-x)<=w && Math.Abs(p.Y-y)<3 && Math.Abs(p.Z-z)<=h;
            return Near(0,-10,100,20,31) ? 1 : Near(0,0,0,21,21) ? 2 :
                Near(200,-306,128,30,30) ? 3 : Near(200,-300,0,23,23) ? 4 :
                Near(-200,-200,0,23,23) ? 5 : 0;
        }
        internal static bool LocalPoint(Vector3 here,Vector3 target) =>
            Area(here)!=0 && Area(here)==Area(target) && (Area(here)!=1 || BeachLanding(XZ(target)));
        private static uint BattleId(ScriptAccessory a,Vector3 p) => Area(p) switch
        {
            1 => 16584, 3 => 16592,
            2 => a.Data.Objects.Any(o=>o.DataId==16547) ? 16547u : 16540u,
            4 => a.Data.Objects.Any(o=>o.DataId==16604) ? 16604u : 16446u,
            5 => a.Data.Objects.Any(o=>o.DataId==16485) ? 16485u : 16477u,
            _ => 0
        };
        private void Invalidate()
        {
            Interlocked.Increment(ref _autoMoveGeneration);
            Interlocked.Increment(ref _facingGeneration);
            Interlocked.Increment(ref trashTicket);
            Interlocked.Increment(ref session);
            Interlocked.Increment(ref marker);
            lock (_lock) { whale=null; towers=null; hazards.Clear(); groundPools=new(); }
        }
        private void ResetMovement(ScriptAccessory a)
        {
            Invalidate();
            Interlocked.Exchange(ref rocksRefresh,0);
            tankDangerUntil=0;
            tankClearance=0;
            managed=movementFailed=false;
            lastGuide=0;
            boss1_springCrystalsSafePoints.Clear();
            boss1_bubbleIsClockwise=false;
            bubbleDirections=0;
            wallFirst=0;
            boss1_twintidesBubbleType=default;
            boss1_phaseAfterMob=false;
            a.Method.RemoveDraw("^FA_Alo_");
        }
        // 逐次申请，只在插件明确返回独立模式时使用普通接口。托管拒绝不会尝试普通 TP。
        private bool Authorized(Dalamud.Plugin.IDalamudPluginInterface pi,uint battle,Func<long,bool> operation)
        {
            if (PreviewOnly || movementFailed || battle==0) return false;
            long token=0;
            bool success=false;
            try
            {
                var gate=pi.GetIpcSubscriber<uint,long>("FAMove.Flow.Acquire");
                token=gate.HasFunction ? gate.InvokeFunc(battle) : -1;
                if (token>=0) managed=true;
                if (token==0 || token<0 && managed) return false;
                success=operation(token);
                return success;
            }
            finally
            {
                if (!success) movementFailed=true;
                if (token>0 && !pi.GetIpcSubscriber<long,bool>("FAMove.Flow.Release").InvokeFunc(token))
                    movementFailed=true;
            }
        }
        internal bool Dispatch(Dalamud.Plugin.IDalamudPluginInterface pi,int gen,Vector3 target,uint id)
        {
            if (AutoMoveBackend!=AutoMoveBackendEnum.FAMoveTP || gen!=Volatile.Read(ref _autoMoveGeneration) ||
                !float.IsFinite(target.X) || !float.IsFinite(target.Z)) return false;
            if (id is 16584 or 16594 && !BeachLanding(XZ(target))) return false;
            bool sent=Authorized(pi,id,token=>token<0 ? TryTeleport(pi,gen,target) :
                !PreviewOnly && gen==Volatile.Read(ref _autoMoveGeneration) &&
                pi.GetIpcSubscriber<long,float,float,bool>("FAMove.Flow.Move").InvokeFunc(token,target.X,target.Z));
            if (!sent) CancelMovePlan(gen);
            return sent;
        }
        private bool DispatchFacing(Dalamud.Plugin.IDalamudPluginInterface pi,uint id,float rotation) =>
            float.IsFinite(rotation) && Authorized(pi,id,token=> token<0 ? SendCardinalFacing(pi,rotation) :
                pi.GetIpcSubscriber<long,float,bool>("FAMove.Flow.SetFacing")
                    .InvokeFunc(token,MathF.Round(rotation/(MathF.PI/2))*(MathF.PI/2)));

        [ScriptMethod(name:"进战接近与脱战清理", eventType:EventTypeEnum.CombatChanged,userControl:false)]
        public void CombatSwitch(Event e,ScriptAccessory a)
        {
            lock (_lock)
            {
                var winds=hazards.Where(kv=>kv.Value.Wind && kv.Value.Until>Environment.TickCount64).ToArray();
                ResetMovement(a);
                foreach (var wind in winds) hazards[wind.Key]=wind.Value;
                if (winds.Length>0 && HandleTrash) QueueTrash(a,25);
            }
            cancellationTokenSource.Cancel();
            cancellationTokenSource=new CancellationTokenSource();
            StopAutoMove(a);
            invokeTimestamp.Clear();
            int epoch=session;
            void Probe(int left)
            {
                if (session!=epoch || lastGuide!=0) return;
                if (HandleTrash && InFight(a,out var me) && Area(me.Position)==1)
                {
                    lock (_lock) QueueTrash(a,40);
                    return;
                }
                if (KeepUptime && Approach(a)) return;
                if (left>0) Later(a,180,()=>Probe(left-1));
            }
            Later(a,100,()=>Probe(20));
        }
        [ScriptMethod(name:"本人死亡取消走位",eventType:EventTypeEnum.Death,userControl:false)]
        public void PlayerDown(Event e,ScriptAccessory a)
        {
            if (e.GetTargetId()!=a.Data.Me) return;
            Invalidate();
            cancellationTokenSource.Cancel();
            cancellationTokenSource=new CancellationTokenSource();
            StopAutoMove(a);
            a.Method.RemoveDraw("^FA_Alo_");
        }
        private void Later(ScriptAccessory a,int ms,Action action)
        {
            int epoch=session;
            a.Method.RunDelayed(ms,()=>a.Method.RunOnMainThreadAsync(()=>{
                if (session==epoch) action();
            }));
        }
        private static bool Tank(uint job) => job is 1 or 3 or 19 or 21 or 32 or 37;
        private static bool Melee(uint job) => Tank(job) || job is 2 or 4 or 20 or 22 or 29 or 30 or 34 or 39 or 41;
        internal static Vector3? OpeningGoal(Vector3 here,Vector3 boss,float radius,uint job,bool playerFighting,bool bossFighting)
        {
            if (!playerFighting || !bossFighting || !LocalPoint(here,boss) || Area(boss) is not (2 or 4 or 5) ||
                !(radius>0 && radius<20) || job==0) return null;
            float reach=Melee(job)?3:25;
            var offset=XZ(here)-XZ(boss);
            if (offset.Length()<=radius+reach) return null;
            return At(XZ(boss)+Vector2.Normalize(offset)*(radius+reach-1),here.Y);
        }
        private bool Approach(ScriptAccessory a)
        {
            if (!InFight(a,out var me)) return false;
            var boss=a.Data.Objects.FirstOrDefault(o=>o.DataId is (16540 or 16547 or 16446 or 16604 or 16477 or 16485)
                && o.IsTargetable && Alive(o) && LocalPoint(me.Position,o.Position));
            if (boss==null || boss.HitboxRadius<=0) return false;
            var point=OpeningGoal(me.Position,boss.Position,boss.HitboxRadius,me.ClassJob.RowId,Alive(me),Alive(boss));
            if (point.HasValue) Guide(a,point.Value,1300);
            return true;
        }
        // 自动与预览共用同一落点。每次指路只保留当前箭头。
        private bool ReadyForGuide(ScriptAccessory a,bool windOnly,out IBattleChara player)
        {
            if (InFight(a,out player)) return true;
            return windOnly && HandleTrash && player is { IsDead:false } && Area(player.Position)==1;
        }
        private void Guide(ScriptAccessory a,Vector3 point,int ms,bool windOnly=false)
        {
            if (!ReadyForGuide(a,windOnly,out var me) || !LocalPoint(me.Position,point)) return;
            lastGuide=Environment.TickCount64;
            a.Method.RemoveDraw("^FA_Alo_Now");
            if (AutoMoveDebugLog) a.Log.Debug($"[FA_Alo] 目标 {point}，预览 {PreviewOnly}，模式 {AutoMoveBackend}");
            if (ShowGuide)
            {
                var d=a.GetDrawPropertiesEdit("NowPoint",point,new(0.65f),0,ms,GuideColor_GoNow.V4.WithW(GuideColorDensity));
                a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Circle,d);
                int ticket=++marker;
                long expires=lastGuide+ms;
                bool showing=false;
                void Track()
                {
                    long remaining=expires-Environment.TickCount64;
                    if (ticket!=marker || remaining<=0 || !ReadyForGuide(a,windOnly,out var actor)) return;
                    bool needed=ShowGuide && LocalPoint(actor.Position,point) &&
                        Vector2.Distance(XZ(actor.Position),XZ(point))>0.65f;
                    if (needed!=showing)
                    {
                        showing=needed;
                        a.Method.RemoveDraw("^FA_Alo_NowArrow");
                        if (needed)
                        {
                            var arrow=a.GetDrawPropertiesEdit("NowArrow",a.Data.Me,new(Math.Clamp(Guide_Width,0.1f,10),1),0,remaining,GuideColor_GoNow.V4);
                            arrow.TargetPosition=point;
                            a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Displacement,arrow);
                        }
                    }
                    if (remaining>170) Later(a,160,Track);
                }
                Track();
            }
            if (AutoMoveBackend==AutoMoveBackendEnum.Off || PreviewOnly || movementFailed) return;
            ExecuteAutoMove(Interlocked.Increment(ref _autoMoveGeneration),point,a,true,windOnly);
        }
        private static bool FourRoles(ScriptAccessory a) => a.GetMyIndex() is >=0 and <4 &&
            a.Data.PartyList.Count==4 && a.Data.PartyList.Distinct().Count()==4 &&
            a.Data.PartyList.All(id=>a.Data.Objects.SearchByEntityId(id) is IBattleChara b && !b.IsDead);
        // 鲸鱼只从本轮事件推进。时间窗用于拒绝迟到、丢波与重复包，不用于定时强行换位。
        internal const int SettleMs=155;
        internal enum Phase { Crystal, Puddles, Tides, Bait, Seas }
        internal sealed class Whale(Phase type,long start,bool stackFirst,uint opener,Vector3[] points)
        {
            internal readonly Phase Type=type;
            internal readonly Vector3[] Points=points;
            internal int Step;
            internal bool Finished, Aborted;
            private bool first,second,wall,tide,crystal,spread;
            private bool finalTide,finalWall,normalFan,bubbleFan;
            private long waveAt=-10000;
            private int wave;
            private readonly HashSet<uint> waveSources=new();
            internal bool WaveReady(int expected)=>Type!=Phase.Puddles || wave==expected && waveSources.Count==4;
            private uint lastPush;
            internal bool CheckPush(long now,uint id)
            {
                if (Step!=0 || Finished || Aborted || lastPush==id) return false;
                long dt=now-start;
                bool valid=Type==Phase.Crystal && (id==35506 && dt is >=12000 and <=14000 ||
                    id==35507 && dt is >=14001 and <=16200) ||
                    Type==Phase.Seas && id is 35521 or 35553 && dt is >=4400 and <=5600;
                if (valid) lastPush=id;
                return valid;
            }
            internal readonly List<(long At,Vector2 P,uint Source)> Pools=new();
            internal void PoolHit(long now,uint source)
            {
                // 仅移除对应来源已经实判的旧圈。留出判定保护量，同一助手下一轮复用时不误清。
                int i=Pools.FindIndex(x=>x.Source==source && now-x.At is >=2400 and <4000);
                if (i>=0) Pools.RemoveAt(i);
            }
            private readonly Dictionary<(uint Id,int Part),HashSet<uint>> hits=new();
            internal int Observe(long now,uint id,bool cast,Vector2 p=default,uint source=0)
            {
                if (Aborted || Finished && !(cast && Type==Phase.Puddles && now-waveAt<800)) return -1;
                long dt=now-start;
                if (dt<0 || dt>22000) { Aborted=true; return -1; }
                bool stack=id is 35511 or 35550, separate=id is 35514 or 35551;
                if (!cast)
                {
                    int required=id switch
                    {
                        35500 or 35548 or 35516 or 35552=>4,
                        35529 or 35557 or 35531 or 35558 or 35511 or 35550=>2,
                        _=>1
                    };
                    if (required>1)
                    {
                        if (source==0) return -1;
                        int part=id is 35516 or 35552 && dt>6800 ? 1 : 0;
                        if (!hits.TryGetValue((id,part),out var seen)) hits[(id,part)]=seen=new();
                        if (!seen.Add(source) || seen.Count!=required) return -1;
                    }
                }
                if (cast)
                {
                    if (Type!=Phase.Puddles || id is not (35537 or 35563)) return -1;
                    if (!(Math.Abs(p.X)<=21 && Math.Abs(p.Y)<=21)) { Aborted=true; return -1; }
                    if (source==0) { Aborted=true; return -1; }
                    bool sameWave=now-waveAt<800;
                    if (!sameWave) waveSources.Clear();
                    if (!waveSources.Add(source)) return -1;
                    Pools.Add((now,p,source));
                    if (sameWave) return -1;
                    waveAt=now;
                    int expected=++wave switch { 1=>3300,2=>5300,3=>7300,4=>11400,5=>13400,6=>15400,_=>-10000 };
                    if (Math.Abs(dt-expected)>850) { Aborted=true; return -1; }
                }
                else switch (Type)
                {
                    case Phase.Tides:
                        if (id==opener && dt is >=4000 and <=6200) tide=true;
                        if (id is (35516 or 35552) && dt is >=4500 and <=6750) wall=true;
                        if (Step==0 && tide && wall && dt<=6750) return ++Step;
                        if (Step==1 && dt is >6800 and <10300)
                        {
                            finalTide |= id==(opener switch { 35532=>35535u,35534=>35533u,35559=>35562u,_=>35560u });
                            finalWall |= id is 35516 or 35552;
                            second |= stack;
                            Finished=finalTide && finalWall && second;
                        }
                        return -1;
                    case Phase.Crystal:
                    case Phase.Bait:
                        bool inWindow=Type==Phase.Crystal ? dt is >=15500 and <=20500 : dt is >=8500 and <=13000;
                        crystal |= inWindow && id is 35500 or 35548;
                        spread |= inWindow && (separate || Type==Phase.Crystal && stack);
                        if (crystal && spread)
                        {
                            if (Type==Phase.Crystal) Finished=true;
                            else if (Step==0 && dt is >=8500 and <=13000) return ++Step;
                        }
                        if (Step==1)
                        {
                            normalFan |= id is 35529 or 35557;
                            bubbleFan |= id is 35531 or 35558;
                            Finished=normalFan && bubbleFan;
                        }
                        return -1;
                    case Phase.Seas:
                        if (dt<5600 || dt>11000) return -1;
                        if (Step==0 && (stackFirst ? stack : separate)) return ++Step;
                        if (Step==1 && (stackFirst ? separate : stack)) Finished=true;
                        return -1;
                    case Phase.Puddles:
                        if (dt is >=5500 and <9000 && (stackFirst ? stack : separate)) first=true;
                        if (dt is >=11500 and <15000 && (stackFirst ? separate : stack)) second=true;
                        break;
                }
                if (Type!=Phase.Puddles || wave<=Step || wave==0) return -1;
                if (wave!=Step+1) { Aborted=true; return -1; }
                if (wave==3 && !first || wave==5 && !second) return -1;
                if (wave==6) Finished=true;
                return ++Step;
            }
        }
        private Whale whale;
        private int bubbleDirections;
        private long wallFirst;
        private Vector3 firstWallPosition;
        private void StartWhale(ScriptAccessory a,Phase phase,Vector3[] points,bool stack=false,uint opener=0)
        {
            if (!FourRoles(a) || points.Length==0 || points.Any(p=>Area(p)!=2)) return;
            var plan=new Whale(phase,Environment.TickCount64,stack,opener,points);
            lock (_lock) whale=plan;
            Interlocked.Increment(ref _autoMoveGeneration);
            int hold=phase switch { Phase.Puddles=>3900,Phase.Crystal=>19000,Phase.Bait=>11700,Phase.Seas=>7000,_=>6100 };
            // 35505 后约 12 秒止步，四小怪收齐后约 10 秒分散，钢铁 5 秒判定。
            // 只给 TP 留输出窗口，走路模式提前起步。预览使用同一时序。
            int wait=KeepUptime && AutoMoveBackend==AutoMoveBackendEnum.FAMoveTP ? Departure(phase,opener) : 1;
            long due=Environment.TickCount64+wait;
            Later(a,wait,()=>{
                if (whale!=plan || plan.Step!=0) return;
                if (plan.Aborted || plan.Finished || wait>1 && Environment.TickCount64-due>800 ||
                    !InFight(a,out var me) || Area(me.Position)!=2 || !FourRoles(a))
                { plan.Aborted=true; return; }
                Guide(a,points[0],hold-wait+1);
            });
            Later(a,22200,()=>{ lock (_lock) if (whale==plan) whale=null; });
        }
        internal static int Departure(Phase phase,uint opener=0) => phase switch
        {
            Phase.Crystal=>9000,
            Phase.Bait=>7300,
            Phase.Tides when opener is 35532 or 35559=>2300,
            _=>1
        };
        // 六连圈的地面危险独立于四人分工。即使没收到点名、缺波或角色减员，也继续收读条和伤害。
        internal sealed class GroundPools
        {
            private readonly Dictionary<uint,(long At,Vector2 Pos)> live=new();
            internal int Revision { get; private set; }
            private long guidedAt=long.MinValue;
            private Vector2 guidedPoint;
            internal bool Add(long now,uint source,Vector2 p)
            {
                if (source==0 || !(Math.Abs(p.X)<=21 && Math.Abs(p.Y)<=21)) return false;
                if (live.TryGetValue(source,out var old) && now-old.At<800) return false;
                foreach (var k in live.Where(pair=>now-pair.Value.At>4500).Select(pair=>pair.Key).ToArray()) live.Remove(k);
                live[source]=(now,p);
                Revision++;
                return true;
            }
            internal void Hit(long now,uint source)
            {
                if (live.TryGetValue(source,out var pool) && now-pool.At>=2400) live.Remove(source);
            }
            internal void Guided(long now,Vector2 p) { guidedAt=now; guidedPoint=p; }
            internal Vector2? Escape(long now,Vector2 here,Vector2[] bubbles,bool melee)
            {
                var pools=live.Values.Where(x=>now-x.At<=4500).Select(x=>x.Pos).ToArray();
                bool Clear(Vector2 p)=>pools.All(c=>Vector2.DistanceSquared(p,c)>=5.5f*5.5f);
                if (Clear(here) || guidedAt!=long.MinValue && now-guidedAt<700 && Clear(guidedPoint)) return null;
                return ExitPools(here,pools,bubbles,melee,true);
            }
        }
        private GroundPools groundPools=new();
        private void WatchPools(ScriptAccessory a,uint source,Vector2 p)
        {
            lock (_lock)
            {
                var group=groundPools;
                long now=Environment.TickCount64;
                if (!group.Add(now,source,p)) return;
                int revision=group.Revision;
                // 先让同帧同伴落圈与原分工落点收齐。无分工时只离开脚下，不猜测点名。
                Later(a,SettleMs+120,()=>{
                    lock (_lock)
                    {
                        long time=Environment.TickCount64;
                        if (group!=groundPools || revision!=group.Revision || time-now>1050 ||
                            !InFight(a,out var me) || Area(me.Position)!=2 || towers!=null ||
                            whale!=null && whale.Type!=Phase.Puddles) return;
                        var bubbles=a.Data.Objects.Where(o=>o.DataId is 16544 or 16551).Select(o=>XZ(o.Position)).ToArray();
                        var goal=group.Escape(time,XZ(me.Position),bubbles,KeepUptime && Melee(me.ClassJob.RowId));
                        if (!goal.HasValue) return;
                        if (whale!=null) { whale.Aborted=true; whale=null; }
                        group.Guided(time,goal.Value);
                        Guide(a,At(goal.Value,0),2800);
                    }
                });
            }
        }
        [ScriptMethod(name:"鲸鱼 · 水圈锁定",eventType:EventTypeEnum.StartCasting,
            eventCondition:["ActionId:regex:^(35537|35563)$"],userControl:false)]
        public void HydroCast(Event e,ScriptAccessory a)
        {
            var p=e.GetEffectPosition();
            if (Area(p)!=2) return;
            WatchPools(a,e.GetSourceId(),XZ(p));
            if (ShowAreas && Area(p)==2) a.FastDraw(DrawTypeEnum.Circle,p,new(5),new(0,3100),false);
            Advance(a,e.GetActionId(),true,XZ(p),e.GetSourceId());
        }
        [ScriptMethod(name:"鲸鱼 · 实际判定",eventType:EventTypeEnum.ActionEffect,
            eventCondition:["ActionId:regex:^(35500|35506|35507|35511|35514|35516|35521|35529|35531|35532|35533|35534|35535|35537|35548|35550|35551|35552|35553|35557|35558|35559|35560|35561|35562|35563)$"],userControl:false)]
        public void WhaleHit(Event e,ScriptAccessory a)
        {
            if (e.GetActionId() is 35537 or 35563)
            {
                var plan=whale;
                var group=groundPools;
                long now=Environment.TickCount64;
                uint source=e.GetSourceId();
                Later(a,SettleMs,()=>{
                    lock (_lock)
                    {
                        if (group==groundPools) group.Hit(now,source);
                        if (plan?.Type==Phase.Puddles && plan==whale) plan.PoolHit(now,source);
                    }
                });
                return;
            }
            Advance(a,e.GetActionId(),false,default,e.GetSourceId());
        }
        private void Advance(ScriptAccessory a,uint id,bool cast,Vector2 p,uint source=0)
        {
            lock (_lock)
            {
                var plan=whale;
                if (plan==null || plan.Aborted) return;
                long now=Environment.TickCount64;
                // 第六波在首个读条时已标结束，仍需收齐其余三圈，再计算最终落点。
                if (plan.Finished)
                {
                    if (cast && plan.Type==Phase.Puddles) plan.Observe(now,id,true,p,source);
                    return;
                }
                if (plan.CheckPush(now,id))
                {
                    // 无视击退路径，只在实判后回读偏差。已到位、阶段已换或手动接管时不补传。
                    Later(a,SettleMs+150,()=>{
                        if (whale!=plan || plan.Aborted || plan.Finished || plan.Step!=0 ||
                            AutoMoveBackend!=AutoMoveBackendEnum.FAMoveTP || Environment.TickCount64-now>700 ||
                            !InFight(a,out var actor) || !FourRoles(a) || Area(actor.Position)!=2) return;
                        if (Vector2.Distance(XZ(actor.Position),XZ(plan.Points[0]))>1)
                            Guide(a,plan.Points[0],plan.Type==Phase.Crystal?3200:1000);
                    });
                    return;
                }
                int next=plan.Observe(now,id,cast,p,source);
                if (plan.Aborted) { whale=null; ++marker; a.Method.RemoveDraw("^FA_Alo_Now"); return; }
                if (next<0 && !plan.Finished) return;
                bool done=plan.Finished;
                if (AutoMoveDebugLog) a.Log.Debug($"[FA_Alo] {plan.Type} 事件 {id}，第 {plan.Step} 段，结束 {done}");
                int delay=SettleMs;
                Later(a,delay,()=>{
                    lock (_lock)
                    {
                        if (whale!=plan || plan.Aborted) return;
                        if (!plan.WaveReady(next) || Environment.TickCount64-now>delay+500 || !InFight(a,out var me) || !FourRoles(a) || Area(me.Position)!=2)
                        {
                            plan.Aborted=true;
                            ++marker;
                            a.Method.RemoveDraw("^FA_Alo_Now");
                            return;
                        }
                        if (done || plan.Type==Phase.Puddles && next==5)
                        {
                            if (done) whale=null;
                            ++marker;
                            a.Method.RemoveDraw("^FA_Alo_Now");
                            if (plan.Type==Phase.Puddles)
                            {
                                var pools=plan.Pools.Select(x=>x.P).ToArray();
                                var bubbles=a.Data.Objects.Where(o=>o.DataId is 16544 or 16551).Select(o=>XZ(o.Position)).ToArray();
                                var goal=ExitPools(XZ(me.Position),pools,bubbles,KeepUptime && Melee(me.ClassJob.RowId));
                                if (!goal.HasValue) { plan.Aborted=true; return; }
                                groundPools.Guided(Environment.TickCount64,goal.Value);
                                Guide(a,At(goal.Value,0),done?2900:2150);
                            }
                            else if (KeepUptime && plan.Type!=Phase.Seas) Approach(a);
                            return;
                        }
                        if (plan.Step!=next || next>=plan.Points.Length) return;
                        Vector3 goalPoint=plan.Points[next];
                        if (plan.Type==Phase.Puddles && (plan.Pools.Any(x=>Vector2.Distance(x.P,XZ(goalPoint))<5.5f) ||
                            a.Data.Objects.Any(o=>o.DataId is (16544 or 16551) &&
                                Vector2.DistanceSquared(XZ(o.Position),XZ(goalPoint))<16)))
                        {
                            plan.Aborted=true;
                            ++marker;
                            a.Method.RemoveDraw("^FA_Alo_Now");
                            return;
                        }
                        if (plan.Type==Phase.Puddles) groundPools.Guided(Environment.TickCount64,XZ(goalPoint));
                        Guide(a,goalPoint,plan.Type switch
                        {
                            Phase.Puddles=>next==3?4500:2400,
                            Phase.Bait=>8200,
                            _=>3400
                        });
                    }
                });
            }
        }
        internal static Vector2? ExitPools(Vector2 here,Vector2[] pools,Vector2[] bubbles,bool melee=false,bool local=false)
        {
            if (pools.Length==0 || !float.IsFinite(here.X) || !float.IsFinite(here.Y)) return null;
            Vector2? best=null;
            float score=float.MaxValue;
            for (int x=-18;x<=18;x++)
            for (int z=-18;z<=18;z++)
            {
                Vector2 p=new(x,z);
                if (pools.Any(c=>Vector2.DistanceSquared(p,c)<36) ||
                    bubbles.Any(c=>Vector2.DistanceSquared(p,c)<25)) continue;
                float value=Vector2.Distance(p,here)+(local?0:2*Math.Max(0,p.Length()-6));
                if (melee && p.LengthSquared()>10.5f*10.5f) value+=local?2:100;
                if (value<score) { best=p; score=value; }
            }
            return best;
        }

        #region Mob1
        /*
            目标过滤
            在第一波小怪刷新的时候，仅放出皮皮虾可选中
            在皮皮虾第一下平A触发时，放出螃蟹可选中
            在螃蟹血量低于25%时，放出水炮三连哥
            在水泡三连哥血量低于25%时，放出最后的

            强制放出，当平A触发时强制放出(可能是被提前开了)
        */
        
        private static class Mob_Bundle
        {
            public enum IdData : uint
            {
                NTwister = 35776, // 风圈动作 Helper->self, 0.5s cast, range 6 circle
                STwister = 35791, // Helper->self, 0.5s cast, range 6 circle
                NKiwakin = 0x40C8, // R3.750, x1 皮皮虾
                NSnipper = 0x40C9, // R3.600, x1 大螃蟹
                NCrab = 0x40CA, // R1.120, x2 小螃蟹
                NMonk = 0x40CB, // R3.000, x1 超痛单点击退章鱼哥
                NRay = 0x40CC, // R3.200, x1 水化炮三连哥
                NPaddleBiter = 0x40CD, // R1.650, x2 水化炮三连哥的小弟

                SKiwakin = 0x40D2, // R3.750, x1 皮皮虾
                SSnipper = 0x40D3, // R3.600, x1 大螃蟹
                SCrab = 0x40D4, // R1.120, x2 小螃蟹
                SMonk = 0x40D5, // R3.000, x1 超痛单点击退章鱼哥
                SRay = 0x40D6, // R3.200, x1 水化炮三连哥
                SPaddleBiter = 0x40D7, // R1.650, x2 水化炮三连哥的小弟
                NWoodGolem = 0x40D0, // R2.660 龙卷树人
                NIslekeeper = 0x40D1, // R2.550 DOT树人

                SWoodGolem = 0x40DA, // R2.660 龙卷树人
                SIslekeeper = 0x40DB, // R2.550 DOT树人

                AutoAttack1 = 31318, // *Kiwakin/*Crab/*Snipper->player, no cast, single-target
                AutoAttack2 = 31320, // *PaddleBiter/*Ray/*Monk->player, no cast, single-target *WoodGolem/*Islekeeper->player, no cast, single-target

                NAncientAero = 35916, // NWoodGolem->self, 5.0s cast, range 100 circle, interruptible heavy raidwide
                NTornado = 35917, // NWoodGolem->player, 5.0s cast, range 4 circle spread
                NOvation = 35777, // NWoodGolem->self, 4.0s cast, range 12 width 4 rect
                SAncientAero = 35794, // SWoodGolem->self, 5.0s cast, range 100 circle, interruptible heavy raidwide
                STornado = 35795, // SWoodGolem->player, 5.0s cast, range 4 circle spread
                SOvation = 35796, // SWoodGolem->self, 4.0s cast, range 12 width 4 rect

                NIsleDrop = 35951, // NIslekeeper->location, 5.0s cast, range 6 circle puddle
                SIsleDrop = 35900, // SIslekeeper->location, 5.0s cast, range 6 circle puddle

                NLeadHook = 35950, // 皮皮虾三连死刑 NKiwakin->player, 4.0s cast, single-target, 3-hit tankbuster
                SLeadHook = 35783, // SKiwakin->player, 4.0s cast, single-target, 3-hit tankbuster
                NSharpStrike = 35939, // 皮皮虾Dot死刑 NKiwakin->player, 5.0s cast, single-target, tankbuster
                SSharpStrike = 35784, // SKiwakin->player, 5.0s cast, single-target, tankbuster
                NCrabDribble = 35770, // 螃蟹 后刀 NSnipper->self, 1.5s cast, range 6 120-degree cone
                SCrabDribble = 35787, // SSnipper->self, 1.5s cast, range 6 120-degree cone
                NCrossAttack = 35771, // 章鱼哥死刑 NMonk->player, 5.0s cast, single-target tankbuster
                SCrossAttack = 35919, // SMonk->player, 5.0s cast, single-target tankbuster
            }
            public const string FilterDataIdWithKiwakin = "TargetDataId:regex:^(1658[4-9]|1659[4-9]|1659[2-3]|1660[2-3])$";
            public const string FilterDataId = "DataId:regex:^(1658[5-9]|1659[5-9]|1659[2-3]|1660[2-3])$";
            public const string AutoAttackActionId = $"ActionId:regex:^(31318|31320)$";
            public const string TornadoTwisterActionId = $"ActionId:regex:^(35776|35791)$";
            public const string WoodGolemTornadoActionId = $"ActionId:regex:^(35917|35795)$";
            public const string WoodGolemOvationActionId = $"ActionId:regex:^(35777|35796)$";
            public const string IslekeeperIsleDropActionId = $"ActionId:regex:^(35951|35900)$";
            public const string LeadHookActionId = $"ActionId:regex:^(35950|35783)$";
            public const string SharpStrikeActionId = $"ActionId:regex:^(35939|35784)$";
            public const string CrabDribbleActionId = $"ActionId:regex:^(35770|35787)$";
            public const string CrossAttackActionId = $"ActionId:regex:^(35771|35919)$";

            public const string AutoAttackActionId_Player = $"ActionId:regex:^(7|8)$";
            public static Vector3 Mob2_FieldCenter = new (200,-306,128);
            
        }
        private uint[] Woodens = new uint[4] {1,1,1,1};
        private ConcurrentDictionary<uint,List<uint>> dataId_entityIds = new ConcurrentDictionary<uint, List<uint>>();
        [ScriptMethod(name: "小怪 刷新时不可选中(皮皮虾和树人1除外) Mob Target Disable", eventType: EventTypeEnum.AddCombatant, eventCondition: [Mob_Bundle.FilterDataId])]
        public async void Mob_TargetDisable(Event @event, ScriptAccessory accessory)
        {
            if (await DelayMillisecond(3000)) return;
            uint _id = @event.GetSourceId();
            uint _dataId = @event.GetDataId();
            if(dataId_entityIds.TryGetValue(_dataId, out List<uint> _entityIds))
            {
                lock(_lock){
                    _entityIds.Add(_id);
                }
                DisTargetable(_id,accessory);
            }

            //按照坐标给树人编号
            List<uint> _woodens = new List<uint>
            {
                (uint)Mob_Bundle.IdData.NWoodGolem,
                (uint)Mob_Bundle.IdData.SWoodGolem,
                (uint)Mob_Bundle.IdData.NIslekeeper,
                (uint)Mob_Bundle.IdData.SIslekeeper
            };
            if (_woodens.Contains(_dataId))
            {
                lock(_lock)
                {
                    //是树人
                    Vector3 _woodenPos = @event.GetSourcePosition();
                    Vector3 centerToWooden = _woodenPos - Mob_Bundle.Mob2_FieldCenter;
                    if(centerToWooden.X < 0)
                    {
                        if(centerToWooden.Z < 0)
                        {
                            Woodens[0] = _id;
                        }
                        else
                        {
                            Woodens[3] = _id;
                        }
                    }
                    else
                    {
                        if(centerToWooden.Z < 0)
                        {
                            Woodens[1] = _id;
                        }
                        else
                        {
                            Woodens[2] = _id;
                        }
                    }
                    if(_id == Woodens[0])
                    {
                        SetTargetable(_id, accessory);
                    }
                }
            }
            
        }
        [ScriptMethod(name: "小怪 平A触发时强制启用可选中 Mob Target Enable When AutoAttack", eventType: EventTypeEnum.ActionEffect, eventCondition: [Mob_Bundle.AutoAttackActionId])]
        public void Mob_TargetEnableWhenAutoAttack(Event @event, ScriptAccessory accessory)
        {
            
            uint _id = @event.GetSourceId();
            //查找Id是否存在与dict中
            IGameObject? _sourceObject = accessory.Data.Objects.SearchByEntityId(_id);
            if(_sourceObject != null && dataId_entityIds.ContainsKey(_sourceObject.DataId))
            {
                SetTargetable(_id, accessory);
            }
            //当皮皮虾平A触发时,放出螃蟹可选中
            if(_sourceObject != null && (_sourceObject.DataId == (uint)Mob_Bundle.IdData.NKiwakin || _sourceObject.DataId == (uint)Mob_Bundle.IdData.SKiwakin))
            {
                //收集螃蟹组Id
                accessory.Log.Debug($"Mob Target Enable When AutoAttack => Kiwakin AutoAttack");
                uint[] _dataIds = new uint[]
                {
                    (uint)Mob_Bundle.IdData.NSnipper,(uint)Mob_Bundle.IdData.SSnipper,
                    (uint)Mob_Bundle.IdData.NCrab,(uint)Mob_Bundle.IdData.SCrab
                };
                SetTargetable(_dataIds,dataId_entityIds,accessory);
            }
        }
        //TODO 收到小怪死亡信息时强制放出下一组
        [ScriptMethod(name: "小怪 当前组死亡时下一组启用可选中 Mob Target Enable When Death", eventType: EventTypeEnum.Death, eventCondition: [Mob_Bundle.FilterDataIdWithKiwakin])]
        public async void Mob_TargetEnableWhenDeath(Event @event, ScriptAccessory accessory)
        {
            uint mobDataId = @event.GetTargetDataId();
            uint _id = @event.GetTargetId();
            accessory.Log.Debug($"Mob Target Enable When Death mobDataId => {mobDataId}");
            uint[] _dataIds = new uint[]{0};
            switch(mobDataId)
            {
                case (uint)Mob_Bundle.IdData.NKiwakin:
                case (uint)Mob_Bundle.IdData.SKiwakin:
                    //皮皮虾死了，放出螃蟹组
                    _dataIds = new uint[]
                    {
                        (uint)Mob_Bundle.IdData.NSnipper,(uint)Mob_Bundle.IdData.SSnipper,
                        (uint)Mob_Bundle.IdData.NCrab,(uint)Mob_Bundle.IdData.SCrab
                    };
                    break;
                case (uint)Mob_Bundle.IdData.NSnipper:
                case (uint)Mob_Bundle.IdData.SSnipper:
                    //螃蟹死, 放出水泡组
                    _dataIds = new uint[]
                    {
                        (uint)Mob_Bundle.IdData.NRay,(uint)Mob_Bundle.IdData.SRay,
                        (uint)Mob_Bundle.IdData.NPaddleBiter,(uint)Mob_Bundle.IdData.SPaddleBiter
                    };
                    break;
                case (uint)Mob_Bundle.IdData.NRay:
                case (uint)Mob_Bundle.IdData.SRay:
                    //水炮三连哥死了, 放出章鱼哥
                    _dataIds = new uint[]
                    {
                        (uint)Mob_Bundle.IdData.NMonk,(uint)Mob_Bundle.IdData.SMonk
                    };
                    break;
                case (uint)Mob_Bundle.IdData.NMonk:
                case (uint)Mob_Bundle.IdData.SMonk:
                    break;
                case (uint)Mob_Bundle.IdData.NWoodGolem:
                case (uint)Mob_Bundle.IdData.SWoodGolem:
                case (uint)Mob_Bundle.IdData.NIslekeeper:
                case (uint)Mob_Bundle.IdData.SIslekeeper:
                    uint[] woodensIndex = Woodens;
                    int _index = Array.IndexOf(woodensIndex, _id);
                    if (_index > -1 && _index < woodensIndex.Length - 1)
                    {
                        uint _nextWoodenId = woodensIndex[_index + 1];
                        SetTargetable(_nextWoodenId, accessory);
                    }
                    break;
            }
            SetTargetable(_dataIds,dataId_entityIds,accessory);
        }
        [ScriptMethod(name: "小怪 当前组将要死亡时下一组启用可选中 Mob Target Enable When Round End", eventType: EventTypeEnum.ActionEffect, eventCondition: [Mob_Bundle.AutoAttackActionId_Player])]
        public void Mob_TargetEnableWhenRoundEnd(Event @event, ScriptAccessory accessory)
        {
            uint _id = @event.GetTargetId();
            //查找Id是否存在与dict中
            ICharacter? _targetObject = accessory.Data.Objects.SearchByEntityId(_id) as ICharacter;
            if(_targetObject != null && dataId_entityIds.ContainsKey(_targetObject.DataId))
            {
                float hpPer = (float)_targetObject.CurrentHp / (float)_targetObject.MaxHp;
                if(hpPer < 0.25f)
                {
                    uint[] _dataIds = new uint[]{1};
                    switch(_targetObject.DataId)
                    {
                        case (uint)Mob_Bundle.IdData.NSnipper:
                        case (uint)Mob_Bundle.IdData.SSnipper:
                            accessory.Log.Debug($"Mob Target Enable When Round End hpPer => {hpPer}");
                            //螃蟹要死了, 放出水泡组
                            _dataIds = new uint[]
                            {
                                (uint)Mob_Bundle.IdData.NRay,(uint)Mob_Bundle.IdData.SRay,
                                (uint)Mob_Bundle.IdData.NPaddleBiter,(uint)Mob_Bundle.IdData.SPaddleBiter
                            };
                            accessory.Log.Debug($"Mob Target Enable When Round End _dataIds => {_dataIds[0]}");
                            break;
                        case (uint)Mob_Bundle.IdData.NRay:
                        case (uint)Mob_Bundle.IdData.SRay:
                            accessory.Log.Debug($"Mob Target Enable When Round End hpPer => {hpPer}");
                            //水炮三连哥要死了, 放出章鱼哥
                            _dataIds = new uint[]
                            {
                                (uint)Mob_Bundle.IdData.NMonk,(uint)Mob_Bundle.IdData.SMonk
                            };
                            accessory.Log.Debug($"Mob Target Enable When Round End _dataIds => {_dataIds[0]}");
                            break;
                        case (uint)Mob_Bundle.IdData.NWoodGolem:
                        case (uint)Mob_Bundle.IdData.SWoodGolem:
                        case (uint)Mob_Bundle.IdData.NIslekeeper:
                        case (uint)Mob_Bundle.IdData.SIslekeeper:
                            accessory.Log.Debug($"Mob Target Enable When Round End hpPer => {hpPer}");
                            uint[] woodensIndex = Woodens;
                            int _index = Array.IndexOf(woodensIndex, _id);
                            if (_index > -1 && _index < woodensIndex.Length - 1)
                            {
                                uint _nextWoodenId = woodensIndex[_index + 1];
                                SetTargetable(_nextWoodenId, accessory);
                            }
                            accessory.Log.Debug($"Mob Target Enable When Round End _dataIds => {_dataIds[0]}");
                            break;
                    }
                    SetTargetable(_dataIds,dataId_entityIds,accessory);
                }

            }
        }
        private void SetTargetable(uint _id, ScriptAccessory accessory)
        {
            IGameObject? _targetObject = accessory.Data.Objects.SearchByEntityId(_id);
            if(_targetObject != null && !_targetObject.IsDead && !_targetObject.IsTargetable)
            {
                accessory.Log.Debug($"Set Targetable => {_targetObject}");
                unsafe
                {
                  FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* _targetObjectStruct = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)_targetObject.Address;
                  _targetObjectStruct-> TargetableStatus |= FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectTargetableFlags.IsTargetable;
                }
            }
        }
        private void DisTargetable(uint _id, ScriptAccessory accessory)
        {
            IGameObject? _targetObject = accessory.Data.Objects.SearchByEntityId(_id);
            if(_targetObject != null && !Alive(_targetObject) && _targetObject.IsTargetable)
            {
                accessory.Log.Debug($"Dis Targetable => {_targetObject}");
                unsafe
                {
                  FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* _targetObjectStruct = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)_targetObject.Address;
                  _targetObjectStruct-> TargetableStatus &= ~FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectTargetableFlags.IsTargetable;
                }
            }
        }
        
        private void SetTargetable(uint[] _dataIds,ConcurrentDictionary<uint,List<uint>> _dict, ScriptAccessory accessory)
        {
            List<uint> entityIds = new List<uint>();
            List<IGameObject> entityIBattleCharas = new List<IGameObject>();
            foreach (uint _dataId in _dataIds)
            {
                if(_dict.TryGetValue(_dataId, out List<uint> _entityIds))
                {
                    entityIds = entityIds.Union(_entityIds).ToList();
                }
                // 查找目前该dataID的目标
                IEnumerable<IGameObject> _temp = accessory.GetEntitiesByDataId(_dataId).Where(obj => obj is IBattleChara bcObj && bcObj.MaxHp > 10000);
                entityIBattleCharas = entityIBattleCharas.Union(_temp).ToList();
            }
            foreach (uint _entityId in entityIds)
            {
                IGameObject? _entityObject = accessory.Data.Objects.SearchByEntityId(_entityId);
                if(_entityObject != null && _dict.ContainsKey(_entityObject.DataId))
                {
                    SetTargetable(_entityId, accessory);
                }
            }
            foreach (IGameObject obj in entityIBattleCharas)
            {
                SetTargetable(obj.EntityId, accessory);
            }
        }




        // 海岸中央的两片石区有与主路等高的封闭地面。禁用整块区域，包括外沿凸起。
        // 坐标依据 o5d2 的 -10 层边界和两次出事前的 TP 记录。运行时不需要导航插件。
        internal readonly record struct BeachRock(float West,float East,float North,float South)
        {
            internal bool Contains(Vector2 p,float pad) =>
                p.X>=West-pad && p.X<=East+pad && p.Y>=North-pad && p.Y<=South+pad;
        }
        internal static readonly BeachRock[] BeachRocks=[
            new(-20,1,109.25f,120.75f),new(-20,-15.25f,105.25f,109.25f),
            new(-1,20,79.25f,91),new(15.25f,20,91,94.75f)
        ];
        internal static bool BeachLanding(Vector2 p)
        {
            if (!(Math.Abs(p.X)<=18.5f && p.Y>=72 && p.Y<=128)) return false;
            foreach (var rock in BeachRocks) if (rock.Contains(p,1)) return false;
            return true;
        }
        private long rocksRefresh;
        private void DrawBeachRocks(ScriptAccessory a,long now)
        {
            if (now<Interlocked.Read(ref rocksRefresh)) return;
            Interlocked.Exchange(ref rocksRefresh,now+4500);
            a.Method.RemoveDraw("^FA_Alo_Rock");
            for (int i=0;i<BeachRocks.Length;i++)
            {
                var r=BeachRocks[i];
                var d=a.GetDrawPropertiesEdit("Rock"+i,new Vector3((r.West+r.East)/2,-10,r.North),
                    new(r.East-r.West,r.South-r.North),0,5200,new(1,0.13f,0.04f,0.36f));
                d.FixRotation=true;
                d.Rotation=0;
                d.Wave=false;
                a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Rect,d);
            }
        }

        // 旋风在两份 ARR 中约每 0.58 秒前移 1.74 米。实圈半径 6，浅色显示前方约 2 秒扫过的区域。
        internal const float WindLead=6.5f, WindRadius=6, WindClearance=7.6f;
        private void DrawWind(ScriptAccessory a,uint source,Danger wind)
        {
            string key="Wind"+source+"_";
            a.Method.RemoveDraw("^FA_Alo_"+key);
            Vector3 center=At(wind.Center,-10);
            Vector4 previewColor=new(1,0.42f,0.05f,0.22f);
            var strip=a.GetDrawPropertiesEdit(key+"Path",center,new(WindRadius*2,WindLead),0,850,previewColor);
            strip.FixRotation=true;
            strip.Rotation=wind.Rotation;
            strip.Wave=false;
            a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Rect,strip);
            var tip=a.GetDrawPropertiesEdit(key+"End",At(wind.Center+wind.Forward*WindLead,-10),
                new(WindRadius),0,850,previewColor);
            tip.Wave=false;
            a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Circle,tip);
            var circle=a.GetDrawPropertiesEdit(key+"Actual",center,new(WindRadius),0,850,a.Data.DefaultDangerColor);
            circle.Wave=false;
            a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Circle,circle);
        }


        internal readonly record struct Danger(uint Id,Vector2 Center,float Rotation,long Until,uint Target=0)
        {
            internal bool Wind => Id is 35776 or 35791;
            internal bool Stack => Id is 35940 or 35788;
            internal Vector2 Forward => new(MathF.Sin(Rotation),MathF.Cos(Rotation));
            internal bool Safe(Vector2 p)
            {
                var v=p-Center;
                float r=v.Length(),front=Vector2.Dot(v,Forward);
                float side=Math.Abs(v.X*Forward.Y-v.Y*Forward.X);
                return Id switch
                {
                    // 转弯时额外防守当前中心四周，不只看正前方。
                    35776 or 35791 => r>=8.25f &&
                        (v-Forward*Math.Clamp(front,0,WindLead)).LengthSquared()>=WindClearance*WindClearance,
                    35768 or 35785 => r>=4.85f,
                    35940 or 35788 => r<=5.75f,
                    // 前刀期间同时预留反向后刀。实际后刀的读条朝向已经翻转。
                    35769 or 35786 => (r>=9.8f || side-front>=1.15f) &&
                        (r>=6.8f || side*0.5f+front*0.8660254f>=0.8f),
                    35770 or 35787 => r>=6.8f || side*0.5f-front*0.8660254f>=0.8f,
                    35773 or 35915 => front<=-0.8f || front>=15.8f || side>=3.8f,
                    35775 or 35790 => r>=8.85f,
                    35774 or 35789 => r<=7.15f,
                    _ => false
                };
            }
        }
        private readonly Dictionary<(uint Source,uint Skill),Danger> hazards=new();
        internal static Vector2? TrashPoint(Vector2 here,Danger[] active,Vector2[] idle,
            Vector2 focus,float reach,bool returnToRange=false,Vector2? tank=null,float clearance=0)
        {
            bool follow=tank.HasValue && clearance==0;
            float Gap(Vector2 p) => tank.HasValue ? Vector2.Distance(p,tank.Value) : 0;
            bool Safe(Vector2 p)
            {
                if (clearance>0 && Gap(p)<clearance) return false;
                // 场边已有的合法站位不为余量单独移动，所有新落点必须通过加宽后的地形检查。
                if (p!=here && !BeachLanding(p)) return false;
                if (p==here && BeachRocks.Any(rock=>rock.Contains(p,0))) return false;
                foreach (var h in active) if (!h.Safe(p)) return false;
                foreach (var q in idle)
                    if (Vector2.DistanceSquared(p,q)<Math.Min(13*13,Vector2.DistanceSquared(here,q))) return false;
                return true;
            }
            float Range(Vector2 p) => Math.Max(0,Vector2.Distance(p,focus)-reach);
            if (!(Math.Abs(here.X)<=20 && here.Y>=69 && here.Y<=131)) return null;
            bool safeHere=Safe(here);
            bool regroup=follow && Gap(here)>4.5f;
            bool restore=returnToRange && Range(here)>0.4f;
            if (safeHere && !regroup && !restore) return null;
            Vector2? best=null;
            float cost=float.MaxValue;
            for (int x=-37;x<=37;x++)
            for (int z=144;z<=256;z++)
            {
                var p=new Vector2(x*0.5f,z*0.5f);
                float distance=Vector2.Distance(p,here);
                if (p==here || distance>23 || !Safe(p)) continue;
                // 有安全近战点就先保近战。跟随留出缓冲，避免坦克微调时不断重传。
                float range=Range(p);
                float score=distance+4*range+(range>0.4f?100:0);
                if (follow) score+=2.5f*Math.Max(0,Gap(p)-1.5f);
                foreach (var h in active)
                    if (h.Wind)
                    {
                        // 硬约束只看下一小段。再惩罚即将被风圈追上的点，优先一次横移脱离路径。
                        var dir=h.Forward;
                        var offset=p-h.Center;
                        float ahead=Math.Clamp(Vector2.Dot(offset,dir),0,9);
                        score+=Math.Max(0,9.25f-(offset-ahead*dir).Length())*4;
                    }
                    else if (h.Stack) score+=Vector2.Distance(p,h.Center)*1.2f;
                if (score<cost) { cost=score; best=p; }
            }
            if (safeHere && best is Vector2 goal)
            {
                bool restored=restore && Range(goal)<=0.4f;
                if (!restored && (!regroup || Gap(goal)>Gap(here)-1.5f || Range(goal)>Math.Max(0.4f,Range(here)))) return null;
            }
            return best;
        }
        private const int WindLifetime=1150;
        // 四个源的同轮读条有时分帧抵达。短暂等待补齐，避免拿新旧两帧混算或连续发两次 TP。
        internal static bool WaitingForWind(Danger[] active,long now)
        {
            int fresh=0;
            foreach (var h in active)
                if (h.Wind && now-(h.Until-WindLifetime)<120) fresh++;
            return fresh is >0 and <4;
        }
        private const string BeachSkills="ActionId:regex:^(35768|35769|35770|35773|35774|35775|35776|35785|35786|35787|35788|35789|35790|35791|35915|35940)$";
        [ScriptMethod(name:"海岸 · 风圈、螺旋尾、分摊、蟹刀与水炮",eventType:EventTypeEnum.StartCasting,
            eventCondition:[BeachSkills],userControl:false)]
        public void BeachCast(Event e,ScriptAccessory a)
        {
            uint id=e.GetActionId(),source=e.GetSourceId();
            Vector3 pos=e.GetSourcePosition(), effect=e.GetEffectPosition();
            float angle=e.GetSourceRotation();
            if (source==0 || Area(pos)!=1 || !float.IsFinite(angle) || Math.Abs(angle)>3.2f) return;
            bool tail=id is 35768 or 35785, wind=id is 35776 or 35791, back=id is 35770 or 35787;
            if (tail && Area(effect)!=1) return;
            Vector3 center=tail || e.GetTargetId()==source && Area(effect)==1 ? effect : pos;
            int length=wind?WindLifetime:back?1650:5150;
            long now=Environment.TickCount64;
            var h=new Danger(id,XZ(center),angle,now+length,e.GetTargetId());
            if (ShowAreas)
            {
                DrawBeachRocks(a,now);
                if (wind) DrawWind(a,source,h);
            }
            if (ShowAreas && !wind)
            {
                bool cone=back || id is 35769 or 35786;
                bool rect=id is 35773 or 35915, ring=id is 35774 or 35789;
                float size=back?6:tail?4:cone?9:ring?60:8;
                var d=a.GetDrawPropertiesEdit("Beach"+source+"_"+id,h.Stack?(object)h.Target:cone||rect?source:center,
                    rect?new(6,15):new(size),0,length,h.Stack?a.Data.DefaultSafeColor:a.Data.DefaultDangerColor);
                if (cone) d.Radian=back?2*MathF.PI/3:MathF.PI/2;
                if (ring) { d.Radian=2*MathF.PI; d.InnerScale=new(8); }
                a.Method.SendDraw(DrawModeEnum.Default,rect?DrawTypeEnum.Rect:cone?DrawTypeEnum.Fan:
                    ring?DrawTypeEnum.Donut:DrawTypeEnum.Circle,d);
            }
            if (!HandleTrash) return;
            lock (_lock)
            {
                if (back && hazards.Remove((source,id==35770?35769u:35786u),out var front))
                    h=h with { Rotation=front.Rotation+MathF.PI };
                hazards[(source,id)]=h;
                QueueTrash(a,wind?25:80);
            }
        }
        [ScriptMethod(name:"海岸 · 伤害确认",eventType:EventTypeEnum.ActionEffect,eventCondition:[BeachSkills],userControl:false)]
        public void BeachHit(Event e,ScriptAccessory a)
        {
            uint id=e.GetActionId(),source=e.GetSourceId();
            if (id is 35776 or 35791) return;
            a.Method.RemoveDraw("^FA_Alo_Beach"+source+"_"+id+"$");
            lock (_lock)
            {
                if (!hazards.Remove((source,id),out var old)) return;
                // 蟹刀约 2 秒后反向起读。保留两面约束，防止风圈把人赶进后刀。
                if (id is 35769 or 35786)
                    hazards[(source,id)]=old with { Until=Environment.TickCount64+3800 };
                else hazards[(source,id)]=old with { Until=Environment.TickCount64+SettleMs };
                QueueTrash(a,SettleMs+10);
            }
        }
        private long tankDangerUntil;
        private float tankClearance;
        // 海岸已知的三连、DoT、交叉攻击和水球喷射都是单体。螃蟹分摊另由 Danger 处理。
        internal static bool SingleOrStack(uint skill) => skill is 35950 or 35783 or 35939 or 35784 or
            35771 or 35919 or 35941 or 35793 or 35940 or 35788;
        internal static float TankCircle(int castType,float radius) =>
            castType is 2 or 5 && radius>0 ? radius+1 : 0;

        private bool CanFollowTank(IGameObject[] mobs,uint tankId,long now)
        {
            if (now>=tankDangerUntil) tankClearance=0;
            foreach (var mob in mobs)
            {
                if (mob is not IBattleChara { IsCasting:true } caster || caster.CastTargetObjectId!=tankId ||
                    SingleOrStack(caster.CastActionId)) continue;
                // 未识别的对坦读条先停跟。只有技能表确认的目标圆才按实际半径避让。
                tankDangerUntil=now+550;
                try
                {
                    var service=typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service");
                    if (service?.GetProperty("DataManager",BindingFlags.Static|BindingFlags.Public)?.GetValue(null)
                        is Dalamud.Plugin.Services.IDataManager data &&
                        data.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(caster.CastActionId,out var row))
                        tankClearance=Math.Max(tankClearance,TankCircle(row.CastType,row.EffectRange));
                }
                catch (Exception) { return false; } // 表不可用时停跟，继续处理已知危险区。
            }
            return now>=tankDangerUntil;
        }

        private void QueueTrash(ScriptAccessory a,int delay)
        {
            int ticket=++trashTicket;
            Later(a,delay,()=>{
                lock (_lock)
                {
                    if (ticket!=trashTicket || !HandleTrash || !ReadyForGuide(a,true,out var me) || Area(me.Position)!=1) return;
                    long now=Environment.TickCount64;
                    foreach (var key in hazards.Where(kv=>kv.Value.Until<now).Select(kv=>kv.Key).ToArray()) hazards.Remove(key);
                    var here=XZ(me.Position);
                    var all=a.Data.Objects.Where(o=>o.DataId is (>=16584 and <=16589 or >=16594 and <=16599) &&
                        !o.IsDead && Area(o.Position)==1).ToArray();
                    var focus=all.Where(Alive).OrderByDescending(o=>o.EntityId==me.TargetObjectId)
                        .ThenBy(o=>Vector2.DistanceSquared(here,XZ(o.Position))).FirstOrDefault();
                    // 读条空档也要能跟上坦克。死亡、脱战和切图由 session 取消后续轮询。
                    var active=hazards.Values.ToArray();
                    if (WaitingForWind(active,now)) { QueueTrash(a,35); return; }
                    if (!Alive(me) || focus==null)
                    {
                        var winds=active.Where(h=>h.Wind).ToArray();
                        if (winds.Length>0)
                        {
                            var goal=TrashPoint(here,winds,all.Where(o=>!Alive(o)).Select(o=>XZ(o.Position)).ToArray(),here,25);
                            if (goal.HasValue) Guide(a,At(goal.Value,me.Position.Y),850,true);
                        }
                        if (winds.Length>0 || Alive(me)) QueueTrash(a,200);
                        return;
                    }
                    QueueTrash(a,hazards.Count>0?280:400);
                    for (int i=0;i<active.Length;i++)
                    {
                        var h=active[i];
                        if (!h.Stack) continue;
                        var target=a.Data.Objects.SearchByEntityId(h.Target);
                        if (target==null || target.IsDead || !a.Data.PartyList.Contains(h.Target) || Area(target.Position)!=1) return;
                        active[i]=h with { Center=XZ(target.Position) };
                    }
                    var idle=all.Where(o=>!Alive(o)).Select(o=>XZ(o.Position)).ToArray();
                    float reach=focus.HitboxRadius+(Melee(me.ClassJob.RowId)?2.45f:24.5f);
                    Vector2? tank=null;
                    float clearance=0;
                    if (!Tank(me.ClassJob.RowId))
                    {
                        var mt=a.GetPartyEntities().FirstOrDefault(p=>Tank(p.ClassJob.RowId) && Alive(p) && Area(p.Position)==1);
                        if (mt!=null)
                        {
                            bool allowed=CanFollowTank(all,mt.EntityId,now);
                            clearance=tankClearance;
                            if (clearance>0 || FollowTank && allowed) tank=XZ(mt.Position);
                        }
                    }
                    Vector2 center=XZ(focus.Position);
                    bool restore=KeepUptime && (now>=tankDangerUntil || clearance>0);
                    var point=TrashPoint(here,active,idle,center,reach,restore,tank,clearance);
                    if (point.HasValue && Vector2.Distance(here,point.Value)>0.1f)
                        Guide(a,At(point.Value,me.Position.Y),1100);
                }
            });
        }

        //第一组小怪水球喷射35941(4.7s)击退方向提示
        //绘制思路,起点为targetPosition,终点为boss,旋转Pi,限制宽度1，限制长度7
        [ScriptMethod(name: "小怪 1 击退点名 Mob 1 Hydro Shot Repulse Direction Draw", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35941|35793)$"])]
        public void Mob1_HydroShotRepulseDirectionDraw(Event @event, ScriptAccessory accessory)
        {
            //accessory.Log.Debug($"Actived! => Mob 1 Hydro Shot Repulse Direction Draw");
            DrawPropertiesEdit propDisplacement = accessory.GetDrawPropertiesEdit(@event.GetTargetId(),new(1, 7),4500,false);
            propDisplacement.TargetPosition = @event.GetSourcePosition();
            propDisplacement.Rotation = MathF.PI;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, propDisplacement);
            
        }
        #endregion

        #region Boss1
        //BOSS模型移除，通常用于初始化信息
        [ScriptMethod(name: "Boss RemoveCombatant", eventType: EventTypeEnum.RemoveCombatant, eventCondition: ["DataId:regex:^(16540|16547|16446|16604|16477|16485)$"], userControl: false)]
        public async void BossCombatantInitialize(Event @event, ScriptAccessory accessory)
        {
            if (IsInSuppress(2000, nameof(BossCombatantInitialize))){
                return;
            };
            accessory.Log.Debug($"Actived! => Boss RemoveCombatant Initialize");
            //由于Init方法中有清除时间戳记录的操作,延迟1秒,确保其他的同时触发方法被排除
            if (!await DelayMillisecond(1000)) Init(accessory);
        }

        /*如何计算BOSS1第一次水晶的安全区;
        请注意,狒狒中的坐标表述为(a,b,c),其中b为z轴坐标,a为x轴,c为y轴;
        设Boss场地中心为原点O,靠近场地中心的水晶所在的坐标为P0(x,y);
        实际测试中，原点O在游戏内的坐标就是(0,0,0),x和y的绝对值是5;
        四个基础点位为P1(3x,3y),P2(3x,-y),P3(-x,-y),P4(-x,3y);
        根据水晶的模型，分为竖向增量(距离2y),增量符号为(int)Math.Round(-y/Math.Abs(y));
        或者横向增量(距离2x),增量符号为(int)Math.Round(-x/Math.Abs(x));
        增量后的点需要具备以下特点:1,离P0点的距离相对比增量前更远;2,横坐标相对原点O不大于3.5x,纵坐标相对于原点不大于3.5y;
        游戏内的思路:
        水晶刷新在地面时会释放无读条技能 衝擊35498,日志行中的SourcePosition为水晶的落点,当水晶落点横纵坐标绝对值都小于6,即判定该水晶为基准水晶;
        */
        [ScriptMethod(name: "Boss 1 水晶安全区 Boss 1 Spring Crystals Safe Zone Draw", eventType: EventTypeEnum.ActionEffect, eventCondition: ["ActionId:regex:^(35498|35546)$"])]
        public void Boss1_FirstSpringCrystalsSafeZoneDraw(Event @event, ScriptAccessory accessory)
        {
            var safePoints=CrystalCells(XZ(@event.GetSourcePosition()),Math.Abs(@event.GetSourceRotation())>1);
            if (safePoints.Length!=4) return;
            boss1_springCrystalsSafePoints.Clear();
            boss1_springCrystalsSafePoints.AddRange(safePoints);
            for (int i = 0; i < safePoints.Length; i++)
            {
                DrawPropertiesEdit propRect = accessory.GetDrawPropertiesEdit(
                    new Vector3(safePoints[i].X,@event.GetSourcePosition().Y,safePoints[i].Y)
                    ,new(10,10),31000,true);
                propRect.Offset = new(0, 0, 5);
                propRect.Delay = 2000;
                propRect.Color = accessory.Data.DefaultSafeColor.WithW(0.4f);
                if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, propRect);
            };
        }

        internal static Vector2[] CrystalCells(Vector2 center,bool vertical)
        {
            if (!(Math.Abs(Math.Abs(center.X)-5)<1 && Math.Abs(Math.Abs(center.Y)-5)<1)) return [];
            int sign=Math.Sign(vertical?center.Y:center.X);
            Vector2 Cell(int x,int z) => vertical?new(z,x*sign):new(x*sign,z);
            return [Cell(15,15),Cell(15,-15),Cell(-5,15),Cell(-5,-15)];
        }

        // 按已防击退计算，玩家直达水晶移动后的格子。队序优先级 MT、D2、D1、H1。
        internal static Vector3[] CrystalGoals(Vector2[] cells,(Vector2 Pos,bool Vertical)[] crystals,
            int[] bubbles,int[] marks,Boss1_WalkthroughEnum strategy)
        {
            if (cells.Length!=4 || crystals.Length!=4 || bubbles.Length!=2 || marks.Length is not (0 or 2) ||
                bubbles.Distinct().Count()!=2 || marks.Distinct().Count()!=marks.Length ||
                bubbles.Concat(marks).Any(i=>i is <0 or >3)) return [];
            int Quadrant(Vector2 p) => (p.X>0?1:0)+(p.Y>0?2:0);
            if (crystals.Any(c=>!float.IsFinite(c.Pos.X) || !float.IsFinite(c.Pos.Y)) ||
                cells.Select(Quadrant).Distinct().Count()!=4 || crystals.Select(c=>Quadrant(c.Pos)).Distinct().Count()!=4 ||
                crystals.Count(c=>c.Vertical)!=2) return [];
            int[] order=[0,3,2,1];
            var goals=new Vector3[4];
            bool stack=marks.Length==2;
            // 分摊在一麻，两个点名必须分开。分散时止步去二麻，泡泡去另外两格。
            int[] group=stack?marks:bubbles;
            foreach(bool first in new[]{true,false})
            {
                var roles=order.Where(i=>group.Contains(i)==first).ToArray();
                bool vertical=!stack && !first;
                var choices=cells.Where(p=>crystals.Any(c=>Quadrant(c.Pos)==Quadrant(p) && c.Vertical==vertical));
                bool north=strategy==Boss1_WalkthroughEnum.NanBeiFa ||
                    !stack && first && strategy==Boss1_WalkthroughEnum.RongHeFa;
                var pair=choices.OrderBy(p=>north?p.Y:p.X+p.Y).ThenBy(p=>p.X).ToArray();
                if (pair.Length!=2) return [];
                for (int k=0;k<2;k++) goals[roles[k]]=At(pair[k],0);
            }
            return goals;
        }

        [ScriptMethod(name: "Boss 1 水晶指路(默认融合法) Boss 1 Spring Crystals Guide", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:35505"])]
        public void Boss1_FirstSpringCrystalsGuide(Event e, ScriptAccessory a)
        {
            if (!FourRoles(a)) return;
            int[] Roles(uint status) => a.whoGetStatusInParty(status).Select(id=>a.GetIndexInParty(id)).ToArray();
            var bubbles=Roles(3743);
            var fetters=Roles(3788);
            var marks=Roles(3747);
            if (fetters.Length!=2 || bubbles.Union(fetters).Count()!=4 ||
                Roles(3748).Length!=(marks.Length==0?4:0)) return;
            var crystals=a.Data.Objects.Where(o=>o.DataId is 16542 or 16549)
                .Select(o=>(XZ(o.Position),Math.Abs(o.Rotation)>1)).ToArray();
            var goals=CrystalGoals(boss1_springCrystalsSafePoints.ToArray(),crystals,bubbles,marks,Boss1_Walkthrough);
            if (goals.Length!=4 || IsInSuppress(2000,nameof(Boss1_FirstSpringCrystalsGuide))) return;
            StartWhale(a,Phase.Crystal,[goals[a.GetMyIndex()]]);
        }


        //为吹气泡机制判断泡泡类型,同时画半圆
        [ScriptMethod(name: "Boss 1 小泡泡 Boss 1 Blowing Bubbles Type", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16544|16551)$"], userControl: false)]
        public async void Boss1_BlowingBubblesType(Event @event, ScriptAccessory accessory)
        {
            //如果出现(-20,0,-17.5)的泡泡，则为顺时针
            Vector3 bubblePos = @event.GetSourcePosition();
            lock (_lock){
                if (Math.Abs(bubblePos.X+20)<0.2f && Math.Abs(Math.Abs(bubblePos.Z)-17.5f)<0.2f)
                {
                    boss1_bubbleIsClockwise=bubblePos.Z<0;
                    bubbleDirections |= boss1_bubbleIsClockwise ? 1 : 2;
                }
            }
        }

        [ScriptMethod(name: "Boss 1 小泡泡危险区 Boss 1 Blowing Bubbles Dangerous Zone", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16544|16551)$"])]
        public async void Boss1_BlowingBubblesDangerousZone(Event @event, ScriptAccessory accessory)
        {
            /*
            不知道为何，有时候Owner属性不生效，半圆会刷新在坐标(0,0,0)的位置
            猜测可能是刚添加的实体并未同步到Objects中
            2025.2.16尝试
            增加延迟
            2025.2.20
            增加延迟2无效
            */
            DrawPropertiesEdit propFan = accessory.GetDrawPropertiesEdit(@event.GetSourceId(),new(2.55f),16000,false);
            propFan.Offset = new(0, 0, -1.3f);
            propFan.Radian = MathF.PI;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Fan, propFan);

            DrawPropertiesEdit propDisplacement = accessory.GetDrawPropertiesEdit(propFan.Owner,new(2, 2.3f),propFan.DestoryAt,false);
            propDisplacement.Offset = new(0, 0, -1.3f);
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, propDisplacement);
        }
        
        /*
        吹气泡+分摊分散指路
        吹气泡有两种情况， 通过检查最靠近右下角(20,0,20)的泡泡. 如果x<z, 则为逆时针路线. 如果x>z则为顺时针路线
        每个人的起点为每个四分之一场地, 靠近场中的点
        三个水圈(直径10),第三个水圈放下时buff1触发; 短暂延迟后下一组的第一个水圈,在放下第二个水圈的同时,buff2触发
        Boss1在完成分摊分散buff赋予+召唤泡泡后, boss本体会开始读条水化爆弹35536(1.9s), 以该读条作为吹气泡+分摊分散指路的开始点
        */
        [ScriptMethod(name: "Boss 1 小泡泡+分摊分散指路 Boss 1 Blowing Bubbles Guide", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35536|35489)$"])]
        public void Boss1_BlowingBubblesGuide(Event @event, ScriptAccessory accessory)
        {
            if (!FourRoles(accessory) || bubbleDirections is not (1 or 2) || IsInSuppress(60000, nameof(Boss1_BlowingBubblesGuide)))
            {
                return;
            }
            var marked=accessory.whoGetStatusInParty(3747);
            var spread=accessory.whoGetStatusInParty(3748);
            if (marked.Count!=2 || spread.Count==0) return;
            float t1=accessory.GetStatusInfo(marked[0],3747)?.RemainingTime ?? 0;
            float t2=accessory.GetStatusInfo(spread[0],3748)?.RemainingTime ?? 0;
            if (!(t1>0 && t2>0 && Math.Abs(t1-t2)>1)) return;
            int slot=AssignedSlot(accessory.GetMyIndex(),accessory.GetIndexInParty(marked[0]),accessory.GetIndexInParty(marked[1]));
            if (slot<0) return;
            StartWhale(accessory,Phase.Puddles,PoolRoute(slot,boss1_bubbleIsClockwise,t1<t2),t1<t2);
        }

        // 两个分摊点在同组时只交换 D1、D2。优先级来自可达鸭队序。
        internal static int AssignedSlot(int me,int a,int b)
        {
            if (me is <0 or >3 || a is <0 or >3 || b is <0 or >3 || a==b) return -1;
            return a+b==3 && me>=2 ? 5-me : me;
        }
        internal static Vector3[] PoolRoute(int slot,bool clockwise,bool stackFirst)
        {
            if (slot is <0 or >3) return [];
            bool west=slot is 0 or 3;
            float angle=(slot-2)*MathF.PI/2;
            Vector3 Rot(float x,float z) => At(Util.RotatePoint(new Vector2(x,z),angle),0);
            Vector3 Side(float x,float z) => clockwise?Rot(x,z):Rot(z,x);
            // 首圈在四象限，第二圈直接落中间。第三圈才去外侧处理第一次点名。
            // 第四圈分开引，绕开穿过中心的泡泡。第五圈分摊回近战，分散保持四人间距。
            var third=stackFirst ? (west?new Vector3(-15,0,-15):new Vector3(15,0,15)) : Rot(15,15);
            Vector3 fifth=stackFirst ? Side(2,13) : new(west?-4.25f:4.25f,0,0);
            return [Rot(5,5),Vector3.Zero,third,Side(8.5f,12.5f),fifth];
        }

        [ScriptMethod(name: "Boss 1 水墙 Boss 1 Twintides Bubble Type", eventType: EventTypeEnum.ObjectChanged, eventCondition: ["DataId:2013494", "Operate:Add"], userControl: false)]
        public void Boss1_TwintidesBubbleType(Event @event, ScriptAccessory accessory)
        {
            Vector3 bubblePos = @event.GetSourcePosition();
            if (((Math.Abs(bubblePos.Z - (-20)) < 0.1) && Math.Abs(Math.Abs(bubblePos.X) - 5) < 0.1)
                ||((Math.Abs(bubblePos.X - (-20)) < 0.1) && Math.Abs(Math.Abs(bubblePos.Z) - 5) < 0.1))
            {
                long now=Environment.TickCount64;
                lock (_lock)
                {
                    if (wallFirst==0 || now-wallFirst>7000)
                    {
                        wallFirst=now;
                        firstWallPosition=bubblePos;
                        boss1_twintidesBubbleType=default;
                    }
                    else if (now-wallFirst is >1800 and <4800 &&
                             Math.Abs(Vector2.Distance(XZ(firstWallPosition),XZ(bubblePos))-10)<0.25f)
                        boss1_twintidesBubbleType=bubblePos;
                }
            }
        }
        //为钢铁月环标记水墙的危险区
        [ScriptMethod(name: "Boss 1 钢铁月环水墙危险区 Boss 1 Twintides Bubble Dangerous Zone", eventType: EventTypeEnum.ObjectChanged, eventCondition: ["DataId:2013494", "Operate:Add"])]
        public async void Boss1_TwintidesBubbleDangerousZone(Event @event, ScriptAccessory accessory)
        {
            DrawPropertiesEdit propRect = accessory.GetDrawPropertiesEdit(@event.GetSourceId(),new(10, 20),5650,false);
            propRect.Delay = 4000 + 1400;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, propRect);
            // accessory.Log.Debug($"Actived! => Boss 1 Twintides Bubble Type");
        }


        // 钢铁和月环两端分别留出半径余量。首段与水墙均结算后一次换边。
        internal static Vector3[] TideRoute(bool vertical,bool leftFirst,bool receding,bool north)
        {
            float sign=north?-1:1, x=leftFirst?-2:2;
            Vector3 Point(float dx,float dz) => vertical ? new(sign*dx,0,sign*dz) : new(sign*dz,0,-sign*dx);
            return [Point(x,receding?15.5f:5),Point(-x,receding?5:15.5f)];
        }

        [ScriptMethod(name: "Boss 1 钢铁月环指路 Boss 1 Twintides Guide", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35532|35534|35559|35561)$"])]
        public void Boss1_TwintidesGuide(Event @event, ScriptAccessory accessory)
        {
            accessory.Log.Debug($"Actived! => Boss 1 Twintides Guide");

            if (!FourRoles(accessory) || boss1_twintidesBubbleType==default ||
                Environment.TickCount64-wallFirst>9500 || accessory.whoGetStatusInParty(3747).Count!=2 ||
                IsInSuppress(3000,nameof(Boss1_TwintidesGuide))) return;
            //是先钢铁吗
            int recedingTwintidesActionId1 = 35532;
            int recedingTwintidesActionId2 = 35559;
            bool isRecedingTwintides = (@event.GetActionId() == recedingTwintidesActionId1) || (@event.GetActionId() == recedingTwintidesActionId2);


            //判断水墙类型+哪一侧先
            bool isVerticalWater = Math.Abs(boss1_twintidesBubbleType.Z - (-20)) < 0.1 ;
            bool isNorth_leftWaterFirst = isVerticalWater ? boss1_twintidesBubbleType.X > 4 : boss1_twintidesBubbleType.Z < -4;

            //分摊DebuffId
            uint hydrofallDebuffId = 3747;


            int[] roleMarkPriority = new int[] { (int)RoleMarkEnum.MT, (int)RoleMarkEnum.D2, (int)RoleMarkEnum.D1, (int)RoleMarkEnum.H1 };
            //1,确定自己应该去A还是去C
            //2,确定起始点的横坐标
            //3,确定起始点的纵坐标绝对值为 15或者5

            //我是分摊点名
            bool isMeGoToNorth = false;
            bool isMeGetHydrofallDebuff = accessory.isMeGetStatus(hydrofallDebuffId);
            uint anotherOneId = 0;

            List<uint> players = isMeGetHydrofallDebuff 
                                    ?accessory.whoGetStatusInPartyWithoutMe(hydrofallDebuffId)
                                    :accessory.whoNotGetStatusInPartyWithoutMe(hydrofallDebuffId);

            anotherOneId = players.Count > 0 ? players[0] : anotherOneId;
        
            isMeGoToNorth = Array.IndexOf(roleMarkPriority, accessory.GetMyIndex())
                            < (anotherOneId == 0 ? 2 : Array.IndexOf(roleMarkPriority,accessory.GetIndexInParty(anotherOneId)));



            if (anotherOneId==0) return;
            StartWhale(accessory,Phase.Tides,TideRoute(isVerticalWater,isNorth_leftWaterFirst,isRecedingTwintides,isMeGoToNorth),opener:@event.GetActionId());

            //画危险区
            DrawPropertiesEdit dpCircle = accessory.GetDrawPropertiesEdit(@event.GetSourceId(), new (14f), 1000, false);
            DrawPropertiesEdit dpDonut = accessory.GetDrawPropertiesEdit(@event.GetSourceId(), new (30f), 1000, false);
            dpDonut.InnerScale = new (8f);
            dpDonut.Radian = 2 * MathF.PI;
            if(isRecedingTwintides){
                //先钢铁
                dpCircle.DestoryAt = 5050;
                dpDonut.Delay = 5000;
                dpDonut.DestoryAt = 3100;
            }else{
                //先月环
                dpDonut.DestoryAt = 5050;
                dpCircle.Delay = 5000;
                dpCircle.DestoryAt = 3100;
            }
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Circle, dpCircle);
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Donut, dpDonut);


            accessory.Log.Debug($"Boss 1 Twintides Guide : my order number in party => {1 + accessory.GetMyIndex()}");
            accessory.Log.Debug($"Boss 1 Twintides Guide : isRecedingTwintides => {isRecedingTwintides}");
            accessory.Log.Debug($"Boss 1 Twintides Guide : isNorth_leftWaterFirst => {isNorth_leftWaterFirst}");
            accessory.Log.Debug($"Boss 1 Twintides Guide : isMeGoToNorth => {isMeGoToNorth}");
            accessory.Log.Debug($"Boss 1 Twintides Guide : isMeGetHydrofallDebuff => {isMeGetHydrofallDebuff}");
        }


        /*
        第二次涌水水晶+小怪引导
        BOSS1在召唤了水晶+小怪后，会读条捕食气泡网35525(3.8s) 该读条特殊与前两次捕食气泡网不同ID ，在短暂的延迟后，赋予场上两名玩家和两个小怪 泡泡debuff
        按照优先级，止步debuff玩家引导泡泡小怪，泡泡debuff玩家引导无buff小怪
        (或者使用咆哮35524作为开始标记)
        */
        [ScriptMethod(name: "Boss 1 小怪面向引导 Boss 1 Mob Guide", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35525|35575)$"])]
        public async void Boss1_MobGuide(Event @event, ScriptAccessory accessory)
        {
            //Boss1整个战斗会多次读条捕食气泡网，需要做标识
            //++boss1_bubbleNetCastingCount != 2 || 
            if(await DelayMillisecond(5500+500)){
                //短暂延迟,确保debuff被赋予完成
                //2025.2.8 延长到6000,5500太极限了，有时候小怪还没完成buff数据的更新
                return;
            }
            if (!FourRoles(accessory)) return;
            boss1_phaseAfterMob = true;
            accessory.Log.Debug($"Actived! => Boss 1 Mob Guide");

            uint bubbleDebuffId = 3743;
            uint fetterDebuffId = 3788;
            int[] roleMarkPriority = new int[] { (int)RoleMarkEnum.MT, (int)RoleMarkEnum.H1, (int)RoleMarkEnum.D1, (int)RoleMarkEnum.D2 };


            //1.查找自身debuff情况并比对优先级高低
            bool isMeGetBubbleDebuff = accessory.isMeGetStatus(bubbleDebuffId);
            bool isMeGetFetterDebuff = accessory.isMeGetStatus(fetterDebuffId);
            uint myDebuffId = isMeGetBubbleDebuff ? bubbleDebuffId : (isMeGetFetterDebuff ? fetterDebuffId : 0);


            List<uint> players = new List<uint>();
            if(myDebuffId == 0){
                players = accessory.whoNotGetStatusInPartyWithoutMe(bubbleDebuffId).Intersect(
                    accessory.whoNotGetStatusInPartyWithoutMe(fetterDebuffId)).ToList();
            }else{
                players = accessory.whoGetStatusInPartyWithoutMe(myDebuffId);
            }
            uint anotherOneId = players.Count > 0 ? players[0] : 0 ;
            int myPriority = Array.IndexOf(roleMarkPriority, accessory.GetMyIndex());
            bool isMeFirst = (anotherOneId != 0)
                                ? myPriority < Array.IndexOf(roleMarkPriority, accessory.GetIndexInParty(anotherOneId))
                                : false;

            //2.查找小怪的debuff情况 , 根据旋转角度排序, - 0.5 π 为第一个 小怪DataId为16545,小怪身上的泡泡DebuffId为3745
            uint mobDataId1 = 16545;
            uint mobDataId2 = 16552;
            uint bubbleDebuffIdOnMob = 3745;
            IEnumerable<IGameObject> _mobs1 = accessory.GetEntitiesByDataId(mobDataId1);
            IEnumerable<IGameObject> _mobs2 = accessory.GetEntitiesByDataId(mobDataId2);
            IEnumerable<IGameObject> mobs = _mobs1.Union(_mobs2);
            List<uint> mobIdsGetbubbleDebuff = accessory.whoGetStatus(bubbleDebuffIdOnMob);
            IEnumerable<IGameObject> mobsGetbubbleDebuff = mobs.Where(obj => obj is IGameObject gameObject && mobIdsGetbubbleDebuff.Contains(gameObject.EntityId));

            List<Vector3> mobsIndex = myDebuffId == bubbleDebuffId 
                                        ? mobs.Except(mobsGetbubbleDebuff).Select(obj => (obj?.Position) ?? new (0,1,0)).ToList()
                                        : mobsGetbubbleDebuff.Select(obj => (obj?.Position) ?? new (0,1,0)).ToList();
            mobsIndex = mobsIndex.OrderBy(v3 =>
                {
                    float angle = MathF.Atan2(v3.Z, v3.X) + 0.6f * MathF.PI;
                    return angle < 0 ? angle + 2 * MathF.PI : angle;
                }  
            ).ToList();
            //3.确定自己要引导哪个小怪，获得该先去哪个数字点处理分散
            accessory.Log.Debug($"Boss 1 Mob Guide : mobsIndex.Count => {mobsIndex.Count}");
            if (mobsIndex.Count!=2 || mobs.Count()!=4 || myDebuffId==0 || anotherOneId==0) return;
            Vector3 myMob = mobsIndex.Count > 0 
                            ? (isMeFirst ? mobsIndex[0] : mobsIndex[mobsIndex.Count -1])
                            : new (0,0,0) ;

            //4.查找水晶位置，计算安全区类型
            //以rad = 0 的位置作为安全点模板
            Vector2 startPoint_template = new (10,10);
            //安全区标记 0,未检测到; 1左右，2上下,4四角
            int safeZoneType = 0;
            //水晶模型ID
            uint springCrystalDataId1 = 16542;
            uint springCrystalDataId2 = 16549;
            IEnumerable<IGameObject> _crystalList1 = accessory.GetEntitiesByDataId(springCrystalDataId1)
                                                .Where(obj => obj is IGameObject gameObject && gameObject.Position.X > 0 && gameObject.Position.Z < 0);
            IEnumerable<IGameObject> _crystalList2 = accessory.GetEntitiesByDataId(springCrystalDataId2)
                                                .Where(obj => obj is IGameObject gameObject && gameObject.Position.X > 0 && gameObject.Position.Z < 0);
                                                
                                                
            List<IGameObject> crystalList = _crystalList1.Union(_crystalList2).ToList();
            if(crystalList.Count > 0)
            {
                if(Math.Abs(crystalList[0].Rotation) > 1 )
                {
                    //右上角水晶为竖水晶,左右安全区
                    startPoint_template = new (11f, 9f);
                    safeZoneType = 1;
                }
                else
                {
                    //右上角水晶为横水晶
                    //横坐标<10 四角安全区;否则上下安全区
                    startPoint_template = crystalList[0].Position.X < 10 ? new (11f, 11f) : new (9f, 11f);
                    safeZoneType = crystalList[0].Position.X < 10 ? 4 : 2;
                }
            }

            Vector2 myStartPoint = startPoint_template;
            if(myMob.X < - 5)
            {
                myStartPoint  = Util.RotatePoint(startPoint_template, Math.PI);
            }
            else if(myMob.X < 5 && myMob.X >-5)
            {
                myStartPoint = myMob.Z > 0 ? Util.AxisymmetricPoint(startPoint_template,0.5 * Math.PI) : Util.AxisymmetricPoint(startPoint_template,0);
            }
            if (safeZoneType==0) return;
            StartWhale(accessory,Phase.Bait,[At(myStartPoint,myMob.Y),new(1.15f*myMob.X,myMob.Y,1.20f*myMob.Z)]);

            //画小怪扇形引导
            foreach(IGameObject? mobObject in mobs)
            {
                if(mobObject is IGameObject mobIGameObject){
                    DrawPropertiesEdit dpFan = accessory.GetDrawPropertiesEdit(mobIGameObject.EntityId, new(4f), 8300 - 900, false);
                    dpFan.Delay = 10000 + 900;
                    dpFan.TargetResolvePattern = PositionResolvePatternEnum.PlayerNearestOrder;
                    dpFan.Radian = MathF.PI;
                    if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Fan, dpFan);
                }
            }
            //画水晶安全区
            Vector4 safeZoneColor = accessory.Data.DefaultSafeColor.WithW(0.3f);
            switch(safeZoneType)
            {
                case 1 :
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(-15,0,-10),new (10,20),new (0,10500),safeZoneColor);
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(15,0,-10),new (10,20),new (0,10500),safeZoneColor);
                    break;
                case 2 : 
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(0,0,-20),new (20,10),new (0,10500),safeZoneColor);
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(0,0,10),new (20,10),new (0,10500),safeZoneColor);                  
                    break;
                case 4 : 
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(-15,0,-20),new (10,10),new (0,10500),safeZoneColor);
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(-15,0,10),new (10,10),new (0,10500),safeZoneColor);
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(15,0,-20),new (10,10),new (0,10500),safeZoneColor);
                    if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,new Vector3(15,0,10),new (10,10),new (0,10500),safeZoneColor);                    
                    break;
                case 0 : 
                default:
                    break;
            }

            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : my order number in party => {1 + accessory.GetMyIndex()}");
            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : isMeGetBubbleDebuff => {isMeGetBubbleDebuff}");
            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : isMeGetFetterDebuff => {isMeGetFetterDebuff}");
            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : isMeFirst(high priority) => {isMeFirst}");
            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : safeZoneType(1←→,2↑↓) => {safeZoneType}");
            accessory.Log.Debug($"Boss 1 Second Spring Crystals Safe Zone Draw : myMob => {myMob}");
        }

        // 开海双点名结束后留在各自半场，不走进泡路线。35501 和四颗圆水晶共同标识塔阶段。

        // 35520 在双点名赋予之后起读。比较剩余时间，不依赖 StatusAdd 到达顺序。
        [ScriptMethod(name: "Boss 1 愤怒之海 水炮指路 Boss1 Angry Seas Hydrop Guide",eventType:EventTypeEnum.StartCasting,eventCondition:["ActionId:35520"])]
        public void Boss1_AngrySeasGuideFirst(Event e,ScriptAccessory a)
        {
            if (!boss1_phaseAfterMob || !FourRoles(a)) return;
            boss1_phaseAfterMob=false;
            var marked=a.whoGetStatusInParty(3747);
            var spread=a.whoGetStatusInParty(3748);
            if (marked.Count!=2 || spread.Count==0) return;
            int slot=AssignedSlot(a.GetMyIndex(),a.GetIndexInParty(marked[0]),a.GetIndexInParty(marked[1]));
            float stackTime=a.GetStatusInfo(marked[0],3747)?.RemainingTime ?? 0;
            float spreadTime=a.GetStatusInfo(spread[0],3748)?.RemainingTime ?? 0;
            if (slot<0 || !(stackTime>0 && spreadTime>0 && Math.Abs(stackTime-spreadTime)>0.4f)) return;
            bool stackFirst=stackTime<spreadTime;
            StartWhale(a,Phase.Seas,SeaRoute(slot,stackFirst),stackFirst);
        }
        internal static Vector3[] SeaRoute(int slot,bool stackFirst)
        {
            if (slot is <0 or >3) return [];
            Vector3 stack=new(slot is 0 or 3?-10:10,0,0);
            // 两个 DPS 换组后都能打到半径 8 米的鲸鱼。西侧纵向隔 16 米，东西侧至少隔 16 米。
            Vector3 spread=slot switch { 0=>new(-7,0,-8),1=>new(15,0,-15),2=>new(9,0,5.5f),_=>new(-7,0,8) };
            return stackFirst ? [stack,spread] : [spread,stack];
        }

        // 35501 时圆水晶已经出现。只使用四个真实场地标记，塔位不从水晶侧猜测。
        internal sealed class SeaTowers(long start)
        {
            private readonly HashSet<uint> sources=new();
            private int mask;
            internal bool Sent, Closed;
            internal void Add(int index,long now)
            {
                if (!Closed && index is >=0 and <=5 && now-start is >=0 and <19000) mask|=1<<index;
            }
            internal Vector3[] Goals() => mask switch
            {
                // MT 西中，H1 东中，D1 北，D2 南。
                23=>[new(-14,0,0),new(14,0,0),new(-10,0,-15),new(-10,0,15)],
                58=>[new(-14,0,0),new(14,0,0),new(10,0,-15),new(10,0,15)],
                _=>[]
            };
            internal bool Hit(uint source,long now)
            {
                if (Closed || Sent || source==0 || now-start is <16500 or >21000 || !sources.Add(source)) return false;
                return Sent=sources.Count==4 && Goals().Length==4;
            }
        }
        private SeaTowers towers;
        internal static Vector3 HoldForTower(bool east,bool north,bool westPlayer)
        {
            // 水晶侧留在内缘的空位，另一侧避开推过来的两颗水晶。两组均避开中线和进泡点。
            float side=east?1:-1, sign=north?-1:1;
            return westPlayer!=east ? new(7.4f*side,0,-2*sign) : new(-18.4f*side,0,-4*sign);
        }

        [ScriptMethod(name:"愤怒之海 · 水晶避险",eventType:EventTypeEnum.StartCasting,
            eventCondition:["ActionId:35501"],userControl:false)]
        public void TowerStart(Event e,ScriptAccessory a)
        {
            if (towers!=null || !FourRoles(a) || !InFight(a,out var me) || Area(me.Position)!=2) return;
            var crystals=a.Data.Objects.Where(o=>o.DataId is 16541 or 16548).Select(o=>o.Position).ToArray();
            var far=crystals.Where(p=>Math.Abs(Math.Abs(p.X)-10)<1 && Math.Abs(Math.Abs(p.Z)-15)<1).ToArray();
            if (crystals.Length!=4 || far.Length!=1 || crystals.Any(p=>Math.Sign(p.X)!=Math.Sign(far[0].X))) return;
            var plan=new SeaTowers(Environment.TickCount64);
            lock (_lock)
            {
                if (towers!=null || whale!=null && whale.Type!=Phase.Seas) return;
                whale=null;
                towers=plan;
            }
            bool east=far[0].X>0, north=far[0].Z<0;
            var hold=HoldForTower(east,north,me.Position.X<0);
            if (ShowAreas)
                foreach (var c in crystals)
                {
                    var final=Math.Abs(c.X)<12 ? new Vector3(-c.X,0,c.Z) : c;
                    a.FastDraw(DrawTypeEnum.Circle,final,new(8),new(0,18800),false);
                }
            Later(a,80,()=>{
                if (towers==plan && !plan.Closed && !plan.Sent && whale==null && FourRoles(a) &&
                    InFight(a,out var self) && Area(self.Position)==2) Guide(a,hold,19200);
            });
            Later(a,23500,()=>{lock (_lock) if (towers==plan) towers=null;});
        }
        [ScriptMethod(name:"愤怒之海 · 塔位",eventType:EventTypeEnum.EnvControl,userControl:false)]
        public void SeaTowerIndex(Event e,ScriptAccessory a)
        {
            if (towers==null || !e.TryGet("Index",out var raw) || string.IsNullOrEmpty(raw) ||
                !int.TryParse(raw,raw.Length==8?System.Globalization.NumberStyles.HexNumber:System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture,out int index)) return;
            e.TryGet("Id",out var id);
            e.TryGet("Flag",out var flag);
            if (id!="00020001" && id!="131073" && flag!="2" && flag!="131073") return;
            lock (_lock) towers?.Add(index,Environment.TickCount64);
        }

        [ScriptMethod(name:"愤怒之海 · 爆炸后直达塔心",eventType:EventTypeEnum.ActionEffect,
            eventCondition:["ActionId:regex:^(35499|35547|35522|35523|35554|35555)$"],userControl:false)]
        public void SeaTowerHit(Event e,ScriptAccessory a)
        {
            lock (_lock)
            {
                var plan=towers;
                if (plan==null || plan.Closed) return;
                if (e.GetActionId() is 35522 or 35523 or 35554 or 35555)
                {
                    plan.Closed=true;
                    ++marker;
                    a.Method.RemoveDraw("^FA_Alo_Now");
                    return;
                }
                long now=Environment.TickCount64;
                if (!plan.Hit(e.GetSourceId(),now)) return;
                Later(a,SettleMs,()=>{
                    if (towers!=plan || plan.Closed || Environment.TickCount64-now>650 ||
                        !FourRoles(a) || !InFight(a,out var me) || Area(me.Position)!=2) return;
                    var goals=plan.Goals();
                    if (goals.Length==4) Guide(a,goals[a.GetMyIndex()],2500);
                });
            }
        }
        #endregion

        #region Mob2
        [ScriptMethod(name: "小怪 2 止步龙卷 Mob 2 Stop Tornado", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35917|35795)$"])]
        public void Mob2_StopTornado(Event @event, ScriptAccessory accessory)
        {
            if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Circle,@event.GetTargetId(),new (4),new(0,4600),false);
        }

        [ScriptMethod(name: "小怪 2 拍手 Mob 2 Ovation", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35777|35796)$"])]
        public void Mob2_Ovation(Event @event, ScriptAccessory accessory)
        {
            if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,@event.GetSourceId(),new (4,12),new(0,3900),false);
        }

        [ScriptMethod(name: "小怪 2 沉岛 Mob 2 Isle Drop", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35951|35900)$"])]
        public void Mob2_IsleDrop(Event @event, ScriptAccessory accessory)
        {
            if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Circle,@event.GetEffectPosition(),new (6),new(0,4900),false);
        }
        #endregion 

        #region Boss2
        // Boss2的场地中心坐标为 (200,-300,0) ,一个格子的边长是8

        /*
        正面未分析StatusID3726 StackCount151 Param663
        背面未分析StatusID3727 StackCount152 Param664
        右侧未分析StatusID3728 StackCount153 Param665
        左侧未分析StatusID3729 StackCount154 Param666
        

        Boss身上的3倍旋转角StatusID3938
        Boss身上的5倍旋转角StatusID3939

        在玩家身上3倍旋转角StatusID3721
        在玩家身上5倍旋转角StatusID3790

        光球DataId 16448
        黄箭头DataId 2013505
        白箭头DataId 2013506

        Get TargetIcon Id
        在玩家身上时
        顺时针旋转 01ED
        逆时针旋转 01EE
        X图标 01F8
        √图标 01F7

        在BOSS身上时
        顺时针旋转 01E4
        逆时针旋转 01E5
        
        */
        [ScriptMethod(name: "Boss 2 散火法 Boss 2 Inferno Theorem", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(34990|35845)$"], userControl: false)]
        public void Boss2_InfernoTheorem(Event @event, ScriptAccessory accessory)
        {
            if(IsInSuppress(10000, nameof(Boss2_InfernoTheorem)))
            {
                return;
            }
            boss2_bossId = @event.GetSourceId();
            boss2_InfernoTheoremCasted =true;
            boss2_InfernoTheoremCastingCount++;
            boss2_ArcaneMinesList.Clear();
            accessory.Log.Debug($"Actived! => Boss 2 Id updated {boss2_bossId}");
        }


        //魔纹炮的安全检测需要同时获得boss读条+boss头上的目标类型
        //↑不必如此检测, boss的魔纹炮读条为34955-34958; 并且会有一个不可见的分身读条34959,该读条单位面向的背面则为安全区
        [ScriptMethod(name: "Boss 2 魔纹炮安全区 Boss 2 Arcane Blight Safe Zone", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(34959|35814)$"])]
        public void Boss2_ArcaneBlightSafeZone(Event @event, ScriptAccessory accessory)
        {
            if(@event.GetSourceId() == boss2_bossId)
            {
                return;
            }
            float finalAngle = @event.GetSourceRotation() - MathF.PI;
            DrawPropertiesEdit dpFan = accessory.GetDrawPropertiesEdit(@event.GetSourceId(), new(20), 4500, true);
            dpFan.Radian = 0.5f * MathF.PI;
            dpFan.Rotation = - MathF.PI;
            dpFan.Color = accessory.Data.DefaultSafeColor.WithW(2.0f);
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Fan, dpFan);
        }

        [ScriptMethod(name: "Boss 2 双光球指路 Boss 2 double arcane globe guide", eventType: EventTypeEnum.StatusAdd, eventCondition: ["StatusID:regex:^(3726|3727|3728|3729)$"])]
        public async void Boss2_doubleArcaneGlobeGuide(Event @event, ScriptAccessory accessory)
        {
            //7秒后场地黄白箭头和光球刷新
            if(@event.GetTargetId() != accessory.Data.Me || !boss2_InfernoTheoremCasted || await DelayMillisecond(7000))
            {
                return;
            }
            accessory.Log.Debug($"Actived! => Boss 2 double arcane globe guide");
            boss2_InfernoTheoremCasted = false;
            /*
            要旋转多少角度才能把缺口对象目标(用于处理光球)
            正面未分析StatusID3726 => 0
            背面未分析StatusID3727 => PI
            右侧未分析StatusID3728 => -0.5PI
            左侧未分析StatusID3729 => 0.5PI

            玩家身上的未分析一共有三次引导，第一第二次是光球，第三次旋转角下的BOSS高精度光弹
            */
            List<float> baseAngles = new List<float>();
            baseAngles.Add(0);
            baseAngles.Add(MathF.PI);
            baseAngles.Add(-0.5f * MathF.PI);
            baseAngles.Add(0.5f * MathF.PI);
            float myBaseAngle = baseAngles[(int)@event.GetStatusID()-3726];


            Vector3 arcaneGlobePos1 = new (0,0,0);
            Vector3 arcaneGlobePos2 = new (0,0,0);


            //获得黄色箭头的实体

            uint yellowArrowDataId = 2013505;
            IEnumerable<IGameObject> yellowArrows = accessory.GetEntitiesByDataId(yellowArrowDataId);
            uint ballDataId1 = 16448;
            //零式难度为16606
            uint ballDataId2 = 16606;
            IEnumerable<IGameObject> _balls = accessory.GetEntitiesByDataId(ballDataId1).Union(accessory.GetEntitiesByDataId(ballDataId2));
            List<IGameObject> balls = _balls.Where(obj => obj != null).Select(obj => (IGameObject)obj).ToList();

            foreach(IGameObject? obj in yellowArrows)
            {
                if(obj is IGameObject gameObject)
                {
                    Vector3 startPoint = gameObject.Position;
                    float rot = gameObject.Rotation;
                    Vector3 nextPoint = new (startPoint.X + MathF.Sin(rot) * 8f, startPoint.Y , startPoint.Z + MathF.Cos(rot) * 8f);
                    //如果能在nextPoint距离为2的范围内找到光球，那么就该光球则为第一个爆炸的光球
                    foreach(IGameObject ballObject in balls)
                    {
                        Vector3 ballPos = ballObject.Position;
                        if(Math.Sqrt(MathF.Pow(nextPoint.X - ballPos.X ,2) + MathF.Pow(nextPoint.Z - ballPos.Z ,2)) < 2)
                        {
                            //定位到第一个光球
                            arcaneGlobePos1 = ballPos;
                            List<IGameObject> anotherBall = balls.Where(obj => obj != ballObject).ToList();
                            if(anotherBall.Count > 0)
                            {
                                arcaneGlobePos2 = anotherBall[0].Position;
                            }
                            break;

                        }
                    }

                }
            }

            Vector4 color = GuideColor_GoNow.V4;
            if (ShowAreas) accessory.DrawTurnTowards(arcaneGlobePos1,new(20,0.33f*MathF.PI,myBaseAngle),new(9,5f),new(0,5500),color.WithW(color.W + Boss2_PizzaColorDeepen),true);
            if (ShowAreas) accessory.DrawTurnTowards(arcaneGlobePos2,new(20,0.33f*MathF.PI,myBaseAngle),new(9,5f),new(9500,5500),color.WithW(color.W + Boss2_PizzaColorDeepen),true);
            
            accessory.Log.Debug($"Boss 2 double arcane globe guide: arcaneGlobePos1 => {arcaneGlobePos1}");
            accessory.Log.Debug($"Boss 2 double arcane globe guide: arcaneGlobePos2 => {arcaneGlobePos2}");
            accessory.Log.Debug($"Boss 2 double arcane globe guide: myBaseAngle => {myBaseAngle}");
        }

        [ScriptMethod(name: "Boss 2 高精度光弹指路 Boss 2 Targeted Light Guide", eventType: EventTypeEnum.TargetIcon, eventCondition: ["Id:regex:^(01ED|01EE)$"])]
        public void Boss2_TargetedLightGuide(Event @event, ScriptAccessory accessory)
        {
            //玩家会多次获得该ICON,注意区分次数
            if(@event.GetTargetId() != accessory.Data.Me)
            {
                return;
            }

            uint myStatusId = 0;
            uint myStatusOffset = 0;

            for (uint statusId = 3726; statusId <= 3729 ;statusId++)
            {
                bool isMeGet = accessory.isMeGetStatus(statusId);
                myStatusId = isMeGet ? statusId : myStatusId;
            }

            for (uint statusId = 3715; statusId <= 3718 ;statusId++)
            {
                bool isMeGet = accessory.isMeGetStatus(statusId);
                myStatusId = isMeGet ? statusId : myStatusId;
            }

            if(myStatusId == 0)
            {
                return;
            }
            accessory.Log.Debug($"Actived! => Boss 2 Targeted Light Guide");

            /*
            Get TargetIcon Id
            在玩家身上时
            顺时针旋转 01ED
            逆时针旋转 01EE

            在玩家身上3倍旋转角StatusID3721
            在玩家身上5倍旋转角StatusID3790

            正面未分析StatusID3726 StackCount151 Param663
            背面未分析StatusID3727 StackCount152 Param664
            右侧未分析StatusID3728 StackCount153 Param665
            左侧未分析StatusID3729 StackCount154 Param666

            移动命令前StatusID3715
            移动命令后StatusID3716
            移动命令左StatusID3717
            移动命令右StatusID3718

                    
            要旋转多少角度才能把缺口对象目标(用于处理光球)
            正面未分析StatusID3726 => 0
            背面未分析StatusID3727 => PI
            右侧未分析StatusID3728 => -0.5PI
            左侧未分析StatusID3729 => 0.5PI


            要你旋转多少角度才能把强制移动对向目标
            移动命令前StatusID3715 => 0
            移动命令后StatusID3716 => PI
            移动命令左StatusID3717 => 0.5PI
            移动命令右StatusID3718 => -0.5PI
            */
            object myTowardsObj = null;
            List<float> baseAngles = new List<float>();
            baseAngles.Add(0);
            baseAngles.Add(MathF.PI);

            if(myStatusId >= 3726)
            {
                //xx未分析机制
                myTowardsObj = boss2_bossId;
                myStatusOffset = 3726;
                baseAngles.Add(-0.5f * MathF.PI);
                baseAngles.Add(0.5f * MathF.PI);
            }else{
                //强制移动机制
                myTowardsObj = boss2_myTowardsPoint;
                myStatusOffset = 3715; 
                baseAngles.Add(0.5f * MathF.PI);
                baseAngles.Add(-0.5f * MathF.PI);
            }

            uint clockWiseIconId = 0x01ED;
            uint threeTimesStatusId = 3721;

            bool isMeGetClockwiseIcon = @event.GetIconId() == clockWiseIconId;

            //非3倍角
            bool isMeGetFive = !accessory.isMeGetStatus(threeTimesStatusId);
            float myBaseAngle = baseAngles[(int)(myStatusId - myStatusOffset)];

            /*
            判断最终玩家的缺口会因为旋转角+顺逆时针，呈现出怎样的旋转方式
            如果是顺时针旋转,则缺口角度将旋转 +0.5PI, 那么玩家的策略就是把缺口对象目标的角度 - 0.5PI
            如果是逆时针旋转,则缺口角度将旋转 -0.5PI, 那么玩家的策略就是把缺口对象目标的角度 + 0.5PI
            */
            float myModifyAngle = isMeGetFive 
                                    ? (isMeGetClockwiseIcon ? -0.5f * MathF.PI : 0.5f * MathF.PI)
                                    : (isMeGetClockwiseIcon ? 0.5f * MathF.PI : -0.5f * MathF.PI);
            float myFinalAngleTurnTowards = myBaseAngle + myModifyAngle;

            Vector2 delay_destoryAt = myStatusId >= 3726 ? new(7000,4500) : new (2000,9000);
            Vector4 _color = GuideColor_GoNow.V4;
            Vector4 color = _color.WithW(_color.W + (myStatusId >= 3726 ? Boss2_PizzaColorDeepen : 0));
            if (ShowAreas) accessory.DrawTurnTowards(myTowardsObj,new(20,0.33f*MathF.PI,myFinalAngleTurnTowards),new(9,5f),delay_destoryAt,color,true);

            accessory.Log.Debug($"Boss 2 Targeted Light Guide : myTowardsObj => {myTowardsObj}");
            accessory.Log.Debug($"Boss 2 Targeted Light Guide : isMeGetClockwiseIcon => {isMeGetClockwiseIcon}");
            accessory.Log.Debug($"Boss 2 Targeted Light Guide : isMeGetFive => {isMeGetFive}");
            accessory.Log.Debug($"Boss 2 Targeted Light Guide : myModifyAngle => {myModifyAngle}");
            accessory.Log.Debug($"Boss 2 Targeted Light Guide : myBaseAngle => {myBaseAngle}");
            accessory.Log.Debug($"Boss 2 Targeted Light Guide : myFinalAngleTurnTowards => {myFinalAngleTurnTowards}");
        }

        [ScriptMethod(name: "Boss 2 强制移动面向修正 Boss 2 Calculated Trajectory Towards Round", eventType: EventTypeEnum.StatusAdd, eventCondition: ["StatusID:regex:^(371[5-8])$"])]
        public async void Boss2_CalculatedTrajectoryTowardsRound(Event @event, ScriptAccessory accessory)
        {
            if(!Boss2_TowardsRound) return;
            if(@event.GetTargetId() != accessory.Data.Me)
            {
                return;
            }
            int generation = Interlocked.Increment(ref _facingGeneration);
            uint duration = @event.GetDurationMilliseconds();
            if (duration == 0 || duration == 404404404) return;
            uint me = accessory.Data.Me;
            long expires = Environment.TickCount64 + duration;
            var token = cancellationTokenSource.Token;
            // 沿用最后 5 秒每 100ms 向最近的四正方向修正。独立于走位任务，切图或关闭时取消。
            if (duration > 5000 && await Util.DelayMillisecond((int)duration - 5000, token)) return;
            try
            {
                while (IsCurrentFacing(generation, expires) && !token.IsCancellationRequested)
                {
                    bool applied = false;
                    await accessory.Method.RunOnMainThreadAsync(() =>
                    {
                        if (!IsCurrentFacing(generation, expires) || token.IsCancellationRequested
                            || accessory.Data.Me != me) return;
                        var player = accessory.Data.Objects.SearchByEntityId(me);
                        if (player == null || !InFight(accessory,out _) || !LocalPoint(player.Position,new(200,-300,0))) return;
                        applied = DispatchFacing(FaMoveInterface(), BattleId(accessory,player.Position), player.Rotation);
                        if (!applied) WarnFaMove(accessory, "面向修正");
                    });
                    if (!applied || await Util.DelayMillisecond(100, token)) break;
                }
            }
            catch (Exception ex)
            {
                if (IsCurrentFacing(generation, expires)) WarnFaMove(accessory, "面向修正", ex);
            }
        }

        private bool IsCurrentFacing(int generation, long expires) =>
            !PreviewOnly && Boss2_TowardsRound && generation == Volatile.Read(ref _facingGeneration)
            && Environment.TickCount64 < expires;

        internal static bool SendCardinalFacing(Dalamud.Plugin.IDalamudPluginInterface pi, float rotation)
        {
            if (!float.IsFinite(rotation)) return false;
            const float quarter = MathF.PI / 2;
            float radians = MathF.Round(rotation / quarter) * quarter;
            return pi.GetIpcSubscriber<float, bool>("FAMove.SetFacing").InvokeFunc(radians);
        }
        /*
        如何计算扫雷的引导位置和面向角度
        检测读条34970, EffectPosition 的位置 移动 targetRotation x 4 获得AOE的中心位置
        离场地中心最远的三个点，由点向中心做向量，三个向量之和，即为场地中心到缺口的向量值，根据该向量获得旋转角度，旋转引导图样
        面向角度计算类似高精度光弹指路
        减算爆雷a StatusID 3724
        减算爆雷b StatusID 3725
        */
        [ScriptMethod(name: "Boss 2 地雷魔纹指路 Boss 2 Arcane Mine Guide", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(34970|35825)$"])]
        public void Boss2_ArcaneMineGuide(Event @event, ScriptAccessory accessory)
        {
            lock(_lock)
            {
                Vector3 minePos = @event.GetEffectPosition();
                float rot = @event.GetSourceRotation() + 0.5f * MathF.PI; //<= 狒狒y轴正方向为0
                Vector3 mineCentrePos = new (minePos.X + 4 * MathF.Cos(rot),minePos.Y, minePos.Z + 4 * MathF.Sin(rot));
                boss2_ArcaneMinesList.Add(mineCentrePos);
                if(boss2_ArcaneMinesList.Count < 8)
                {
                    return;
                }
            }
            
            //如果进入到这，通常说明收集到了8个地雷的信息
            accessory.Log.Debug($"Actived! => Boss 2 Arcane Mine Guide");
            Vector3 oPoint = new (200,-300,0);
            List<Vector3> mines = boss2_ArcaneMinesList.OrderByDescending(v3 => Util.DistanceBetweenTwoPoints(v3,oPoint)).ToList();
            Vector3 oToCorner = new (3 * oPoint.X - (mines[0].X + mines[1].X + mines[2].X),
                                     3 * oPoint.Y - (mines[0].Y + mines[1].Y + mines[2].Y),
                                     3 * oPoint.Z - (mines[0].Z + mines[1].Z + mines[2].Z));

            float cornerRot = MathF.Atan2(oToCorner.Z,oToCorner.X);
            float myModifyAngle = cornerRot - 0.25f * MathF.PI;
            //以缺角在场地右下角为图样 通常此时的cornerRot为0.25PI
            Vector3 debuffStack1_template = new (216,-300,5.5f);
            Vector3 debuffStack3_template = new (192,-300,12.5f);
            Vector3 debuffStack2_template1 = new (216,-300,1.5f);
            Vector3 debuffStack2_template2 = new (216,-300,-9.5f);

            /*
            如果, 2+3分摊, 2分摊的纵坐标必须为0
            如果, 2+2分摊, 随意
            如果, 2+1分摊, 2分摊的纵坐标必须为-8
            如果, 1+3分摊, 随意
            */
            uint stackDebuffId = 3724;
            uint surgeVectorDebuffId = 3723 ;
            Status? myDebuffInfo = accessory.GetStatusInfo(accessory.Data.Me,stackDebuffId);
            int myDebuffStack = myDebuffInfo == null ? 0 : ((Status)myDebuffInfo).Param;
            Vector3 myStartPoint = new (200,-300,0);
            Vector3 myTemplate = new (200,-300,0);
            float myTowardsRot = 0;
            bool isMeGetsurgeVectorDebuff = accessory.isMeGetStatus(surgeVectorDebuffId);
            switch(myDebuffStack)
            {
                case 1:
                    myTowardsRot =  0.5f * MathF.PI + 0.5f * MathF.PI;
                    myTemplate = debuffStack1_template;
                    break;
                case 3:
                    myTowardsRot =  1 * MathF.PI + 0.5f * MathF.PI;
                    myTemplate = debuffStack3_template;
                    break;
                case 2:
                    myTowardsRot =  0.5f * MathF.PI + 0.5f * MathF.PI;
                    List<uint> surgeVectorPlayers = accessory.whoGetStatusInParty(surgeVectorDebuffId);
                    

                    if(surgeVectorPlayers.Count == 2)
                    {   
                        int _count1 = accessory.GetStatusInfo(surgeVectorPlayers[0],stackDebuffId)?.Param ?? 100;
                        int _count2 = accessory.GetStatusInfo(surgeVectorPlayers[1],stackDebuffId)?.Param ?? 100;
                        int surgeVectorPlayersStackCount = _count1 + _count2;
                        // int surgeVectorPlayersStackCount = ((accessory.GetStatusInfo(surgeVectorPlayers[0],stackDebuffId)?.Param ?? 100) + 
                        //    (accessory.GetStatusInfo(surgeVectorPlayers[1],stackDebuffId)?.Param ?? 100));
                        //     以下是一个代码书写错误，下侧代码内容第一行 ?.Param ?? 后侧的 100 + accessory.GetStatusInfo(surgeVectorPlayers[1],stackDebuffId)?.Param ?? 100) 
                        //     被看作了一个整体,只会返回2
                        //     surgeVectorPlayersStackCount = (accessory.GetStatusInfo(surgeVectorPlayers[0],stackDebuffId)?.Param ?? 100 + 
                        //    accessory.GetStatusInfo(surgeVectorPlayers[1],stackDebuffId)?.Param ?? 100);
                        if( surgeVectorPlayersStackCount == 5)
                        {
                            //如果是2+3分摊
                           
                            myTemplate = isMeGetsurgeVectorDebuff?debuffStack2_template1:debuffStack2_template2;
                        }
                        else if(surgeVectorPlayersStackCount == 3)
                        {
                            //如果是1+2分摊
                            myTemplate = isMeGetsurgeVectorDebuff?debuffStack2_template2:debuffStack2_template1;
                        }
                        else{
                            //根据和外一个2层buff
                            uint another2stackPlayer = 0;
                            List<uint> others = accessory.Data.PartyList.Except(new List<uint> { accessory.Data.Me }).ToList();
                            foreach (uint playerId in others)
                            {
                                Status? debuffInfo = accessory.GetStatusInfo(playerId,stackDebuffId);
                                bool isStack2 = (debuffInfo?.Param ?? 100) == 2;
                                if(isStack2)
                                {
                                    another2stackPlayer = playerId;
                                    break;
                                }

                            }
                            bool isMePriority = accessory.GetMyIndex() < accessory.GetIndexInParty(another2stackPlayer);
                            myTemplate = isMePriority? debuffStack2_template2 : debuffStack2_template1;
                        }
                         accessory.Log.Debug($"Boss 2 Arcane Mine Guide : surgeVectorPlayersStackCount => {surgeVectorPlayersStackCount}");
                    }
                    break;
                case 0:
                default:break;
            }

            Vector3 myTowardsPoint_template = new (myTemplate.X + MathF.Cos(myTowardsRot) * 80, myTemplate.Y, myTemplate.Z + MathF.Sin(myTowardsRot) * 80);
            myStartPoint = Util.RotatePointInFFXIVCoordinate(myTemplate,oPoint,myModifyAngle);
            boss2_myTowardsPoint = Util.RotatePointInFFXIVCoordinate(myTowardsPoint_template,oPoint,myModifyAngle);

            //绘图部分
            MultiDisDraw(new List<float[]>{new float[]{myStartPoint.X,myStartPoint.Y,myStartPoint.Z,0,10000}},accessory);

            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : my order number in party => {1 + accessory.GetMyIndex()}");
            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : cornerRot => {cornerRot}");
            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : myDebuffStack => {myDebuffStack}");
            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : isMeGetsurgeVectorDebuff => {isMeGetsurgeVectorDebuff}");
            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : myStartPoint => {myStartPoint}");
            accessory.Log.Debug($"Boss 2 Arcane Mine Guide : myTowardsPoint => {boss2_myTowardsPoint}");
        }

        //立体爆雷指路
        [ScriptMethod(name: "Boss 2 立体爆雷战术 Boss 2 Spatial Tactics", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(34976|35831)$"])]
        public async void Boss2_SpatialTactics(Event @event, ScriptAccessory accessory)
        {
            accessory.Log.Debug($"Actived! => Boss 2 Spatial Tactics");
            if(await DelayMillisecond(12000))
            {
                return;
            }

            uint ballDataId1 = 16448;
            //零式难度为16606
            uint ballDataId2 = 16606;
            List<IGameObject> balls = accessory.GetEntitiesByDataId(ballDataId1).Union(accessory.GetEntitiesByDataId(ballDataId2)).ToList();
            if(balls.Count < 1)
            {
                return;
            }
            Vector3 originPos = new (200,-300,0);
            Vector3 ballPos = balls[0].Position;
            double _newRightUp = Math.Round((-0.32f + MathF.Atan2(ballPos.Z - originPos.Z,ballPos.X - originPos.X))/(0.25f * MathF.PI));
            float newRightUp = (float)_newRightUp * 0.25f * MathF.PI;
            //以球在场地东北角为模板 此时的newRightUp应该为 -0.25 PI
            Vector3 behindPoint1_template = new (200,-300,12);
            Vector3 behindPoint2_template = new (200,-300,4);
            Vector3 behindPoint1 = Util.RotatePointInFFXIVCoordinate(behindPoint1_template,originPos,newRightUp + 0.25f * MathF.PI);
            Vector3 behindPoint2 = Util.RotatePointInFFXIVCoordinate(behindPoint2_template,originPos,newRightUp + 0.25f * MathF.PI);

            List<Vector3> startPointsList_template = new List<Vector3>{
                new (originPos.X,originPos.Y,originPos.Z - 3.2f),
                new (originPos.X,originPos.Y,originPos.Z - 3.2f),
                new (originPos.X,originPos.Y,originPos.Z + 8f),
                new (originPos.X - 3.2f,originPos.Y,originPos.Z + 11.2f)
            };
            List<Vector3> endPointsList_template = new List<Vector3>{
                new (originPos.X,originPos.Y,originPos.Z - 8f),
                new (originPos.X,originPos.Y,originPos.Z - 3.2f),
                new (originPos.X,originPos.Y,originPos.Z + 8f),
                new (originPos.X- 3.2f,originPos.Y,originPos.Z + 12.8f),
            };
            uint stackDebuffId = 3725;
            Status myStackDebuffInfo = accessory.GetStatusInfo(accessory.Data.Me,stackDebuffId);
            int myStack = myStackDebuffInfo != null ? myStackDebuffInfo.Param : 1;
            myStack = myStack < 1 ? 1 : myStack;
            Vector3 _myStartPoint = startPointsList_template[myStack -1];
            Vector3 myStartPoint = Util.RotatePointInFFXIVCoordinate(_myStartPoint,originPos,newRightUp + 0.25f * MathF.PI);
            Vector3 _myEndPoint = endPointsList_template[myStack -1];
            Vector3 myEndPoint = Util.RotatePointInFFXIVCoordinate(_myEndPoint,originPos,newRightUp + 0.25f * MathF.PI);

            List<float[]> pointsList = new List<float[]>{
                new float[]{myStartPoint.X,myStartPoint.Y,myStartPoint.Z,0,8200},
                new float[]{myEndPoint.X,myEndPoint.Y,myEndPoint.Z,0,1800},
            };
            
            switch(myStack)
            {
                case 2:
                case 3:
                    pointsList.RemoveAt(pointsList.Count - 1);
                    break;
                case 1:
                    break;
                case 4:
                    pointsList[0][4] = 12800;
                    break;

            }
            MultiDisDraw(pointsList,accessory);
            DrawPropertiesEdit dpRect = accessory.GetDrawPropertiesEdit(behindPoint1, new (8,8), 6000, true);
            dpRect.Color = dpRect.Color.WithW(0.5f);
            dpRect.TargetPosition = originPos;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, dpRect);
            dpRect.Position = behindPoint2;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, dpRect);

            accessory.Log.Debug($"Boss 2 Spatial Tactics : newRightUp => {newRightUp}");
            accessory.Log.Debug($"Boss 2 Spatial Tactics : myStack => {myStack}");
        }
        
        [ScriptMethod(name: "Boss 2 三树人指路 Boss 2 Golems Guide", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16449|16607)$"])]
        public async void Boss2_GolemsGuide(Event @event, ScriptAccessory accessory)
        {
            if(IsInSuppress(10000, nameof(Boss2_GolemsGuide)) || await DelayMillisecond(7000))
            {
                return;
            }
            uint yellowArrowDataId = 2013505;
            List<Vector3> cornerYellowArrow = accessory.GetEntitiesByDataId(yellowArrowDataId).Where(obj => obj != null).Select(obj => obj.Position)
                        .Where(v3 => Math.Round(Math.Abs(v3.X - 200) - Math.Abs(v3.Z - 0)) == 0 ).ToList();
                
            if((cornerYellowArrow?.Count ?? 0) < 1)
            {
                return;
            }
            uint golemDataId = @event.GetDataId();
            List<Vector3> golemsPos = accessory.GetEntitiesByDataId(golemDataId).Where(obj => obj != null).Select(obj => obj.Position).ToList();
            List<uint> golemIds = accessory.GetEntitiesByDataId(golemDataId).Where(obj => obj != null).Select(obj => obj.EntityId).ToList();
            //判断新的北侧是哪, 以及是2+4树人还是3+5树人
            //如果有两个树人的距离大于6且小于10 则为 2+4 树人
            bool is24typeGoloms = false;
            foreach (Vector3 pos in golemsPos)
            {
                foreach (Vector3 posCompareTo in golemsPos)
                {
                    float distance = Util.DistanceBetweenTwoPoints(pos,posCompareTo);
                    is24typeGoloms = is24typeGoloms || (distance > 6 && distance <10);
                }
                if(is24typeGoloms)
                {
                    break;
                }
            }

            List<Vector3> template24_MT = new List<Vector3> 
            {
                new (-16 + 200,-300,0), new (-11.2f + 200,-300,-3.2f), new (-4.8f + 200,-300,4)
            };
            List<Vector3> template35_MT = new List<Vector3> 
            {
                new (-11.2f + 200,-300,0), new (-19.2f + 200,-300,-3.2f), new (-12.8f + 200,-300,4)
            };

            List<Vector3> template24_D1 = new List<Vector3> 
            {
                new (-12.8f + 200,-300,4.8f), new (-11.2f + 200,-300,11.2f), new (-4.8f + 200,-300,4)
            };
            List<Vector3> template35_D1 = new List<Vector3> 
            {
                new (-11.2f + 200,-300,4.8f), new (-19.2f + 200,-300,11.2f), new (-12.8f + 200,-300,4)
            };

            List<Vector3> template24_H1 = new List<Vector3> 
            {
                new (3.2f + 200,-300,-3.2f), new (11.2f + 200,-300,-3.2f), new (4.8f + 200,-300,4)
            };
            List<Vector3> template35_H1 = new List<Vector3> 
            {
                new (4.8f + 200,-300,-3.2f), new (3.2f + 200,-300,-3.2f), new (-3.2f + 200,-300,4)
            };

            List<Vector3> template24_D2 = new List<Vector3> 
            {
                new (3.2f + 200,-300,11.2f), new (11.2f + 200,-300,11.2f), new (4.8f + 200,-300,4)
            };
            List<Vector3> template35_D2 = new List<Vector3> 
            {
                new (4.8f + 200,-300,11.2f), new (3.2f + 200,-300,11.2f), new (-3.2f + 200,-300,4)
            };

            uint surgeVectorDebuffId = 3723 ;
            List<uint> debuffPlayers = accessory.whoGetStatusInParty(surgeVectorDebuffId);
            bool isSurgeDebuffSameGroup = debuffPlayers.Count == 2 && Math.Abs(accessory.GetIndexInParty(debuffPlayers[0]) - accessory.GetIndexInParty(debuffPlayers[1])) == 2;
            
            List<Vector3>[] pointsTable = new List<Vector3>[]
            {
                is24typeGoloms ? template24_MT : template35_MT,
                is24typeGoloms ? template24_H1 : template35_H1,
                is24typeGoloms ? (!isSurgeDebuffSameGroup?template24_D1:template24_D2):(!isSurgeDebuffSameGroup?template35_D1:template35_D2),
                is24typeGoloms ? (!isSurgeDebuffSameGroup?template24_D2:template24_D1):(!isSurgeDebuffSameGroup?template35_D2:template35_D1),
            };
            if (!FourRoles(accessory)) return;
            List<Vector3> _myPointsListTemplate = pointsTable[accessory.GetMyIndex()];
            Vector3 orginPoint = new (200,-300,0);
            float rad = MathF.Atan2(cornerYellowArrow[0].Z,cornerYellowArrow[0].X - 200) - 0.25f * MathF.PI;
            List<Vector3> _myPointsList = new List<Vector3>{
                Util.RotatePointInFFXIVCoordinate(_myPointsListTemplate[0],orginPoint,rad),
                Util.RotatePointInFFXIVCoordinate(_myPointsListTemplate[1],orginPoint,rad),
                Util.RotatePointInFFXIVCoordinate(_myPointsListTemplate[2],orginPoint,rad),
            };
            List<float[]> myPointsList = new List<float[]> 
            {
                new float[] {_myPointsList[0].X,_myPointsList[0].Y,_myPointsList[0].Z,0,12000},
                new float[] {_myPointsList[1].X,_myPointsList[1].Y,_myPointsList[1].Z,0,9000},
                new float[] {_myPointsList[2].X,_myPointsList[2].Y,_myPointsList[2].Z,0,4000},
            };
            MultiDisDraw(myPointsList,accessory);


            //画危险区
            foreach (uint id in golemIds)
            {
                if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,id,new(8,40),new(0,15000 - 3800),false);
            }

            List<Vector3> dangerousZonePoints_template = new List<Vector3>
            {
                new (20+200,-300,16),
                new (20+200,-300,-8)
            };
            List<Vector3> dangerousZonePoints = new List<Vector3>
            {
                Util.RotatePointInFFXIVCoordinate(dangerousZonePoints_template[0],orginPoint,rad),
                Util.RotatePointInFFXIVCoordinate(dangerousZonePoints_template[1],orginPoint,rad),
            };
            DrawPropertiesEdit dpRect = accessory.GetDrawPropertiesEdit(dangerousZonePoints[0],new(8,42),15000 - 3800,false);
            dpRect.Rotation = - 0.5f * MathF.PI - rad;
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, dpRect);
            dpRect.Position = dangerousZonePoints[1];
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Rect, dpRect);

            accessory.Log.Debug($"Actived! => Boss 2 Golems Guide");
            accessory.Log.Debug($"Boss 2 Golems Guide : cornerYellowArrow => {cornerYellowArrow[0]}");
            accessory.Log.Debug($"Boss 2 Golems Guide : is24typeGoloms => {is24typeGoloms}");
            accessory.Log.Debug($"Boss 2 Golems Guide : isSurgeDebuffSameGroup => {isSurgeDebuffSameGroup}");
            accessory.Log.Debug($"Boss 2 Golems Guide : myPointsList0 => {_myPointsList[0]}");
            accessory.Log.Debug($"Boss 2 Golems Guide : myPointsList1 => {_myPointsList[1]}");
            accessory.Log.Debug($"Boss 2 Golems Guide : myPointsList2 => {_myPointsList[2]}");
        }
        #endregion


        #region Boss3
        /*
        Boss3场地中心为(-200,-200,0)
        14.17.51.458 第一次花式装填 +14s 装填完成
        14.18.06.936 +15s 第一次陷阱射击
        14.18.16.309 +25s 开心扳机
        14.18.29.502 +39s 炸弹出现
        14.18.38.336 +47s 第二次陷阱射击
        第一次花式装填，不做指路内容，仅提示AOE范围

        14.18.55.311 第二次花式装填
                     +25s 出现飞镖buff
        14.19.24.769 +29s 炸弹转完了
        14.19.27.636 +32s 第一次陷阱射击 (分摊分散同时判定飞镖)
        14.19.59.781 +64s 开心扳机
        14.20.07.736 +72s 第二次陷阱射击读条
        14.20.13.902 +78s 强制移动判定
        第二次花式装填，暂不做指路内容
        提示炸弹AOE范围
        第一次陷阱射击，如果是分摊,用脚下较小的AOE圈提示去什么颜色的地块
        第一次陷阱射击，如果是分散,则标记分散AOE圈的同时，用给圈着色的方式，引导去什么颜色的地块


        运动会,计算正北
        提示炸弹AOE范围
        找到爆炸炸弹，计算最近的数字点为正北角度，仅做大致方向指引

        第二次转盘，计算正北
        飞镖总是落在内侧,根据下侧表格，可以计算出正北角度
        根据火的顺逆方向，计算分摊组的走位
        如果飞镖点了同一组(MT+H1)或者(D1+D2),则分摊组两人的起点需要对换，终点不变


        14.22.01.118 第三次花式装填
        14.22.15.569 +14.4s 第一次陷阱射击
        14.22.28.836 +27.7s 礼物箱完成召唤,同时需要为开心扳机预指路
        14.22.36.704 +35.5s 开心扳机,同时+2s后短buff判定
        14.22.43.669 +42.5s 第二次陷阱射击读条，+5s后长buff判定，长buff需要处理分摊分散+炸弹AOE
        */


        [ScriptMethod(name: "Boss 3 花式装填初始化 Boss 3 Trick Reload Init", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35146|35175)$"], userControl: false)]
        public void Boss3_TrickReloadInit(Event @event, ScriptAccessory accessory)
        { 
            boss3_trickReloads.Clear();
            boss3_trickReloadsCount ++ ;
            accessory.Log.Debug($"Actived! => Boss 3 Trick Reload Init {boss3_trickReloadsCount}");
        
        }

        //记录装填失败35110+装填成功35109
        [ScriptMethod(name: "Boss 3 花式装填记录 Boss 3 Trick Reload Log", eventType: EventTypeEnum.ActionEffect, eventCondition: ["ActionId:regex:^(35110|35109)$"])]
        public async void Boss3_TrickReloadLog(Event @event, ScriptAccessory accessory)
        {

            //提示分散,第三次提示开心扳机安全区
            boss3_trickReloads.Add(@event.GetActionId());
            if(boss3_trickReloads.Count!= 8)
            {
                return;
            }
            //是先分散吗
            uint loadedActionId = 35109;
            uint misloadedActionId = 35110;
            bool isDisperseFirst = boss3_trickReloads[0] == loadedActionId;
            int safeNumber = boss3_trickReloads.GetRange(1,6).IndexOf(misloadedActionId);
            Vector2 firstShotDelay_destoryAt = new (0,8000);
            Vector2 secondShotDelay_destoryAt = new(30000,8000);
            switch(boss3_trickReloadsCount)
            {
                case 1:
                    firstShotDelay_destoryAt = new (0,9000);
                    secondShotDelay_destoryAt = new(27000,15000-100);
                    break;
                case 2:
                    firstShotDelay_destoryAt = new (15000,15000-2800);
                    secondShotDelay_destoryAt = new(55000,12500-100);
                    break;
                case 3:
                    firstShotDelay_destoryAt = new (0,9000);
                    secondShotDelay_destoryAt = new(24200,12500);
                    break;
                case 0:
                default:
                    break;
            }


            //分摊分散绘图 , 暂时只绘制分散
            DrawPropertiesEdit dpCircle = accessory.GetDrawPropertiesEdit(accessory.Data.Me, new(6.1f),8000,false);
            dpCircle.Delay = (long)(isDisperseFirst ? firstShotDelay_destoryAt.X : secondShotDelay_destoryAt.X);
            dpCircle.DestoryAt = (long)(isDisperseFirst ? firstShotDelay_destoryAt.Y : secondShotDelay_destoryAt.Y);
            dpCircle.Color = accessory.Data.DefaultDangerColor.WithW(0.5f);
            foreach (uint id in accessory.Data.PartyList)
            {
                dpCircle.Owner = id;
                if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Circle, dpCircle);
            }


            //DrawPropertiesEdit dpDount = accessory.GetDrawPropertiesEdit(accessory.Data.Me, new(6.1f),0,false);

            if(boss3_trickReloadsCount == 2){
                //等待飞镖buff出现
                if(await DelayMillisecond(11000)){
                    return;
                }
                //MT H1 D1
                List<Vector4> colors = new List<Vector4>
                {
                    // MT,H1,D1
                    new (0,0,1,10),
                    new (0.83f,0.855f,0.165f,10),
                    new (1,0,0,10),
                };
                //检测飞镖StatusID 3742
                Vector4 myColor = new (1,1,1,10);
                uint eyeStatusId = 3742 ;
                bool isMeGetEyeStatus = accessory.isMeGetStatus(eyeStatusId);
                if(accessory.GetMyIndex()<=2)
                {
                    myColor = isMeGetEyeStatus ? colors[accessory.GetMyIndex()] : myColor ;
                }
                else
                {
                    //D2
                    if(isMeGetEyeStatus)
                    {
                        //D2,有debuff
                        //如果MT,H1有人没debuff,就去那个人的颜色
                        List<uint> others = accessory.whoGetStatusInPartyWithoutMe(eyeStatusId);
                        if(others.Count == 2)
                        {
                            switch(accessory.GetIndexInParty(others[0]) + accessory.GetIndexInParty(others[1]))
                            {
                                case 0 + 1 :
                                    myColor = colors[2];
                                    break;
                                case 0 + 2 : 
                                    myColor = colors[1];
                                    break;
                                case 1 + 2 : 
                                    myColor = colors[0];
                                    break;
                            }
                        }
                                                                                                                           
                    }

                }
                DrawPropertiesEdit dpSmallCircle = accessory.GetDrawPropertiesEdit(accessory.Data.Me, new(1.1f),16000,false);
                dpSmallCircle.Color = myColor;
                if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Circle, dpSmallCircle);
                accessory.Log.Debug($"Boss 3 Trick Reload Log : my order number in party => {1 + accessory.GetMyIndex()}");
                accessory.Log.Debug($"Boss 3 Trick Reload Log : myColor => {myColor}");

            }

            if(boss3_trickReloadsCount == 3)
            {
                //画一个麻将安全区引导,延迟12秒，显示10秒
                DrawPropertiesEdit dpFan = accessory.GetDrawPropertiesEdit(new Vector3(-200,-200,0), new(20.1f),10000,true);
                dpFan.Radian = MathF.PI / 3f ;
                dpFan.Color = accessory.Data.DefaultSafeColor.WithW(0.4f);
                dpFan.Delay = 12000;
                //起始坐标为狒坐标 -0.5π,顺逆时相反
                float _rot = -1f * MathF.PI + safeNumber * MathF.PI/3f ;
                dpFan.Rotation = -_rot;
                if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Fan, dpFan);
            }

        }


        // 该部分代码参考了 Cyf5119 的 AalBomb 脚本
        [ScriptMethod(name: "Boss 3 炸弹 Boss 3 Bomb ", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16481|16489)$"])]
        public async void Boss3_Bomb(Event @event, ScriptAccessory accessory)
        {

            if(IsInSuppress(5000, nameof(Boss3_Bomb)))
            {
                return;
            }
            boss3_bombsRound++;
            uint bombDataId = @event.GetDataId();

            /*
            第一次炸弹出现到爆炸 16s
            第二次炸弹出现到爆炸 19.3s
            第三次炸弹出现到爆炸 18.1s
            第四次炸弹出现到爆炸 16.5s
            */

            int bombDelayTime = 0;
            switch(boss3_bombsRound)
            {
                case 1 :
                    bombDelayTime = 16000;
                    break;
                case 2 :
                    bombDelayTime = 19300;
                    break;
                case 3 :
                    bombDelayTime = 18100;
                    break;
                case 4 :
                    bombDelayTime = 16500;
                    break;
                default :
                    bombDelayTime = 19500;
                    break;
            }

            //时长为五秒钟的0号炸弹寻找
            for(int times = 0 ; times < 50 ; times ++)
            {
                IBattleChara _bombsDetect0 = null;
                unsafe
                {
                    List<IBattleChara> _bombsDetect = accessory.GetEntitiesByDataId(bombDataId).Where(obj => obj as IBattleChara != null).Cast<IBattleChara>().ToList();
                    foreach (IBattleChara _bomb in _bombsDetect)
                    {
                        FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* _bombStructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)_bomb.Address;
                        if(!object.Equals((*_bombStructPtr), null))
                        {
                            //有发光特效的的炸弹的.Timeline.AnimationState[0]值是1,不发光的是0
                            if((*_bombStructPtr).Timeline.AnimationState[0] > 0)
                            {
                                _bombsDetect0 = _bomb;
                            }
                        }
                    }

                }
                if(_bombsDetect0 != null)
                {
                    bombDelayTime -= times * 100;
                    accessory.Log.Debug($"Boss 3 Bomb : detect times => {times}");
                    break;
                }
                if(await DelayMillisecond(100))
                {
                    break;
                }

            }

            
            if(await DelayMillisecond(300))
            {
                // bombDelayTime -= 300;
                return;
            }

            accessory.Log.Debug($"Actived! => Boss 3 Bomb {boss3_bombsRound}");
            
            List<IBattleChara> _bombsList = accessory.GetEntitiesByDataId(bombDataId).Where(obj => obj as IBattleChara != null).Cast<IBattleChara>().ToList();
            IBattleChara bomb0 = null;

            //存放会爆炸的炸弹列表
            List<IBattleChara> bombsList = new List<IBattleChara>();
            unsafe
            {
                foreach (IBattleChara _bomb in _bombsList)
                {
                    FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* _bombStructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)_bomb.Address;
                    if(!object.Equals((*_bombStructPtr), null))
                    {
                        //有发光特效的的炸弹的.Timeline.AnimationState[0]值是1,不发光的是0
                        if((*_bombStructPtr).Timeline.AnimationState[0] > 0)
                        {
                            bomb0 = _bomb;
                        }
                    }
                }


                if(bomb0 != null)
                {
                    bombsList.Add(bomb0);
                    accessory.Log.Debug($"Boss 3 Bomb : bomb0 Id => {bomb0.EntityId}");
                    FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* bomb0StructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)bomb0.Address;
                    /*
                        (*bomb0StructPtr).Vfx.Tethers[0].TargetId.ObjectId 的值为连线目标对象
                        (*bomb0StructPtr).Vfx.Tethers[1].TargetId.ObjectId 的值固定为0xE0000000,似乎是用于标记结尾
                    */

                    //通常(*bomb0StructPtr).Vfx.Tethers[0].TargetId.ObjectId 为第二个炸弹，通过该Id查找第三个炸弹
                    uint _bomb1Id = (*bomb0StructPtr).Vfx.Tethers[0].TargetId.ObjectId;
                    List<IBattleChara> _bomb1 = _bombsList.Where(obj => obj.EntityId == _bomb1Id).ToList();
                    if(_bomb1.Count > 0)
                    {
                        //找到了第二个炸弹
                        bombsList.Add(_bomb1[0]);
                        FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* bomb1StructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)_bomb1[0].Address;
                        uint _bomb2Id = (*bomb1StructPtr).Vfx.Tethers[0].TargetId.ObjectId;

                        List<IBattleChara> _bomb2 = _bombsList.Where(obj => obj.EntityId == _bomb2Id).ToList();
                        if(_bomb2.Count >0)
                        {
                            bombsList.Add(_bomb2[0]);
                        }
                        
                    }
                }
            }

            if(bombsList.Count != 3)
            {
                return;
            }

            List<IBattleChara> dudsList = _bombsList.Except(bombsList).ToList();

            unsafe
            {
                foreach (IBattleChara dud in dudsList)
                {
                    FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* dudStructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)dud.Address;
                    //dudStructPtr->DrawObject->IsVisible = false;
                    dudStructPtr->SetDrawOffset(0,-5,0);
                }
            }


            
            /*
            传递一下哪个炸弹离哪个数字点最近
            点1, -0.25π,19
            点2, 0.25π,19
            点3, 0.75π,19
            点4, -0.75π,19
            计算每个点到三个炸弹的距离，取其中最短的距离作为该点的 标识距离
            按照标识距离将每个点排序
            */
            Vector3 originPos = new (-200,-200,0);
            List<float[]> rad_distance = new List<float[]>
            {
                new float[]{-0.25f * MathF.PI,100},
                new float[]{0.25f * MathF.PI,100},
                new float[]{0.75f * MathF.PI,100},
                new float[]{-0.75f * MathF.PI,100}
            };

            for(int i = 0 ; i < rad_distance.Count ; i++ )
            {
                float[] r_d = rad_distance[i] ;
                foreach (IBattleChara _bomb in bombsList)
                {
                    Vector3 _bombPos = _bomb.Position;
                    Vector3 pointPos = new (MathF.Cos(r_d[0]) * 19f + originPos.X ,_bombPos.Y,MathF.Sin(r_d[0]) * 19f + originPos.Z);
                    float _distance = Util.DistanceBetweenTwoPoints(_bombPos,pointPos);
                    rad_distance[i][1] = _distance < rad_distance[i][1] ? _distance : rad_distance[i][1];
                }
            }
            //传递参数
            boss3_rad_distance = rad_distance.OrderBy(r_d => r_d[1]).ToList();


            Vector4 _color = boss3_bombsRound == 2 ? accessory.Data.DefaultDangerColor.WithW(4) : accessory.Data.DefaultDangerColor ;
            //绘图部分
            foreach (IBattleChara bomb in bombsList)
            {
                
                if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Circle,bomb.EntityId,new (12),new (bombDelayTime - 7000 ,7000),_color);
            }

        }

        /*
        场地的飞镖地形只有一种类型, 以狒坐标为基准X轴正方向为0PI

        *PI           内      外
        0/12 + 1/24   蓝      绿
        1/12 + 1/24   红      蓝
        2/12 + 1/24   绿      红

        循环填充至于11/12
        */
        [ScriptMethod(name: "Boss 3 喷火 Boss 3 Fire Spread", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35154|35183)$"], userControl: false)]
        public void Boss3_FireSpread(Event @event, ScriptAccessory accessory)
        { 
            lock(_lock)
            {
                boss3_fireSpreadRotation.Add(0.5f * MathF.PI - @event.GetSourceRotation());
                boss3_burningChainsPlayers.Clear();
                //accessory.Log.Debug($"Actived! => Boss 3 Fire Spread {boss3_fireSpreadRotation.Count}");
            }
            
        }
        [ScriptMethod(name: "Boss 3 火焰链 Boss 3 Burning Chains", eventType: EventTypeEnum.TargetIcon, eventCondition: ["Id:regex:^(0061)$"], userControl: false)]
        public void Boss3_BurningChains(Event @event, ScriptAccessory accessory)
        {
            lock(_lock)
            {
                boss3_burningChainsPlayers.Add(@event.GetTargetId());
                //accessory.Log.Debug($"Actived! => Boss 3 Burning Chains {boss3_burningChainsPlayers.Count}");
            }
        }

        [ScriptMethod(name: "Boss 3 火球顺逆 Boss 3 Fire Ball Clockwise", eventType: EventTypeEnum.TargetIcon, eventCondition: ["Id:regex:^(009C|009D)$"], userControl: false)]
        public void Boss3_FireBallClockwise(Event @event, ScriptAccessory accessory)
        {
            boss3_isFireBallClockwise = @event.GetIconId() == 0x009C;
            //accessory.Log.Debug($"Actived! => Boss 3 Fire Ball Clockwise {boss3_isFireBallClockwise}");
        }



        //TODO 在该机制中隐藏大火球
        [ScriptMethod(name: "Boss 3 第二次飞镖盘 Boss 3 Second Dart Board", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16478|16486)$"])]
        public async void Boss3_SecondDartBoard(Event @event, ScriptAccessory accessory)
        {
            if( await DelayMillisecond(2500) || boss3_fireSpreadRotation.Count < 3 )
            {
                //等待boss喷火读条信息收集完成
                return;
            }
            unsafe
            {
                // 隐藏大火球
                uint NBallOfFireDataId = 0x4060;
                uint SBallOfFireDataId = 0x4068;
                List<IGameObject> _ball = accessory.GetEntitiesByDataId(NBallOfFireDataId).Union(accessory.GetEntitiesByDataId(SBallOfFireDataId)).ToList();
                if(_ball.Count > 0)
                {
                    accessory.Log.Debug($"Boss 3 Second Dart Board : make ball of fire invisible");
                    FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* _ballStructPtr = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*) (_ball[0].Address);
                    _ballStructPtr->DrawObject->IsVisible = false;
                }
            }
            
            accessory.Log.Debug($"Actived! => Boss 3 Second Dart Board");
            //火球顺逆时针
            bool isFireBallClockwise = boss3_isFireBallClockwise;
            //查找诱导魔纹在哪
            Vector3 _homingPatternPos = @event.GetSourcePosition();
            Vector3 originPos = new (-200,-200,0);
            float _homingRot = MathF.Atan2(_homingPatternPos.Z - originPos.Z,_homingPatternPos.X - originPos.X);
            int _homingNum = (int)Math.Round((_homingRot + 2f * MathF.PI - MathF.PI/12f) / (MathF.PI/6f)) % 3;
            //如果是0,则落点为蓝色,新12点为角度 0 + (π/2)x整数 ;1,红色,π/6 + (π/2)x整数 ;2,绿色,π/3 + (π/2)x整数;
            float newNorthRot = -0.5f * MathF.PI;
            foreach (float fireSpreadRot in boss3_fireSpreadRotation)
            {
                newNorthRot = _homingNum == ((int)Math.Round((fireSpreadRot + 2f * MathF.PI)/(MathF.PI/6f)) % 3) ? fireSpreadRot : newNorthRot;
            }
            //获得了新的正北角度
            //在新北画一个圆圈用作提示
            Vector3 circlPos = new (MathF.Cos(newNorthRot) * 8f + originPos.X,originPos.Y,MathF.Sin(newNorthRot) * 8f + originPos.Z);
            if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Circle,circlPos,new (2.5f),new (0,10000),accessory.Data.DefaultSafeColor.WithW(8));

            //等待锁链buff出现
            if( await DelayMillisecond(9000-2500) || boss3_burningChainsPlayers.Count < 2 )
            {
                //等待火焰链标记收集完成
                return;
            }
            bool isMeGetBurningChains = boss3_burningChainsPlayers.Contains(accessory.Data.Me);
            //以B点为新的正北点为模板
            Vector3 burningChainsLeft_template = new (-200-0.8f,-200,-18.5f);
            Vector3 burningChainsRight_template = new (-200-0.8f,-200,18.5f);
            Vector3 noBurningChainsLeft_template = new (-200 + 18.5f,-200,-0.8f);
            Vector3 noBurningChainsRight_template = new (-200 + 18.5f,-200,0.8f);
            int[] roleMarkPriority = new int[] { (int)RoleMarkEnum.MT, (int)RoleMarkEnum.H1, (int)RoleMarkEnum.D1, (int)RoleMarkEnum.D2};
            Vector3 myStartPoint = new (-200,-200,0);
            Vector3 myEndPoint = new (-200,-200,0);
            bool isMeGoLeft = false;
            if(isMeGetBurningChains)
            {
                List<uint> anotherOneId = boss3_burningChainsPlayers.Except(new List<uint>{accessory.Data.Me}).ToList();
                isMeGoLeft = anotherOneId.Count > 0 && Array.IndexOf(roleMarkPriority, accessory.GetMyIndex()) < Array.IndexOf(roleMarkPriority, accessory.GetIndexInParty(anotherOneId[0]));
                Vector3 _myStartPoint = isMeGoLeft ? burningChainsLeft_template  :burningChainsRight_template;
                myStartPoint = Util.RotatePointInFFXIVCoordinate(_myStartPoint,originPos,newNorthRot);
            }
            else
            {
                
                List<uint> noburningChainsPlayers = accessory.Data.PartyList.Except(boss3_burningChainsPlayers).ToList();
                List<uint> anotherOneId = noburningChainsPlayers.Except(new List<uint>{accessory.Data.Me}).ToList();
                isMeGoLeft = anotherOneId.Count > 0 && Array.IndexOf(roleMarkPriority, accessory.GetMyIndex()) < Array.IndexOf(roleMarkPriority, accessory.GetIndexInParty(anotherOneId[0]));
                bool isBullEyeNeedChange = false;
                uint eyeStatusId = 3742;
                List<uint> bullEyePlayers = accessory.whoGetStatusInParty(eyeStatusId);
                isBullEyeNeedChange = bullEyePlayers.Count == 2 
                    && (
                        accessory.GetIndexInParty(bullEyePlayers[0]) + accessory.GetIndexInParty(bullEyePlayers[1]) == 1 
                        || accessory.GetIndexInParty(bullEyePlayers[0]) + accessory.GetIndexInParty(bullEyePlayers[1]) == 5
                        );
                accessory.Log.Debug($"Boss 3 Second Dart Board :isMeGoLeft => {isMeGoLeft}");
                accessory.Log.Debug($"Boss 3 Second Dart Board :isBullEyeNeedChange => {isBullEyeNeedChange}");
                isMeGoLeft = isBullEyeNeedChange ? !isMeGoLeft : isMeGoLeft;
                Vector3 _myStartPoint = isMeGoLeft ? noBurningChainsLeft_template : noBurningChainsRight_template;
                myStartPoint = Util.RotatePointInFFXIVCoordinate(_myStartPoint,originPos,newNorthRot);
            }
            
            myEndPoint = Util.RotatePointInFFXIVCoordinate(myStartPoint,originPos,isFireBallClockwise ? 1.05f:-1.05f);
            //绘制第二轮飞镖指路
            List<float[]> myPointsList = new List<float[]>();
            myPointsList.Add(new float[]{originPos.X,originPos.Y,originPos.Z,0,3300});
            myPointsList.Add(new float[]{myStartPoint.X,myStartPoint.Y,myStartPoint.Z,0,5300});
            myPointsList.Add(new float[]{myEndPoint.X,myEndPoint.Y,myEndPoint.Z,0,5000});
            MultiDisDraw(myPointsList,accessory);
            boss3_fireSpreadRotation.Clear();
            accessory.Log.Debug($"Boss 3 Second Dart Board : my order number in party => {1 + accessory.GetMyIndex()}");
            accessory.Log.Debug($"Boss 3 Second Dart Board :isFireBallClockwise => {isFireBallClockwise}");
            accessory.Log.Debug($"Boss 3 Second Dart Board :isMeGetBurningChains => {isMeGetBurningChains}");
            accessory.Log.Debug($"Boss 3 Second Dart Board :isMeGoLeft => {isMeGoLeft}");
            accessory.Log.Debug($"Boss 3 Second Dart Board :newNorthRot => {newNorthRot}");
        }

        //以火箭出现作为指路开始的时机
        // 惊喜导弹16482 Tether 0011 
        // 惊喜爪 16484
        // 惊喜杖 16483
        // 导弹和爪可以通过.TargetObject来获得连线的目标




        // [ScriptMethod(name: "Boss 3 运动会 Boss 3 Surprising Claw Phase", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16484|16492)$"])]

        
        [ScriptMethod(name: "Boss 3 运动会 Boss 3 Surprising Claw Phase",
            eventType: EventTypeEnum.Tether,
            eventCondition: ["Id:regex:^(0011)$"])]
        public async void Boss3_SurprisingClawPhase(Event @event, ScriptAccessory accessory)
        {

            if (@event.TargetId != (ulong)accessory.Data.Me) return;
            accessory.Log.Debug($"Actived! => Boss 3 Surprising Claw Phase");

            bool isMeGetClaw = false;
            bool isMyObjectAtLeft = false;
            Vector3 originPos = new(-200, -200, 0);

            ulong sourceId = @event.SourceId;
            IGameObject? sourceObj = accessory.Data.Objects.SearchById(sourceId);
            if (sourceObj is not null)
            {
                isMeGetClaw = sourceObj.DataId == (uint)0x4064 || sourceObj.DataId == (uint)0x406C;
                Vector3 _pos = sourceObj.Position;
                if (boss3_rad_distance.Count > 0)
                {
                    _pos = Util.RotatePointInFFXIVCoordinate(sourceObj.Position, originPos, -0.5f * MathF.PI - boss3_rad_distance[0][0]);
                }
                isMyObjectAtLeft = _pos.X < originPos.X;
            }

            //模板以1点 -0.25π 为新北点
            Vector3 claw_startTemplate = new(-200 + 13, -200, -13);
            Vector3 claw_endTemplate = new(-200 - 13, -200, 13);
            Vector3 missile_startTemplate = new(-200, -200, 0);
            Vector3 missile_endTemplateLeft = new(-200 - 13, -200, -13);
            Vector3 missile_endTemplateRight = new(-200 + 13, -200, 13);

            //绘制,如果是爪子则添加一个中途导航点
            List<float[]> myPointsList = new List<float[]>();

            float _rot = boss3_rad_distance[0][0] + 0.25f * MathF.PI;
            Vector3 _myStartPoint = isMeGetClaw ? claw_startTemplate : missile_startTemplate;
            Vector3 myStartPoint = Util.RotatePointInFFXIVCoordinate(_myStartPoint, originPos, _rot);
            Vector3 _myEndPoint = isMeGetClaw ? claw_endTemplate : missile_endTemplateLeft;
            Vector3 myEndPoint = Util.RotatePointInFFXIVCoordinate(_myEndPoint, originPos, _rot);
            if ((!isMeGetClaw) && isMyObjectAtLeft)
            {
                _myEndPoint = missile_endTemplateRight;
                myEndPoint = Util.RotatePointInFFXIVCoordinate(_myEndPoint, originPos, _rot);
            }
            //添加起始点
            myPointsList.Add(new float[] { myStartPoint.X, myStartPoint.Y, myStartPoint.Z, 0, 8500 });
            //如果是爪则添加拐点
            if (isMeGetClaw)
            {
                myPointsList[0][4] = 4500;
                //添加拐点
                Vector3 _point = Util.RotatePointInFFXIVCoordinate(myStartPoint, originPos, isMyObjectAtLeft ? 0.3f * MathF.PI : -0.3f * MathF.PI);
                myPointsList.Add(new float[] { _point.X, _point.Y, _point.Z, 0, 3000 });
            }
            //添加结束点
            myPointsList.Add(new float[] { myEndPoint.X, myEndPoint.Y, myEndPoint.Z, 0, 4000 });
            MultiDisDraw(myPointsList, accessory);
            accessory.Log.Debug($"Boss 3 Surprising Claw Phase : my order number in party => {1 + accessory.GetMyIndex()}");
            accessory.Log.Debug($"Boss 3 Surprising Claw Phase :isMeGetClaw => {isMeGetClaw}");
            accessory.Log.Debug($"Boss 3 Surprising Claw Phase :isMyObjectAtLeft => {isMyObjectAtLeft}");
            accessory.Log.Debug($"Boss 3 Surprising Claw Phase :new North => {boss3_rad_distance[0][0]}");
        }
        
        [ScriptMethod(name: "Boss 3 开心扳机安全区 Boss 3 Trigger Happy Safe Zone", eventType: EventTypeEnum.StartCasting, eventCondition: ["ActionId:regex:^(35207|35208)$"])]
        public void Boss3_TriggerHappySafeZone(Event @event, ScriptAccessory accessory)
        {
            //安全区为一个读条35207的boss分身,面向的一个60度扇形
            DrawPropertiesEdit dpFan = accessory.GetDrawPropertiesEdit(@event.GetSourceId(), new(20), 4600, true);
            dpFan.Radian = MathF.PI / 3.0f;
            dpFan.Color = accessory.Data.DefaultSafeColor.WithW(3.5f);
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Fan, dpFan);

        }

        /*
            移动命令 前 3538
            移动命令 后 3539
            移动命令 左 3540
            移动命令 右 3541
            
        */
        [ScriptMethod(name: "Boss 3 移动命令目的地提示 Boss 3 Forward March Hint ", eventType: EventTypeEnum.StatusAdd, eventCondition: ["StatusID:regex:^(3538|3539|3540|3541)$"])]
        public void Boss3_ForwardMarchHint(Event @event, ScriptAccessory accessory)
        {

            if(@event.GetTargetId() != accessory.Data.Me)
            {
                return;
            }
            float[] rad = new float[]
            {
                0,
                MathF.PI,
                0.5f * MathF.PI,
                -0.5f * MathF.PI
            };

            DrawPropertiesEdit dpDis = accessory.GetDrawPropertiesEdit(accessory.Data.Me,new (0.7f,11.5f),5900,false);
            dpDis.Rotation = rad[@event.GetStatusID() - 3538];
            dpDis.Delay = @event.GetDurationMilliseconds() - 6000;
            dpDis.Color = accessory.Data.DefaultDangerColor.WithW(1.5f);
            if (ShowAreas) accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, dpDis);
        
        }

        [ScriptMethod(name: "Boss 3 飞针 Boss 3 Needles", eventType: EventTypeEnum.AddCombatant, eventCondition: ["DataId:regex:^(16479|16487)$"])]
        public void Boss3_Needles(Event @event, ScriptAccessory accessory)
        {
           if (ShowAreas) accessory.FastDraw(DrawTypeEnum.Rect,@event.GetSourceId(),new(2, 40),new (5000,6000),false);
        }
        #endregion

        private void MultiDisDraw(List<float[]> pointsList, ScriptAccessory accessory,bool allowLead=true)
        {
            lastGuide=Environment.TickCount64;
            Vector4 colorGoNow = GuideColor_GoNow.V4.WithW(GuideColorDensity);
            Vector4 colorGoLater = GuideColor_GoLater.V4.WithW(GuideColorDensity);
            if(boss3_fireSpreadRotation.Count == 3){
                colorGoNow = colorGoNow.WithW(colorGoNow.W + 12);
                colorGoLater = colorGoLater.WithW(colorGoLater.W + 12);
            }
            float _width = Guide_Width > 0.09f ? Guide_Width : 0.1f;
            _width = _width < 10.01f ? _width : 10f;
            if (ShowGuide) accessory.DrawWaypoints(pointsList,new(_width,_width * 0.5f + 0.1f),0,colorGoNow,colorGoLater);
            ScheduleAutoMove(pointsList, accessory,allowLead);
        }

        // 三种移动方式共用同一套指路时间。切换方式会作废旧任务，避免把走路队列变成 TP。
        private void ScheduleAutoMove(List<float[]> pointsList, ScriptAccessory accessory,bool allowLead)
        {
            int generation = Interlocked.Increment(ref _autoMoveGeneration);
            if (PreviewOnly || AutoMoveBackend == AutoMoveBackendEnum.Off || pointsList == null || pointsList.Count == 0)
            {
                return;
            }

            long guideStartTimeMillis = 0;
            bool firstValidPoint = true;
            for (int i = 0; i < pointsList.Count; ++i)
            {
                float[] point = pointsList[i];
                if (point == null || point.Length < 5)
                {
                    break;
                }

                long targetAt = guideStartTimeMillis + (long)point[3];
                long delay = targetAt - (allowLead?Math.Clamp(AutoMoveLeadMs,0,5000):0);
                if (delay < 0)
                {
                    delay = 0;
                }

                Vector3 target = new(point[0], point[1], point[2]);
                int pointGeneration = generation;
                bool isFirst = firstValidPoint;
                bool stopFirst = isFirst && delay == 0;

                if (isFirst && delay > 0)
                {
                    accessory.Method.RunOnMainThreadAsync(() =>
                    {
                        if (pointGeneration == Volatile.Read(ref _autoMoveGeneration)
                            && AutoMoveBackend != AutoMoveBackendEnum.Off)
                        {
                            if (!StopAutoMove(accessory)) CancelMovePlan(pointGeneration);
                        }
                    });
                }

                if (delay == 0)
                {
                    accessory.Method.RunOnMainThreadAsync(() =>
                        ExecuteAutoMove(pointGeneration, target, accessory, stopFirst));
                }
                else
                {
                    long delayed = delay;
                    accessory.Method.RunDelayed((int)Math.Min(delayed, int.MaxValue), () =>
                    {
                        if (pointGeneration != Volatile.Read(ref _autoMoveGeneration))
                        {
                            return;
                        }
                        accessory.Method.RunOnMainThreadAsync(() =>
                            ExecuteAutoMove(pointGeneration, target, accessory, false));
                    });
                }

                guideStartTimeMillis = targetAt + (long)point[4];
                firstValidPoint = false;
            }

            if (firstValidPoint)
            {
                accessory.Method.RunOnMainThreadAsync(() =>
                {
                    if (generation == Volatile.Read(ref _autoMoveGeneration)
                        && AutoMoveBackend != AutoMoveBackendEnum.Off)
                    {
                        StopAutoMove(accessory);
                    }
                });
            }
        }

        private void ExecuteAutoMove(int generation, Vector3 target, ScriptAccessory accessory, bool stopFirst,bool windOnly=false)
        {
            if (generation != Volatile.Read(ref _autoMoveGeneration) || movementFailed)
            {
                return;
            }

            AutoMoveBackendEnum backend = AutoMoveBackend;
            if (PreviewOnly || backend == AutoMoveBackendEnum.Off || !ReadyForGuide(accessory,windOnly,out var player) || !LocalPoint(player.Position,target))
            {
                CancelMovePlan(generation);
                return;
            }

            try
            {
                if (stopFirst)
                {
                    if (!StopAutoMove(accessory))
                    {
                        CancelMovePlan(generation);
                        return;
                    }
                    if (generation != Volatile.Read(ref _autoMoveGeneration) || backend != AutoMoveBackend)
                    {
                        return;
                    }
                }

                if (backend == AutoMoveBackendEnum.FAMoveTP)
                {
                    if (Vector2.Distance(XZ(player.Position),XZ(target)) <= Math.Clamp(AutoMoveTolerance,0.1f,0.5f)) return;
                    bool ok = Dispatch(FaMoveInterface(), generation, target, BattleId(accessory, player.Position));
                    if (!ok) WarnFaMove(accessory, "本轮 TP");
                    else if (AutoMoveDebugLog)
                        accessory.Log.Debug($"[AutoMove] FA Move TP {target} keepY={FaMoveKeepY}");
                    return;
                }

                float tolerance = Math.Max(0.02f, AutoMoveTolerance);
                if (backend == AutoMoveBackendEnum.KodakkuNative)
                {
                    bool started = accessory.Method.MoveTo(target, tolerance, AutoMoveCancelOnManualInput);
                    if (started) _walkingBackend = backend;
                    if (AutoMoveDebugLog)
                    {
                        accessory.Log.Debug($"[AutoMove] Kodakku MoveTo ({target.X:F2},{target.Z:F2}) tolerance={tolerance:F2} started={started}");
                    }
                }
                else if (backend == AutoMoveBackendEnum.PromeRotationGreenMove)
                {
                    _walkingBackend = backend;
                    GreenMoveToPoint(target, accessory, tolerance);
                }
            }
            catch (Exception ex)
            {
                if (backend == AutoMoveBackendEnum.FAMoveTP)
                {
                    movementFailed=true;
                    CancelMovePlan(generation);
                    WarnFaMove(accessory, "本轮 TP", ex);
                    return;
                }
                if (AutoMoveDebugLog)
                {
                    accessory.Log.Debug($"[AutoMove] failed: {ex}");
                }
            }
        }

        private static Dalamud.Plugin.IDalamudPluginInterface FaMoveInterface() =>
            (Dalamud.Plugin.IDalamudPluginInterface)GetKodakkuPluginInterface();

        private void CancelMovePlan(int generation) =>
            Interlocked.CompareExchange(ref _autoMoveGeneration, unchecked(generation + 1), generation);

        internal bool TryTeleport(Dalamud.Plugin.IDalamudPluginInterface pi, int generation, Vector3 target)
        {
            if (generation != Volatile.Read(ref _autoMoveGeneration)
                || PreviewOnly || AutoMoveBackend != AutoMoveBackendEnum.FAMoveTP) return false;
            bool success = false;
            try
            {
                if (!float.IsFinite(target.X) || !float.IsFinite(target.Z)) return false;
                success = FaMoveKeepY
                    ? pi.GetIpcSubscriber<float, float, bool>("FAMove.TeleportXZ").InvokeFunc(target.X, target.Z)
                    : float.IsFinite(target.Y) && pi.GetIpcSubscriber<float, float, float, bool>("FAMove.Teleport")
                        .InvokeFunc(target.X, target.Y, target.Z);
                return success;
            }
            finally
            {
                // IPC 返回 false 或抛出异常时，不允许之后的拐点在半途恢复执行。
                if (!success) CancelMovePlan(generation);
            }
        }

        private void WarnFaMove(ScriptAccessory accessory, string action, Exception ex = null)
        {
            accessory.Log.Error($"[FA Move] 已取消{action}。{ex?.GetBaseException().Message ?? "IPC 拒绝执行或参数无效"}");
            if (_warnedFaMove) return;
            _warnedFaMove = true;
        }

        private bool StopAutoMove(ScriptAccessory accessory)
        {
            try
            {
                // 切换到 TP 后仍要停止本脚本上一次启动的走路，TP 本身没有持续队列。
                if (_walkingBackend==AutoMoveBackendEnum.Off && PreviewOnly) return true;
                var backend = _walkingBackend == AutoMoveBackendEnum.Off ? AutoMoveBackend : _walkingBackend;
                if (backend == AutoMoveBackendEnum.KodakkuNative)
                {
                    accessory.Method.StopMove();
                }
                else if (backend == AutoMoveBackendEnum.PromeRotationGreenMove)
                {
                    if (PromeRotationClearQueueBeforeMove)
                    {
                        GreenMoveClearQueue();
                    }
                    GreenMoveStop();
                }
                _walkingBackend = AutoMoveBackendEnum.Off;
                return true;
            }
            catch (Exception ex)
            {
                accessory.Log.Error($"[AutoMove] 无法停止上一段走路，已暂停切换：{ex.GetBaseException().Message}");
                return false;
            }
        }

        private void GreenMoveToPoint(Vector3 target, ScriptAccessory accessory, float tolerance)
        {
            try
            {
                InvokeGreenMove6(
                    "MoveToPoint",
                    ref _greenMoveToPointSub,
                    ref _greenMoveToPointInvoke,
                    target,
                    tolerance,
                    PromeRotationSpeedMultiplier > 0f ? PromeRotationSpeedMultiplier : 1f,
                    PromeRotationIgnoreY,
                    Math.Max(0, PromeRotationMaxCastWaitMs),
                    PromeRotationWaitForQueuedCast);

                if (AutoMoveDebugLog)
                {
                    accessory.Log.Debug($"[AutoMove] GreenMove MoveToPoint ({target.X:F2},{target.Z:F2})");
                }
            }
            catch (Exception ex)
            {
                WarnGreenMoveFailure(accessory, ex);
            }
        }

        private void GreenMoveClearQueue()
        {
            InvokeGreenMoveAction0("ClearQueue", ref _greenMoveClearQueueSub, ref _greenMoveClearQueueInvoke);
        }

        private void GreenMoveStop()
        {
            InvokeGreenMoveAction0("Stop", ref _greenMoveStopSub, ref _greenMoveStopInvoke);
        }

        private void WarnGreenMoveFailure(ScriptAccessory accessory, Exception ex)
        {
            if (AutoMoveDebugLog)
            {
                accessory.Log.Debug($"GreenMove IPC failed: {ex}");
            }
            if (_warnedGreenMove)
            {
                return;
            }
            _warnedGreenMove = true;
        }

        private static void InvokeGreenMove6<T1>(
            string name,
            ref object sub,
            ref MethodInfo invoke,
            T1 arg1,
            float tolerance,
            float speed,
            bool ignoreY,
            int maxCastWaitMs,
            bool waitForQueuedCast)
        {
            if (sub == null || invoke == null)
            {
                sub = CreateSubscriber<T1, float, float, bool, int, bool, object>(GreenMovePrefix + name);
                invoke = sub.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "InvokeAction" && m.GetParameters().Length == 6)
                    ?? throw new MissingMethodException($"{name} missing InvokeAction.");
            }

            try
            {
                invoke.Invoke(sub, new object[] { arg1, tolerance, speed, ignoreY, maxCastWaitMs, waitForQueuedCast });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }

        private static void InvokeGreenMoveAction0(string name, ref object sub, ref MethodInfo invoke)
        {
            if (sub == null || invoke == null)
            {
                string fullName = GreenMovePrefix + name;
                sub = CreateSubscriber<object>(fullName);
                invoke = sub.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "InvokeAction" && m.GetParameters().Length == 0)
                    ?? throw new MissingMethodException($"{name} missing InvokeAction.");
            }

            try
            {
                invoke.Invoke(sub, Array.Empty<object>());
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                throw ex.InnerException;
            }
        }

        private static object CreateSubscriber<TRet>(string fullName)
        {
            object pluginInterface = GetKodakkuPluginInterface();
            MethodInfo method = pluginInterface.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "GetIpcSubscriber" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
            if (method == null)
            {
                throw new MissingMethodException("GetIpcSubscriber<TRet> not found.");
            }
            return method.MakeGenericMethod(typeof(TRet)).Invoke(pluginInterface, new object[] { fullName })
                ?? throw new InvalidOperationException($"{fullName} subscriber is null.");
        }

        private static object CreateSubscriber<T1, T2, T3, T4, T5, T6, TRet>(string fullName)
        {
            object pluginInterface = GetKodakkuPluginInterface();
            MethodInfo method = pluginInterface.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "GetIpcSubscriber" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 7);
            if (method == null)
            {
                throw new MissingMethodException("GetIpcSubscriber<T1...TRet> not found.");
            }
            return method.MakeGenericMethod(typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(TRet))
                .Invoke(pluginInterface, new object[] { fullName })
                ?? throw new InvalidOperationException($"{fullName} subscriber is null.");
        }

        private static object GetKodakkuPluginInterface()
        {
            Type serviceType = typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service")
                ?? throw new TypeLoadException("KodakkuAssist.Data.Service not found.");
            PropertyInfo prop = serviceType.GetProperty("PluginInterface", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new MissingMemberException("KodakkuAssist.Data.Service.PluginInterface not found.");
            return prop.GetValue(null)
                ?? throw new InvalidOperationException("KodakkuAssist PluginInterface is null.");
        }

        private const string GreenMovePrefix = "PromeRotation.GreenMove.";

        private bool IsInSuppress(int suppressMillisecond,string methodName) {
            lock(_lock){
                return TsingUtilities.IsInSuppress(invokeTimestamp, methodName, suppressMillisecond);
            }
        }
        private async Task<bool> DelayMillisecond(int delayMillisecond){
            return await TsingUtilities.DelayMillisecond(delayMillisecond,cancellationTokenSource.Token);
        }
    }

    #region 拓展方法
    public static class ScriptExtensions_Tsing
    {

        //获取id
        private static bool ParseHexId(string? idStr, out uint id)
        {
            id = 0;
            if (string.IsNullOrEmpty(idStr)) return false;
            try
            {
                var idStr2 = idStr.Replace("0x", "");
                id = uint.Parse(idStr2, System.Globalization.NumberStyles.HexNumber);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
        private static string notFound_v3 = JsonConvert.SerializeObject(new Vector3(-404, -404, -404));
        public static uint GetActionId(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["ActionId"] ?? "0");
        }
        public static uint GetSourceId(this Event @event)
        {
            return ParseHexId(@event["SourceId"], out uint id) ? id : 0;
        }
        public static uint GetSourceDataId(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["SourceDataId"] ?? "0");
        }
        public static uint GetDataId(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["DataId"] ?? "0");
        }

        public static uint GetTargetId(this Event @event)
        {
            return ParseHexId(@event["TargetId"], out uint id) ? id : 0;
        }
        public static uint GetTargetDataId(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["TargetDataId"] ?? "0");
        }

        public static uint GetTargetIndex(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["TargetIndex"] ?? "0");
        }

        public static Vector3 GetSourcePosition(this Event @event)
        {
            return JsonConvert.DeserializeObject<Vector3>(@event["SourcePosition"] ?? notFound_v3);
        }

        public static Vector3 GetTargetPosition(this Event @event)
        {
            return JsonConvert.DeserializeObject<Vector3>(@event["TargetPosition"] ?? notFound_v3);
        }

        public static Vector3 GetEffectPosition(this Event @event)
        {
            return JsonConvert.DeserializeObject<Vector3>(@event["EffectPosition"] ?? notFound_v3);
        }

        public static float GetSourceRotation(this Event @event)
        {
            return JsonConvert.DeserializeObject<float>(@event["SourceRotation"] ?? "404.404");
        }

        public static float GetTargetRotation(this Event @event)
        {
            return JsonConvert.DeserializeObject<float>(@event["TargetRotation"] ?? "404.404");
        }

        public static string GetSourceName(this Event @event)
        {
            return @event["SourceName"] ?? "notFound" ;
        }

        public static string GetTargetName(this Event @event)
        {
            return @event["TargetName"] ?? "notFound" ;
        }
        /*
        当玩家给自己附加一个永续状态时(比如坦克的盾姿,PVP中的冲刺)
        @event["DurationMilliseconds"]的返回值是"18446744073709551615",这个值会导致抛出一个异常
        */
        public static uint GetDurationMilliseconds(this Event @event)
        {
            string _dm = @event["DurationMilliseconds"];
            _dm = _dm.Length < 10 ? _dm : "404404404";
            return JsonConvert.DeserializeObject<uint>(_dm);
        }

        public static uint GetIndex(this Event @event)
        {
            return ParseHexId(@event["Index"], out uint id) ? id : 404;
        }

        public static uint GetState(this Event @event)
        {
            return ParseHexId(@event["State"], out uint id) ? id : 0;
        }

        public static uint GetDirectorId(this Event @event)
        {
            return ParseHexId(@event["DirectorId"], out uint id) ? id : 404;
        }

        public static uint GetStatusID(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["StatusID"] ?? "0");
        }

        public static uint GetStackCount(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["StackCount"] ?? "404");
        }

        public static uint GetParam(this Event @event)
        {
            return JsonConvert.DeserializeObject<uint>(@event["Param"] ?? "404");
        }

        public static uint GetIconId(this Event @event)
        {
            return ParseHexId(@event["Id"], out uint id) ? id : 0;
        }


        //获取小队成员的队伍序号
        public static int GetIndexInParty (this ScriptAccessory accessory,uint entityId)
        {
            return accessory.Data.PartyList.IndexOf(entityId);
        }
        public static int GetMyIndex(this ScriptAccessory accessory)
        {
            return accessory.GetIndexInParty(accessory.Data.Me);
        }

        //获取小队列表
        public static IEnumerable<IBattleChara> GetPartyEntities(this ScriptAccessory accessory)
        {
            return accessory.Data.Objects.Where(obj => obj is IBattleChara && accessory.Data.PartyList.Contains(obj.EntityId)).Select(obj => (IBattleChara)obj);
        }

        public static IEnumerable<IGameObject> GetEntitiesByDataId(this ScriptAccessory accessory,uint dataId)
        {
            return accessory.Data.Objects.Where(obj => obj is IGameObject && obj?.DataId == dataId);
        }
        public static List<uint> GetEntityIdsByDataId(this ScriptAccessory accessory,uint dataId)
        {
            return accessory.GetEntitiesByDataId(dataId).Select(obj => (obj?.EntityId) ?? 0).ToList();
        }
        public static Dictionary<uint,IGameObject?> GetEntitiesByIdsList(this ScriptAccessory accessory,List<uint> idsList)
        {
            Dictionary<uint,IGameObject?> dict = new Dictionary<uint,IGameObject?>();
            foreach (uint id in idsList){
                dict[id] = accessory.Data.Objects.SearchByEntityId(id);
            }
            return dict;
        }

        //获取某个特定实体某个特定status的信息
        public static Status? GetStatusInfo(this ScriptAccessory accessory,uint entityId, uint statusId)
        {
            Status statusInfo = null;

            if(accessory.Data.Objects.SearchByEntityId(entityId) is IBattleChara entityObject && entityObject.Address!=IntPtr.Zero)
            {
                unsafe
                {
                    FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* charaStruct = (FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)entityObject.Address;
                    StatusList statusList = StatusList.CreateStatusListReference((nint)(charaStruct->GetStatusManager()));
                    foreach (Status status in statusList)
                    {
                        if (status.StatusId == statusId)
                        {
                            statusInfo = status;
                            break;
                        }
                    }
                }

            }
            return statusInfo;
        }

        //根据statusId获得持有该status的实体的列表
        public static List<uint> whoGetStatus(this ScriptAccessory accessory,uint statusId)
        {
            List<uint> objectIdsList = new List<uint>();
            foreach (IGameObject entityObject in accessory.Data.Objects)
            {  //IBattleChara
                //subKind 4(玩家) 9(战斗NPC) 5,11(敌对怪物)
                if (Array.Exists(new byte[] { 4, 9, 5, 11 }, subKind => subKind == entityObject.SubKind))
                {
                    if(accessory.GetStatusInfo(entityObject.EntityId,statusId) != null)
                    {
                        objectIdsList.Add(entityObject.EntityId);
                    }
                }
            }
            return objectIdsList;
        }
        public static bool isEntityGetStatus(this ScriptAccessory accessory,uint entityId,uint statusId)
        {
            return (accessory.whoGetStatus(statusId) ?? new List<uint>()).Contains(entityId);
        }
        public static bool isMeGetStatus(this ScriptAccessory accessory,uint statusId)
        {
            return accessory.isEntityGetStatus(accessory.Data.Me,statusId);
        }
        public static List<uint> whoGetStatusInParty(this ScriptAccessory accessory,uint statusId)
        {
            return accessory.whoGetStatus(statusId).Intersect(accessory.Data.PartyList).ToList();
        }
        public static List<uint> whoGetStatusInPartyWithoutMe(this ScriptAccessory accessory,uint statusId)
        {
            return accessory.whoGetStatusInParty(statusId).Except(new List<uint> { accessory.Data.Me }).ToList();
        }
        public static List<uint> whoNotGetStatusInParty(this ScriptAccessory accessory,uint statusId)
        {
            return accessory.Data.PartyList.Except(accessory.whoGetStatusInParty(statusId)).ToList();
        }
        public static List<uint> whoNotGetStatusInPartyWithoutMe(this ScriptAccessory accessory,uint statusId)
        {
            return accessory.whoNotGetStatusInParty(statusId).Except(new List<uint> { accessory.Data.Me }).ToList();
        }

        //颜色, 颜色内部的4个参数 R,G,B,density(颜色浓度,非透明度)
        public enum ColorType {
            Red,Pink,Cyan,Orange
        }
        private static readonly Dictionary<ColorType, ScriptColor> colors = new Dictionary<ColorType, ScriptColor>
        {
            { ColorType.Red, new ScriptColor { V4 = new Vector4(1.0f, 0f, 0f, 1.0f) } },
            { ColorType.Pink, new ScriptColor { V4 = new Vector4(1f, 0f, 1f, 1.0f) } },
            { ColorType.Cyan, new ScriptColor { V4 = new Vector4(0f, 1f, 0.8f, 1.0f) } },
            { ColorType.Orange, new ScriptColor { V4 = new Vector4(1f, 0.8f, 0f, 1.5f) } },
        };
        public static ScriptColor GetColor(this ScriptAccessory accessory, ColorType colorType)
        {
            return colors[colorType];
        }
        //快捷绘图参数和快捷绘图

        public static DrawPropertiesEdit GetDrawPropertiesEdit(this ScriptAccessory accessory,string name,object position, Vector2 scale, long delay, long destoryAt,Vector4 color)
        {
            DrawPropertiesEdit drawPropertiesEdit= accessory.Data.GetDefaultDrawProperties();
            drawPropertiesEdit.Name = "FA_Alo_" + name;
            switch (position)
            {
                case Vector3 position_v3:
                    drawPropertiesEdit.Position = position_v3;
                    break;
                case ulong position_id_ulong:
                    drawPropertiesEdit.Owner = position_id_ulong;
                    drawPropertiesEdit.Position = null;
                    break;
                case uint position_id:
                    drawPropertiesEdit.Owner = position_id;
                    drawPropertiesEdit.Position = null;
                    break;
                default:
                    accessory.Log.Debug($"parm type error : position =>{position}");
                    break;
            }
            drawPropertiesEdit.Scale = scale;
            drawPropertiesEdit.Delay = delay;
            drawPropertiesEdit.DestoryAt = destoryAt;
            drawPropertiesEdit.Color = color;
            //drawPropertiesEdit.TargetColor = targetColor;
            return drawPropertiesEdit;
        }
        public static DrawPropertiesEdit GetDrawPropertiesEdit(this ScriptAccessory accessory,object position, Vector2 scale, long destoryAt, bool isSafe)
        {
            return accessory.GetDrawPropertiesEdit(Guid.NewGuid().ToString(),position,scale,0,destoryAt
            ,isSafe?accessory.Data.DefaultSafeColor:accessory.Data.DefaultDangerColor);
        }
        public static void FastDraw(this ScriptAccessory accessory,DrawTypeEnum drawType,object position,Vector2 scale, Vector2 delay_destoryAt, bool isSafe){
            DrawPropertiesEdit drawPropertiesEdit = accessory.GetDrawPropertiesEdit(position,scale,(long)delay_destoryAt.Y,isSafe);
            drawPropertiesEdit.Delay = (long)delay_destoryAt.X;
            if(drawType == DrawTypeEnum.Displacement && (position is Vector3)){
                //如果是画指向, 且postion为Vector3
                drawPropertiesEdit.Owner = accessory.Data.Me;
                drawPropertiesEdit.Position = null;
                drawPropertiesEdit.ScaleMode |= ScaleMode.YByDistance;
                drawPropertiesEdit.TargetPosition = (Vector3)position;
            }
            //accessory.Log.Debug($"FastDraw {drawType.ToString()} :{drawPropertiesEdit.ToString()}");
            accessory.Method.SendDraw(DrawModeEnum.Default, drawType, drawPropertiesEdit);
        }
        public static void FastDraw(this ScriptAccessory accessory,DrawTypeEnum drawType,object position,Vector2 scale, Vector2 delay_destoryAt, Vector4 color){
            DrawPropertiesEdit drawPropertiesEdit = accessory.GetDrawPropertiesEdit(position,scale,(long)delay_destoryAt.Y,true);
            drawPropertiesEdit.Delay = (long)delay_destoryAt.X;
            if(drawType == DrawTypeEnum.Displacement && (position is Vector3)){
                //如果是画指向, 且postion为Vector3
                drawPropertiesEdit.Owner = accessory.Data.Me;
                drawPropertiesEdit.Position = null;
                drawPropertiesEdit.ScaleMode |= ScaleMode.YByDistance;
                drawPropertiesEdit.TargetPosition = (Vector3)position;
            }
            drawPropertiesEdit.Color = color;
            //accessory.Log.Debug($"FastDraw {drawType.ToString()} :{drawPropertiesEdit.ToString()}");
            accessory.Method.SendDraw(DrawModeEnum.Default, drawType, drawPropertiesEdit);
        }
        public static void FastDrawDisplacement(this ScriptAccessory accessory,Vector3[] twoPosition,Vector2 scale, long destoryAt, Vector4 color)
        {
            if(twoPosition.Length == 2){
                DrawPropertiesEdit drawPropertiesEdit = accessory.GetDrawPropertiesEdit(twoPosition[0],scale,destoryAt,true);
                drawPropertiesEdit.TargetPosition = twoPosition[1];
                drawPropertiesEdit.Color = color;
                accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, drawPropertiesEdit);
            }
        }
        public static void DrawWaypoints(this ScriptAccessory accessory,List<float[]> pointsList,Vector2 width_radius, long baseDelayMillis, Vector4 color_goNow, Vector4 color_goLater)
        {
            long guideStartTimeMillis = baseDelayMillis;
            string guid = Guid.NewGuid().ToString();
            for (int i = 0; i < pointsList.Count; i++)
            {
                if(pointsList[i].Length < 5){
                    accessory.Log.Debug($"pointsList[{i}]’s length < 5");
                    break;
                }
                int count = 0;
                string name = $"DrawWaypoints go now {i} : {guid}";

                //go now 部分
                DrawPropertiesEdit drawPropertiesEdit_goNow = accessory.GetDrawPropertiesEdit(
                    name + count++
                    ,accessory.Data.Me
                    ,new (width_radius.X)
                    ,guideStartTimeMillis + (int)pointsList[i][3] - Math.Sign(i) * 270
                    ,(int)pointsList[i][4] - 100
                    ,color_goNow);
                drawPropertiesEdit_goNow.ScaleMode |= ScaleMode.YByDistance;
                drawPropertiesEdit_goNow.TargetPosition = new Vector3(pointsList[i][0], pointsList[i][1], pointsList[i][2]);
                accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, drawPropertiesEdit_goNow);
            
                if(width_radius.Y > 0)
                {
                    DrawPropertiesEdit drawPropertiesEdit_goNowEndCircle = accessory.GetDrawPropertiesEdit(
                    name + count++
                    ,drawPropertiesEdit_goNow.TargetPosition
                    ,new(width_radius.Y)
                    ,drawPropertiesEdit_goNow.Delay
                    ,drawPropertiesEdit_goNow.DestoryAt
                    ,color_goNow);
                    accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Circle, drawPropertiesEdit_goNowEndCircle);
                }
                //如果当前点位不是第一个点位，则进行go later部分
                if( i >= 1)
                {
                    DrawPropertiesEdit drawPropertiesEdit_goLater = accessory.GetDrawPropertiesEdit(
                        name + count++
                        ,new Vector3 (pointsList[i - 1][0], pointsList[i - 1][1], pointsList[i - 1][2])
                        ,new (width_radius.X)
                        ,baseDelayMillis + (int)pointsList[0][3]
                        ,guideStartTimeMillis - (baseDelayMillis + (int)pointsList[0][3]) - 100
                        ,color_goLater);
                    drawPropertiesEdit_goLater.TargetPosition = new Vector3 (pointsList[i][0], pointsList[i][1], pointsList[i][2]);
                    drawPropertiesEdit_goLater.ScaleMode |= ScaleMode.YByDistance;
                    accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Displacement, drawPropertiesEdit_goLater);

                    if(width_radius.Y > 0)
                    {
                        DrawPropertiesEdit drawPropertiesEdit_goLaterEndCircle = accessory.GetDrawPropertiesEdit(
                        name + count++
                        ,drawPropertiesEdit_goLater.TargetPosition
                        ,new(width_radius.Y)
                        ,drawPropertiesEdit_goLater.Delay
                        ,drawPropertiesEdit_goLater.DestoryAt - 100
                        ,color_goLater);
                        accessory.Method.SendDraw(DrawModeEnum.Default, DrawTypeEnum.Circle, drawPropertiesEdit_goLaterEndCircle);
                    }
                }
                //为下一个点准备开始时间节点(guideStartTimeMillis为当前点全部指路的结束时间点)
                guideStartTimeMillis = guideStartTimeMillis + (int)pointsList[i][3] + (int)pointsList[i][4];
            }
        }

        /*
        画一组面向机制的指示
        1.由最终面向目标区域指示+当前面向指示两部分组成
        2.最终面向目标区域，由 1个donut绘图+1个fan绘图+2个line绘图 组成，像一块披萨，但是中部被挖去一个扇形
        3.当前面向指示由1个donut绘图组成，构成上述中披萨被挖去的中部扇形部分
        4.是否可以做到当前面向的扇形颜色，在处在安全区和不处在安全区时，两种不同的颜色?
        */ 
        public static void DrawTurnTowards(this ScriptAccessory accessory,object position,Vector3 towardsDonutScale_radAndRotation, Vector2 palyerDonutScale,Vector2 delay_destoryAt,Vector4 color,bool palyerDonutOn)
        {
            //1.绘制中缺披萨部分
            //KOD中的弧度增方向似乎遵从笛卡尔坐标系中的弧度增方向，与狒狒坐标系中的弧度增方向相反
            Vector3 pizzaDp = towardsDonutScale_radAndRotation;
            DrawPropertiesEdit dptt1 = accessory.GetDrawPropertiesEdit(position,new (pizzaDp.X),(long)delay_destoryAt.Y,true);
            dptt1.Owner = accessory.Data.Me;
            dptt1.Delay = (long)delay_destoryAt.X;
            dptt1.InnerScale = new (palyerDonutScale.X);
            dptt1.Radian = pizzaDp.Y;
            dptt1.Rotation = - pizzaDp.Z;
            dptt1.Color = color;
            switch (position)
            {
                case Vector3 position_v3:
                    dptt1.Position = null;
                    dptt1.TargetPosition = position_v3;
                    break;
                case uint position_id:
                    dptt1.TargetObject = position_id;
                    break;
                default:
                    accessory.Log.Debug($"parm type error : position =>{position}");
                    break;
            }
            accessory.Method.SendDraw(DrawModeEnum.Vfx, DrawTypeEnum.Donut, dptt1);
            dptt1.Scale = new (palyerDonutScale.Y);
            accessory.Method.SendDraw(DrawModeEnum.Vfx, DrawTypeEnum.Fan, dptt1);
            dptt1.Scale = new (2,pizzaDp.X);
            dptt1.Rotation = - pizzaDp.Z + 0.5f * pizzaDp.Y;
            accessory.Method.SendDraw(DrawModeEnum.Vfx, DrawTypeEnum.Line, dptt1);
            dptt1.Rotation = - pizzaDp.Z - 0.5f * pizzaDp.Y;
            accessory.Method.SendDraw(DrawModeEnum.Vfx, DrawTypeEnum.Line, dptt1);

            //绘制人物面向扇形部分, 有时候有一个机制由多个引导面向
            if(palyerDonutOn){
                DrawPropertiesEdit dptt2 = accessory.GetDrawPropertiesEdit(accessory.Data.Me,new (palyerDonutScale.X),(long)delay_destoryAt.Y,true);
                dptt2.Delay = (long)delay_destoryAt.X;
                dptt2.InnerScale = new (palyerDonutScale.Y);
                dptt2.Radian = pizzaDp.Y - 0.02f;
                dptt2.Color = color;
                accessory.Method.SendDraw(DrawModeEnum.Vfx, DrawTypeEnum.Donut, dptt2);
            }
        }
    }
    #endregion

    #region 工具类
    public static class TsingUtilities
    {

        
        public static float DistanceBetweenTwoPoints(Vector3 point1,Vector3 point2)
        {
            float x = point1.X - point2.X;
            float y = point1.Y - point2.Y;
            float z = point1.Z - point2.Z;
            return MathF.Sqrt(MathF.Pow(x, 2) + MathF.Pow(y, 2) + MathF.Pow(z, 2));
        }

        public static float DistanceBetweenTwoPoints(Vector2 point1,Vector2 point2)
        {
            float x = point1.X - point2.X;
            float y = point1.Y - point2.Y;
            return MathF.Sqrt(MathF.Pow(x, 2) + MathF.Pow(y, 2));
        }

        


        //在狒狒的坐标系中旋转角度,狒狒坐标系中的顺时针方向弧度值增大，逆时针方向弧度值减少
        /*
        狒狒中的坐标系与笛卡尔坐标系不同，
        狒狒十四    中的x轴方向为从左向右,y轴方向为从上向下(游戏中坐标的第三个参数为纵坐标,不是垂直坐标)
        笛卡尔坐标系中的x轴方向为从左向右,y轴方向为从下向上
        也就是说在狒狒十四中,象限分布为
        第三象限 | 第四象限
        ------------------
        第二象限 | 第一象限
        笛卡尔坐标系的顺时针，和狒狒十四坐标系中的顺时针相反 <= 由于Y轴被反转了
        */
        public static Vector2 RotatePoint(Vector2 point, Vector2 centre, float radian)
        {
            Vector2 centreToPoint_v2 = new(point.X - centre.X, point.Y - centre.Y);
            float rot = (MathF.Atan2(centreToPoint_v2.Y, centreToPoint_v2.X) + radian);
            float length = centreToPoint_v2.Length();
            return new(centre.X + MathF.Cos(rot) * length, centre.Y + MathF.Sin(rot) * length);
        }
        public static Vector2 RotatePoint(Vector2 point, Vector2 centre, double radian)
        {
            return RotatePoint(point, centre, (float)radian);
        }
        public static Vector2 RotatePoint(Vector2 point, float radian)
        {
            return RotatePoint(point, new(0,0),radian);
        }
        public static Vector2 RotatePoint(Vector2 point,double radian)
        {
            return RotatePoint(point, new(0,0),radian);
        }


        public static Vector3 RotatePointInFFXIVCoordinate(Vector3 point, Vector3 centre, double radian)
        {
            Vector2 centreToPoint_v2 = new(point.X - centre.X, point.Z - centre.Z);
            float rot = (float)(MathF.Atan2(centreToPoint_v2.Y, centreToPoint_v2.X) + radian);
            float length = centreToPoint_v2.Length();
            return new(centre.X + MathF.Cos(rot) * length, centre.Y, centre.Z + MathF.Sin(rot) * length);
        }
        public static Vector3 RotatePointInFFXIVCoordinate(Vector3 point, float[] centre, double radian)
        {
            Vector3 centre_v3 = new(centre[0], centre[1], centre[2]);
            return RotatePointInFFXIVCoordinate(point, centre_v3, radian);
        }
        public static float[] RotatePointInFFXIVCoordinate(float[] point, Vector3 centre, double radian)
        {
            Vector3 point_v3 = new(point[0], point[1], point[2]);
            Vector3 resultPoint = RotatePointInFFXIVCoordinate(point_v3, centre, radian);
            return new float[] { resultPoint.X, resultPoint.Y, resultPoint.Z };
        }
        public static float[] RotatePointInFFXIVCoordinate(float[] point, float[] centre, double radian)
        {
            Vector3 point_v3 = new(point[0], point[1], point[2]);
            Vector3 centre_v3 = new(centre[0], centre[1], centre[2]);
            Vector3 resultPoint = RotatePointInFFXIVCoordinate(point_v3, centre_v3, radian);
            return new float[] { resultPoint.X, resultPoint.Y, resultPoint.Z };
        }




        //点做轴对称

        public static Vector2 AxisymmetricPoint(Vector2 point, float rot)
        {
            float rotPoint = MathF.Atan2(point.Y,point.X);
            float radian = 2 * rot - 2 * rotPoint;
            return RotatePoint(point,new Vector2(0,0),radian);
        }
        public static Vector2 AxisymmetricPoint(Vector2 point, double rot)
        {
            return AxisymmetricPoint(point, (float)rot);
        }
        
        public static Vector2 AxisymmetricPoint(Vector2 point, Vector2 axis)
        {
            return AxisymmetricPoint(point, MathF.Atan2(axis.Y,axis.X));
        }

        public static Vector2 AxisymmetricPointByX(Vector2 point)
        {
            return AxisymmetricPoint(point,0);
        }

        public static Vector2 AxisymmetricPointByY(Vector2 point)
        {
            return AxisymmetricPoint(point,Math.PI);
        }
        

        public static Vector3 AxisymmetricPointInFFXIVCoordinate(Vector3 point, Vector3 axis)
        {
            Vector2 point_v2 = new(point.X, point.Z);
            Vector2 axis_v2 = new(axis.X, axis.Z);
            Vector2 resultPoint_v2 = AxisymmetricPoint(point_v2, axis_v2);
            return new(resultPoint_v2.X, point.Y, resultPoint_v2.Y);
        }

        public static Vector3 AxisymmetricPointInFFXIVCoordinate(Vector3 point, float[] axis)
        {
            Vector3 axis_v3 = new(axis[0], axis[1], axis[2]);
            return AxisymmetricPointInFFXIVCoordinate(point, axis_v3);
        }

        public static float[] AxisymmetricPointInFFXIVCoordinate(float[] point, Vector3 axis)
        {
            Vector3 point_v3 = new(point[0], point[1], point[2]);
            Vector3 resultPoint = AxisymmetricPointInFFXIVCoordinate(point_v3, axis);
            return new float[] { resultPoint.X, resultPoint.Y, resultPoint.Z };
        }
        public static float[] AxisymmetricPointInFFXIVCoordinate(float[] point, float[] axis)
        {
            Vector3 point_v3 = new(point[0], point[1], point[2]);
            Vector3 axis_v3 = new(axis[0], axis[1], axis[2]);
            Vector3 resultPoint = AxisymmetricPointInFFXIVCoordinate(point_v3, axis_v3);
            return new float[] { resultPoint.X, resultPoint.Y, resultPoint.Z };
        }


        //做一个触发器CD
        // 当使用async和await关键字时，编译器会生成一个状态机以处理异步操作。这会导致在调试和运行时，方法名称会有所变化。请尽量【不要】使用MethodBase.GetCurrentMethod().Name作为获得方法名的方法。
        public static bool IsInSuppress(ConcurrentDictionary<string,long> dict, string methodName,long suppressMillisecond)
        {
            //1.获取上次触发的时间戳
            //2.对比当前时间戳
            //3.如果时间差大于暂停时间，说明不在暂停时间内,返回false
            //4.如果时间差小于或者等于暂停时间，说明在暂停时间内,返回true
            bool isIn = false;
            if (dict.TryGetValue(methodName, out long result))
            {
                //如果找到了上次触发的时间戳，则提取比对
                isIn = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - result <= suppressMillisecond;

                //如果不在暂停期,则更新触发时间戳
                if(!isIn){
                    dict[methodName] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }
            }
            else 
            {
                //如果没找到上次触发的时间戳，则填入一个时间戳记录
                //由于通常用在并发环境下
                //如果没找到，且无法添加，说明有别的并发先完成了添加,该并发作废
                isIn = !dict.TryAdd(methodName, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            }
            return isIn;
        }

        //做一个有中断功能的延时器, 当被打断时, 会返回true;
        public static async Task<bool> DelayMillisecond(int delayMillisecond, CancellationToken cancellationToken)
        {
            try{
                //等待 delayMillisecond
                await Task.Delay(delayMillisecond,cancellationToken);
                return false;
            }catch(TaskCanceledException){
                //如果被cancelled取消了
                return true;
            }catch(Exception){
                //被其他意外取消了
                return true;
                // return true;
            }
        }
    }
    #endregion
}
