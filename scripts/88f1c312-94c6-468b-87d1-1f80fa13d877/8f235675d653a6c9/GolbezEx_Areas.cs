using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using System.Numerics;
using KodakkuAssist.Data;
using KodakkuAssist.Module.Draw;
using KodakkuAssist.Module.Draw.Manager;
using KodakkuAssist.Module.GameEvent;
using KodakkuAssist.Script;

namespace FA.Golbez
{
    [ScriptType(name: "高贝扎歼殛战 · 红绿区与分工", territorys: [1141],
        guid: "88f1c312-94c6-468b-87d1-1f80fa13d877", version: "0.2.1.0", author: "FA",
        note: "DX11。默认无视击退位移。核爆按队序去无塔角，其余人去有塔角的塔外。青色为个人指路，绿色仅表示当前已识别地面空地。自动TP默认关闭，需开启 FA Move 并自行屏蔽击退。前后刀自动换边，其他分组扇形、龙冲和换坦需手动。可关闭全部绘图，保留 TP。")]
    public class GolbezEx
    {
        [UserSetting("优先级（可达鸭队伍序号，高到低）")]
        public string Priority {get;set;}="12345678";
        [UserSetting("绘图总开关（关闭仍可自动TP）")]
        public bool ShowDrawings {get;set;}=true;
        [UserSetting("绘制绿色空地")]
        public bool ShowSafe {get;set;}=true;
        [UserSetting("个人指路")]
        public bool Guide {get;set;}=true;
        [UserSetting("额外安全余量")]
        public float Margin {get;set;}=0.45f;
        [UserSetting("自动TP（需开启 FA Move 并屏蔽击退）")]
        public bool AutoTP {get;set;}
        [UserSetting("优先保输出及判定后回位")]
        public bool Uptime {get;set;}=true;
        internal bool NeedsGoal=>AutoTP || ShowDrawings && Guide;
        long lastSend,blockedUntil,rejoinUntil,retryAt,ringUntil;
        Vector2 lastPoint;
        bool warned;
        const string Prefix="FA_Golbez1141_";
        readonly Plan plan=new();
        int ticket;
        readonly VisualCache visuals=new();
        bool drawingsActive;
        void ClearDrawings(ScriptAccessory a)
        {
            if(drawingsActive)a.Method.RemoveDraw("^"+Prefix);
            drawingsActive=false;ringUntil=0;
            visuals.Clear();
        }
        public void Init(ScriptAccessory a)
        {
            lock(plan){ ++ticket; plan.Reset(); lastSend=blockedUntil=rejoinUntil=retryAt=ringUntil=0; warned=false; visuals.Clear(); drawingsActive=false; a.Method.RemoveDraw("^"+Prefix); }
        }
        [ScriptMethod(name:"战斗重置",eventType:EventTypeEnum.CombatChanged,userControl:false)]
        public void Reset(Event e,ScriptAccessory a)=>Init(a);

        [ScriptMethod(name:"核爆与死刑",eventType:EventTypeEnum.TargetIcon,userControl:false)]
        public void Icon(Event e,ScriptAccessory a)
        {
            if (!e.TryGet("Id",out var raw) || !uint.TryParse(raw,System.Globalization.NumberStyles.HexNumber,null,out var id)) return;
            lock(plan)
            {
                if (id==473) {plan.Flare((uint)e.TargetId,Environment.TickCount64); Schedule(a);}
                if (id==344) { blockedUntil=Math.Max(blockedUntil,Environment.TickCount64+7000); Ring(a,e.TargetId,6,false,7000); Schedule(a); }
            }
        }
        void Ring(ScriptAccessory a,ulong target,float r,bool stack,int ms)
        {
            if(!ShowDrawings){ClearDrawings(a);return;}
            if (target is 0 or 0xe0000000) return;
            drawingsActive=true;
            ringUntil=Math.Max(ringUntil,Environment.TickCount64+ms);
            var dp=a.Data.GetDefaultDrawProperties();
            dp.Name=Prefix+"Mark"+target; dp.Wave=false;
            dp.Owner=(uint)target; dp.Scale=new(r); dp.DestoryAt=ms;
            dp.Color=stack ? new(1,0.72f,0.08f,0.36f) : new(1,0.12f,0.08f,0.32f);
            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,dp);
        }
        [ScriptMethod(name:"场地与点名",eventType:EventTypeEnum.StartCasting,userControl:false)]
        public void Cast(Event e,ScriptAccessory a)
        {
            uint id=e.ActionId;
            if (id is 33920 or 33925 or 33971 or 33905 or 33965 or 33912 or 33913)
                a.Method.TextInfo(id switch {33920=>"三组扇形分散",33925=>"两组扇形分摊",33965=>"多段死刑",
                    33912=>"记忆：钢铁后分摊",33913=>"记忆：月环后分散",_=>"全屏伤害"},3000,false);
            var p=Plan.XZ(e.SourcePosition);
            if(id==33898) p=Plan.XZ(e.EffectPosition);
            int ms=e.TryGet("DurationMilliseconds",out var v) && int.TryParse(v,out int duration)?duration:0;
            lock(plan)
            {
                var now=Environment.TickCount64;
                // 手动处理的扇形、死刑、龙冲期间禁止自动拉回。
                if(id is 33920 or 33925 or 33965 or 33905 or 33908)
                    blockedUntil=Math.Max(blockedUntil,now+(id switch {33965=>14500,33905 or 33908=>12000,_=>7000}));
                if(!plan.Cast(id,p,e.SourceRotation,(uint)e.TargetId,now,ms))return;
                if(id==33973) a.Method.TextInfo("核爆去无塔角，其他人站有塔角的塔外",4500,false);
                if(Plan.Radius(id)>0) Ring(a,e.TargetId,Plan.Radius(id),id!=33940,Plan.Duration(id,ms));
                Schedule(a);
            }
        }
        [ScriptMethod(name:"按实际判定换图",eventType:EventTypeEnum.ActionEffect,userControl:false)]
        public void Hit(Event e,ScriptAccessory a)
        {
            lock(plan) if(plan.Resolve(e.ActionId,Plan.XZ(e.SourcePosition),Environment.TickCount64))Schedule(a);
        }
        static Dalamud.Plugin.IDalamudPluginInterface PluginInterface()
        {
            var service=typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service",true);
            return service.GetProperty("PluginInterface",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)
                ?.GetValue(null) as Dalamud.Plugin.IDalamudPluginInterface
                ?? throw new InvalidOperationException("无法获取可达鸭插件接口");
        }

        void Move(ScriptAccessory a,Vector2 here,Vector2 p,long now,bool urgent)
        {
            if(!AutoTP || now<blockedUntil || now<retryAt ||
               !Plan.CanSend(here,p,lastPoint,now-lastSend,urgent))return;
            try
            {
                var pi=PluginInterface();
                if(pi.GetIpcSubscriber<bool>("FAMove.IsReady").InvokeFunc() &&
                    pi.GetIpcSubscriber<float,float,bool>("FAMove.TeleportXZ").InvokeFunc(p.X,p.Y))
                {
                    lastSend=now; lastPoint=p; warned=false; return;
                }
            }
            catch(Exception ex){if(!warned)a.Log.Debug("[高贝扎] "+ex.Message);}
            retryAt=now+1000;
            if(!warned)a.Method.TextInfo("高贝扎 TP 未执行，请检查 FA Move 开关和授权",3500,false);
            warned=true;
        }
        void Schedule(ScriptAccessory a,int delay=80)
        {
            int current=++ticket;
            a.Method.RunDelayed(delay,()=>a.Method.RunOnMainThreadAsync(()=>
            {
                lock(plan)
                {
                    if(current!=ticket)return;
                    long now=Environment.TickCount64;
                    var frame=plan.Frame(now);
                    if(!ShowDrawings)ClearDrawings(a);
                    bool idle=frame.Next==0;
                    if(!idle)rejoinUntil=frame.Complete?now+3500:0;
                    else if(!Uptime || now>=rejoinUntil || now<blockedUntil)
                    {
                        if(visuals.HasFloor)a.Method.RemoveDraw("^"+Prefix+"Floor");
                        if(visuals.Point!=null)a.Method.RemoveDraw("^"+Prefix+"Guide");
                        visuals.Clear();
                        if(now<ringUntil)Schedule(a,300);
                        return;
                    }
                    int wait=idle?350:(int)Math.Clamp(frame.Next-now,10,20000);
                    float pad=float.IsFinite(Margin)?Math.Clamp(Margin,0.1f,1f):0.45f;
                    if(frame.Danger.Any(h=>h.Kind=='s'))pad=Math.Max(pad,1.25f);
                    if(ShowDrawings && visuals.UpdateFloor(frame,plan.Towers,pad,ShowSafe))
                    {
                        drawingsActive=true;
                        a.Method.RemoveDraw("^"+Prefix+"Floor");
                        var center=new Vector3(100,0,100);
                        if(frame.Danger.Count>0)
                        {
                            var safe=Outline.Trace(center,frame.Danger,pad);
                            void Draw(List<Vector3[]> rings,bool green)
                            {
                                var d=a.Data.GetDefaultDrawProperties();
                                d.Wave=false;d.Name=Prefix+"Floor"+(green?"Safe":"Danger");
                                d.Position=center; d.Color=green?new(0.1f,1,0.52f,0.32f):new(1,0.08f,0.05f,0.42f);
                                d.TargetColor=d.Color;d.Scale=Vector2.One;d.PolygonSpace=PolygonSpace.World;d.Polygon=rings;d.DestoryAt=22000;
                                a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Polygon,d);
                            }
                            Draw(new List<Vector3[]>(safe){Outline.Border(center)},false);
                            if(ShowSafe && frame.Complete && safe.Count!=0 && !frame.Meteor)Draw(safe,true);
                        }
                        foreach(var tower in plan.Towers)
                        {
                            var d=a.Data.GetDefaultDrawProperties();d.Wave=false;d.Name=Prefix+"FloorTower"+tower.Key;
                            d.Position=new(tower.Value.X,0,tower.Value.Y);d.Scale=new(4);
                            d.Color=new(1,0.65f,0.1f,0.4f);d.DestoryAt=15000;
                            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,d);
                        }
                    }
                    Vector2? guidePoint=null;
                    bool arrowNeeded=false;
                    var self=a.Data.Objects.SearchByEntityId(a.Data.Me);
                    if(NeedsGoal && self is KodakkuAssist.Data.IBattleChara player && !player.IsDead &&
                       (player.StatusFlags & StatusFlags.InCombat)!=0)
                    {
                        var here=Plan.XZ(self.Position);
                        var order=Plan.Order(a.Data.PartyList,Priority);
                        var boss=a.Data.Objects.FirstOrDefault(o=>o.DataId==0x3F57 && !o.IsDead &&
                            o is KodakkuAssist.Data.IBattleChara enemy && (enemy.StatusFlags & StatusFlags.InCombat)!=0 &&
                            Vector2.Distance(Plan.XZ(o.Position),new(100,100))<20);
                        Plan.Range? range=(Uptime || plan.Marked) && boss?.IsTargetable==true && boss.HitboxRadius is >0 and <16
                            ? new(Plan.XZ(boss.Position),boss.HitboxRadius,Plan.Reach(player.ClassJob.RowId)) : null;
                        var goal=plan.Goal(frame,order,a.Data.Me,here,pad,range);
                        if(goal is { } target && boss!=null && order.Contains(a.Data.Me) && Plan.InArena(here,15.5f)
                            && Math.Abs(player.Position.Y)<3 && frame.Danger.All(h=>h.Clearance(target)>=pad))
                            Move(a,here,target,now,frame.Meteor || plan.Marked || frame.Danger.Any(h=>h.Clearance(here)<pad));
                        if(ShowDrawings && Guide && goal is { } location)
                        {
                            guidePoint=location;
                            arrowNeeded=Vector2.Distance(here,location)>1;
                        }
                    }
                    if(ShowDrawings && visuals.UpdateGuide(guidePoint,arrowNeeded))
                    {
                        a.Method.RemoveDraw("^"+Prefix+"Guide");
                        if(guidePoint is { } p)
                        {
                            drawingsActive=true;
                            var d=a.Data.GetDefaultDrawProperties();d.Wave=false;d.Name=Prefix+"GuidePoint";
                            d.Position=new(p.X,0,p.Y);d.Color=new(0,0.9f,1,0.8f);d.Scale=new(0.68f);d.DestoryAt=22000;
                            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,d);
                            if(arrowNeeded)
                            {
                                var arrow=a.Data.GetDefaultDrawProperties();arrow.Wave=false;arrow.Name=Prefix+"GuideArrow";
                                arrow.Owner=a.Data.Me;arrow.TargetPosition=new(p.X,0,p.Y);arrow.Scale=new(1.1f);
                                arrow.ScaleMode|=ScaleMode.YByDistance;arrow.Color=d.Color;arrow.TargetColor=d.Color;arrow.DestoryAt=22000;
                                a.Method.SendDraw(DrawModeEnum.Default,DrawTypeEnum.Line,arrow);
                            }
                        }
                    }
                    Schedule(a,Math.Min(wait+5,AutoTP?220:450));
                }
            }));
        }
    }
    internal sealed class VisualCache
    {
        Area[] floor=[];
        KeyValuePair<uint,Vector2>[] towers=[];
        (float Pad,bool Green) style;
        internal Vector2? Point {get;private set;}
        bool line;
        internal bool HasFloor=>floor.Length!=0 || towers.Length!=0;
        internal void Clear(){floor=[];towers=[];Point=null;line=false;}
        internal bool UpdateFloor(Plan.Snapshot f,Dictionary<uint,Vector2> current,float pad,bool green)
        {
            var next=(pad,green && f.Complete && !f.Meteor);
            if(f.Danger.SequenceEqual(floor) && current.SequenceEqual(towers) && (!HasFloor || style==next))return false;
            floor=f.Danger.ToArray();towers=current.ToArray();style=next;
            return true;
        }
        internal bool UpdateGuide(Vector2? p,bool arrow)
        {
            if(Point==p && arrow==line)return false;
            Point=p;line=arrow;return true;
        }
    }
    internal sealed class Plan
    {
        internal readonly record struct Wave(uint Id,Area Shape,long Due,long End);
        readonly List<Wave> waves=new();
        internal readonly Dictionary<uint,Vector2> Towers=new();
        readonly HashSet<uint> flares=new(),marks=new();
        long meteorEnd,markEnd,flareTime,markStart;
        uint markId;
        static readonly Vector2 C=new(100,100);
        internal static Vector2 XZ(Vector3 v)=>new(v.X,v.Z);
        internal static uint[] Order(IEnumerable<uint> team,string order)
        {
            var ids=team.ToArray();
            if(ids.Length is <1 or >8 || ids.Contains(0u) || ids.Distinct().Count()!=ids.Length ||
                order==null || string.Concat(order.OrderBy(x=>x))!="12345678")return [];
            return order.Where(x=>x-'1'<ids.Length).Select(x=>ids[x-'1']).ToArray();
        }
        internal void Reset()
        {
            waves.Clear(); Towers.Clear(); flares.Clear();marks.Clear();
            meteorEnd=markEnd=flareTime=markStart=0;markId=0;
        }
        internal void Flare(uint target,long now)
        {
            if(now-flareTime>2000)flares.Clear();
            flareTime=now;flares.Add(target);
        }
        internal static int Radius(uint id)=>id switch {33940=>5,33942 or 33890 or 33885=>6,33963 or 33884=>3,_=>0};
        internal static int Duration(uint id,int ms)=>ms is >=500 and <=20000 ? ms+300 : id switch
        {
            33894 or 33963=>8000,33898=>3000,34523 or 34535 or 33940 or 33942=>5000,
            34543 or 34546=>8400,34540 or 34541=>9600,33880 or 33889=>4000,
            33881=>7500,33882=>11000,33883=>14500,33958=>5800,33960=>1000,_=>6000
        };
        internal bool Cast(uint id,Vector2 p,float rot,uint target,long now,int ms=0)
        {
            if(id is 33973 or 33949 or 33950)
            {
                if(now>=meteorEnd)
                {
                    Towers.Clear();if(now-flareTime>1800)flares.Clear();
                    meteorEnd=now+13800;
                }
                if(id!=33973 && Vector2.Distance(p,C) is >12 and <18)Towers[id]=p;
                return true;
            }
            if(Radius(id)>0)
            {
                if(target is 0 or 0xe0000000)return false;
                if(now>=markEnd || markId!=id){ marks.Clear();markStart=now;markId=id; }
                marks.Add(target);markEnd=now+Duration(id,ms)+420;return true;
            }
            // 续剑由独立助手读条。助手可能晚到、缺失或尚未同步位置，首刀方向优先。
            if(id is 34546 or 34543 && waves.Any(w=>w.Id==id && w.End>now))return false;
            if(!float.IsFinite(rot)||!(Vector2.Distance(p,C)<25))return false;
            var d=new Vector2(MathF.Sin(rot),MathF.Cos(rot));
            Area h;
            switch(id)
            {
                case 33894:h=Area.Circle(p,16);break;
                case 33898:h=Area.Circle(p,5);break;
                case 34523:case 34535:
                    uint back=id==34523?34546u:34543u;
                    if(waves.Any(w=>w.Id==id && w.End>now))return false;
                    waves.RemoveAll(w=>w.Id==back);
                    long second=now+8400;
                    waves.Add(new(back,Area.Blade(p,-d),second,second+380));
                    h=Area.Blade(p,d);break;
                case 34546:case 34543:h=Area.Blade(p,d);break;
                case >=33880 and <=33883:h=Area.Front(p,d,2.5f,30);break;
                case 33889:h=Area.Front(p,d,7.5f,15);break;
                case 34540:h=Area.Circle(p,10);break;
                case 34541:h=Area.Circle(p,22,6);break;
                case 33958:case 33960:h=Area.Circle(p,6);break;
                default:return false;
            }
            var due=now+(id is 34523 or 34535 ? 5000 : Duration(id,ms))+(id==33960?2900:0);
            if(!waves.Any(w=>w.Id==id && w.Shape==h && Math.Abs(w.Due-due)<150))
                waves.Add(new(id,h,due,due+380));
            return true;
        }
        internal bool Resolve(uint id,Vector2 p,long now)
        {
            if(id==33954 && now<meteorEnd){meteorEnd=Math.Min(meteorEnd,now+200);return true;}
            if(id==markId && now<markEnd){markEnd=Math.Min(markEnd,now+180);return true;}
            if(id==33960)return false;
            if(id==33962)id=33960;
            bool changed=false;
            for(int i=0;i<waves.Count;i++)
            {
                var w=waves[i];
                if(w.Id!=id || Math.Abs(w.Due-now)>(w.Shape.Kind=='s'?1500:500) || id==33960 && Vector2.Distance(w.Shape.P,p)>1)continue;
                waves[i]=w with {End=Math.Min(w.End,now+180)};changed=true;
            }
            return changed;
        }
        internal record Snapshot(List<Area> Danger,bool Complete,bool Meteor,long Next,long Now);
        internal Snapshot Frame(long now)
        {
            waves.RemoveAll(w=>w.End<=now);
            if(now>=meteorEnd)Towers.Clear();
            if(now>=markEnd)marks.Clear();
            long next=long.MaxValue;
            if(now<meteorEnd)next=meteorEnd;
            if(now<markEnd)next=Math.Min(next,markEnd);
            long first=waves.Count==0?0:waves.Min(w=>w.Due);
            var batch=waves.Where(w=>w.Due-first<=300 || w.Id is 33958 or 33960 && w.Due<=now+1200).ToArray();
            // 暗影续剑后仅约 1.2 秒便判钢铁/月环，直接选两段共有的安全点。
            if(batch.Any(w=>w.Id==34543))
                batch=batch.Concat(waves.Where(w=>w.Id is 34540 or 34541 && w.Due-first is >300 and <=1800)).ToArray();
            foreach(var w in batch)next=Math.Min(next,w.End);
            bool complete=batch.GroupBy(w=>w.Id).All(g=>g.Count()>=(g.Key switch
            {33894 or 33889=>2,>=33880 and <=33883=>4,_=>1}));
            return new(batch.Select(w=>w.Shape).ToList(),complete,now<meteorEnd,next==long.MaxValue?0:next,now);
        }
        internal static float Reach(uint job) => job switch
        {
            1 or 3 or 19 or 21 or 32 or 37 => 3,                 // 防护
            2 or 4 or 20 or 22 or 29 or 30 or 34 or 39 or 41 => 3, // 近战
            5 or 23 or 31 or 38 => 25,                          // 远敏
            6 or 24 or 28 or 33 or 40 => 25,                    // 治疗
            7 or 25 or 26 or 27 or 35 or 36 or 42 => 25,        // 法系
            _ => float.PositiveInfinity
        };

        internal bool Marked=>marks.Count>0;
        internal readonly record struct Range(Vector2 Boss,float Radius,float Reach);
        internal static bool InArena(Vector2 p,float limit)=>Math.Abs(p.X-C.X)<=limit && Math.Abs(p.Y-C.Y)<=limit;
        internal static bool CanSend(Vector2 here,Vector2 goal,Vector2 previous,long elapsed,bool urgent)
            => InArena(here,15.5f) && InArena(goal,14.4f) &&
               Vector2.Distance(here,goal)>(urgent?0.12f:0.4f) &&
               elapsed>=(Vector2.Distance(previous,goal)<0.15f ? (urgent?500:1200) : urgent?120:420);

        internal Vector2? Goal(Snapshot f,uint[] order,uint me,Vector2 here,float pad,Range? range=null)
        {
            if(!f.Complete || !InArena(here,15.5f))return null;
            bool needRange=range is { } reachInfo && Vector2.Distance(here,reachInfo.Boss)>reachInfo.Radius+reachInfo.Reach;
            if(f.Next==0 && !needRange)return null;
            // 不贴着刀的分界线落地，给朝向同步和站位误差留余量。
            if(f.Danger.Any(h=>h.Kind=='s'))pad=Math.Max(pad,1.25f);
            bool Safe(Vector2 p)=>Vector2.Abs(p-C) is {X:<=14.4f,Y:<=14.4f} && f.Danger.All(h=>h.Clearance(p)>=pad);
            if(f.Meteor)
            {
                if(Towers.Count!=2 || flares.Count is <1 or >2 || (order.Length==8 && flares.Count!=2) || !order.Contains(me) ||
                   flares.Any(id=>!order.Contains(id)) || f.Now-flareTime<250)return null;
                var corners=new Vector2[]{new(1,-1),new(1,1),new(-1,1),new(-1,-1)};
                bool hit=flares.Contains(me);
                var choices=corners.Where(d=>Towers.Values.Any(t=>Vector2.Dot(d,t-C)>16)!=hit).ToArray();
                if(choices.Length!=2)return null;
                int rank=Array.IndexOf(order.Where(id=>flares.Contains(id)==hit).ToArray(),me);
                var sign=choices[rank%2];
                // 有塔角选靠内的塔外点，交替分到两角。塔半径 4 米。
                foreach(float r in hit ? new[]{14f,13.5f,13f} : new[]{7f,6.5f,6f})
                {
                    var p=C+sign*r;
                    if(Safe(p)&&Towers.Values.All(t=>Vector2.Distance(t,p)>4+pad))return p;
                }
                return null;
            }
            bool split=marks.Count>0 && f.Now-markStart>=240;
            if(!split && (Marked || Safe(here) && !needRange))return null;
            var grid=new List<Vector2>();
            for(int x=-14;x<=14;x++)for(int z=-14;z<=14;z++)
            {
                var p=C+new Vector2(x,z);
                if(Safe(p))grid.Add(p);
            }
            if(grid.Count==0)return null;
            if(!split)
            {
                if(range is { } b && float.IsFinite(b.Reach))
                {
                    float reach=b.Radius+b.Reach-0.45f;
                    var close=grid.Where(p=>Vector2.Distance(p,b.Boss)<=reach).ToList();
                    if(close.Count>0)return close.MinBy(p=>Vector2.DistanceSquared(p,here));
                    if(Safe(here))return null;
                    return grid.MinBy(p=>Vector2.Distance(p,b.Boss)+0.1f*Vector2.Distance(p,here));
                }
                return grid.MinBy(p=>Vector2.DistanceSquared(p,here));
            }
            if(!order.Contains(me) || marks.Any(id=>!order.Contains(id)))return null;
            bool spread=markId==33940;
            var leaders=order.Where(marks.Contains).ToArray();
            var others=order.Where(id=>!marks.Contains(id)).ToArray();
            int role=Array.IndexOf(leaders,me);
            if(role<0)role=spread?leaders.Length:Array.IndexOf(others,me)%leaders.Length;
            int count=leaders.Length+(spread && others.Length>0?1:0);
            float gap=spread?5.8f:2*Radius(markId)+0.6f;
            // 优先均匀分布，窄区仅允许分摊圈边缘相交，站位不能吃到第二次伤害。
            // 先转动整套分组方向，再逐步缩小组间距。先测完整间距，最后才接受边缘重叠。
            float minimum=spread?gap:Radius(markId)+0.8f;
            for(float distance=gap;distance>=minimum;distance-=0.5f)
            // 全队使用同一套半径，不按本人职业改变队友的分摊中心。
            foreach(float radius in range.HasValue && count>1
                ? new[]{(distance+0.35f)/(2*MathF.Sin(MathF.PI/count)),10f} : new[]{10f})
            for(int turn=0;turn<8;turn++)
            {
                var points=new List<Vector2>();
                for(int i=0;i<count;i++)
                {
                    float angle=MathF.Tau*(i+turn/8f)/count;
                    var aim=(range?.Boss??C)+new Vector2(MathF.Sin(angle),-MathF.Cos(angle))*(count==1?0:radius);
                    var options=grid.Where(p=>points.All(q=>Vector2.DistanceSquared(p,q)>=distance*distance)).ToList();
                    if(options.Count==0)break;
                    points.Add(options.MinBy(p=>Vector2.DistanceSquared(aim,p)));
                }
                if(points.Count==count)return points[role];
            }
            // 圆环尚未消失、全队暂时无法分散时，只为身处地面危险的本人给出本轮避险点。
            return Safe(here)?null:grid.MinBy(p=>Vector2.DistanceSquared(p,here));
        }
    }
    internal readonly record struct Area(Vector2 P, Vector2 Forward, float HalfWidth, float HalfLength, char Kind)
    {
        internal static Area Circle(Vector2 p, float radius, float inner = 0) => new(p, default, radius, inner, 'o');
        internal static Area Box(Vector2 p, Vector2 d, float w, float l) => new(p, d, w, l, 'b');
        internal static Area Front(Vector2 p, Vector2 d, float w, float length) => Box(p + d * (length / 2), d, w, length / 2);
        internal static Area Cross(Vector2 p, Vector2 d, float w) => new(p, d, w, 40, '+');
        internal static Area Blade(Vector2 p,Vector2 d)=>new(p,d,22,0,'s');
        internal static Area Cone(Vector2 p, Vector2 d) => new(p, d, 0, 0, 'v');
        internal float Clearance(Vector2 point)
        {
            var delta = point - P;
            if (Kind == 'o')
            {
                float r = delta.Length();
                return HalfLength == 0 ? r - HalfWidth : MathF.Max(HalfLength - r, r - HalfWidth);
            }
            float x = MathF.Abs(delta.X * Forward.Y - delta.Y * Forward.X);
            float y = Vector2.Dot(delta, Forward);
            if (Kind == 's') return MathF.Max(delta.Length()-HalfWidth,-y);
            if (Kind == 'v') return (x - y) * 0.70710678f;
            y = MathF.Abs(y);
            if (Kind == '+') return MathF.Max(MathF.Min(x,y) - HalfWidth, MathF.Max(x,y) - HalfLength);
            return MathF.Max(x - HalfWidth, y - HalfLength);
        }
    }

    internal static class Outline
    {
        // 在整座场地上取一次并集的等值线。每条网格边共用一个交点，不逐格发图。
        // 安全区为所有轮廓按奇偶填充，危险区复用这些轮廓再加场地外框。
        const int N = 152;
        const float Step = 30f / (N - 2);
        internal static Vector3[] Rectangle(Area box,float y)
        {
            var along=box.Forward*box.HalfLength;
            var across=new Vector2(box.Forward.Y,-box.Forward.X)*box.HalfWidth;
            Vector3 Point(Vector2 v) => new(v.X,y,v.Y);
            return [Point(box.P-along-across),Point(box.P-along+across),
                Point(box.P+along+across),Point(box.P+along-across)];
        }
        internal static Vector3[] Border(Vector3 center) =>
            [center + new Vector3(-15,0,-15), center + new Vector3(15,0,-15),
             center + new Vector3(15,0,15), center + new Vector3(-15,0,15)];

        internal static List<Vector3[]> Trace(Vector3 center, List<Area> danger, float margin)
        {
            var origin = new Vector2(center.X, center.Z);
            var field = new float[N*N];
            Vector2 At(int x, int z) => origin + new Vector2((x - 0.5f)*Step - 15, (z - 0.5f)*Step - 15);
            for (int z = 1; z < N-1; ++z)
            for (int x = 1; x < N-1; ++x)
            {
                Vector2 pos = At(x,z);
                float value = 100;
                foreach (var h in danger)
                {
                    value = MathF.Min(value, h.Clearance(pos) - margin);
                    if (value < -0.4f) break;
                }
                field[z*N+x] = value;
            }

            var links = new Dictionary<int,(int A,int B)>();
            void Add(int a, int b)
            {
                if (links.TryGetValue(a, out var v)) links[a] = (v.A,b);
                else links.Add(a,(b,-1));
            }
            void Link(int a, int b) { Add(a,b); Add(b,a); }
            Span<int> edges = stackalloc int[4];
            for (int z = 0; z < N-1; ++z)
            for (int x = 0; x < N-1; ++x)
            {
                int i = z*N+x, count = 0;
                bool a = field[i]>0, b = field[i+1]>0, c = field[i+N+1]>0, d = field[i+N]>0;
                if (a != b) edges[count++] = i*2;
                if (b != c) edges[count++] = (i+1)*2+1;
                if (c != d) edges[count++] = (i+N)*2;
                if (d != a) edges[count++] = i*2+1;
                if (count == 2) Link(edges[0],edges[1]);
                else if (count == 4)
                {
                    // 对角仅接触一个点时不连通，避免跨过危险尖角。
                    int shift = a ? 1 : 0;
                    Link(edges[shift], edges[1+shift]);
                    Link(edges[2+shift], edges[(3+shift)%4]);
                }
            }

            Vector2 Vertex(int edge)
            {
                int i = edge/2, x = i%N, z = i/N;
                bool horiz = edge%2 == 0;
                int j = i + (horiz ? 1 : N);
                bool rim = horiz ? x is 0 or N-2 : z is 0 or N-2;
                float f = rim ? 0.5f : Math.Clamp(field[i]/(field[i]-field[j]),0.001f,0.999f);
                var v = At(x,z) + (horiz ? Vector2.UnitX : Vector2.UnitY)*(f*Step);
                // 在四角把靠近边框的两条采样边接到同一个真实场地角点。
                if (rim && MathF.Abs(v.X-origin.X)>19.89f && MathF.Abs(v.Y-origin.Y)>19.89f)
                    return origin + new Vector2(MathF.Sign(v.X-origin.X)*15, MathF.Sign(v.Y-origin.Y)*15);
                return v;
            }

            var loops = new List<Vector3[]>();
            foreach (int first in links.Keys.ToArray())
            {
                if (!links.ContainsKey(first)) continue;
                int previous = -1, current = first, split = 0;
                var points = new List<Vector2>();
                do
                {
                    Vector2 v = Vertex(current);
                    points.Add(v);
                    if (Vector2.DistanceSquared(v,points[0]) > Vector2.DistanceSquared(points[split],points[0])) split = points.Count-1;
                    var pair = links[current];
                    links.Remove(current);
                    (previous,current) = (current, pair.A == previous ? pair.B : pair.A);
                } while (current != first);
                points.Add(points[0]);
                var ring = new List<Vector3>();
                void Simplify(int start, int end)
                {
                    Vector2 p = points[start], line = points[end]-p;
                    float limit = 0.025f*0.025f, len = line.LengthSquared();
                    int cut = -1;
                    for (int i = start+1; i < end; i++)
                    {
                        var v = points[i]-p;
                        float t = len < 1e-9f ? 0 : Math.Clamp(Vector2.Dot(v,line)/len,0,1);
                        float error = (v-line*t).LengthSquared();
                        if (error > limit) { limit = error; cut = i; }
                    }
                    if (cut < 0) ring.Add(new(p.X, center.Y, p.Y));
                    else { Simplify(start,cut); Simplify(cut,end); }
                }
                if (split == 0) continue;
                Simplify(0,split);
                Simplify(split,points.Count-1);
                if (ring.Count >= 3) loops.Add(ring.ToArray());
            }
            return loops;
        }
    }
}
