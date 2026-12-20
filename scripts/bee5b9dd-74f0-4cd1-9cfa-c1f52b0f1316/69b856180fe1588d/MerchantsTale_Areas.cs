using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.Enums;
using KodakkuAssist.Data;
using KodakkuAssist.Module.Draw;
using KodakkuAssist.Module.Draw.Manager;
using KodakkuAssist.Module.GameEvent;
using KodakkuAssist.Script;

namespace FA.MerchantsTale
{
    [ScriptType(name: "深读商客奇谭 · 连通红绿区", territorys: [1316],
        guid: "bee5b9dd-74f0-4cd1-9cfa-c1f52b0f1316", version: "0.10.0.1", author: "FA",
        note: "DX11 绘图。绿色仅为当前已识别地面范围的空地，击退时为起点。自动TP默认关闭，先预览青色落点。全队统一可达鸭队序，自动TP需开启 FA Move。默认按 FA Move 已屏蔽水妖强制移动处理，未屏蔽时请关闭忽略强制行进。")]
    public class MerchantsTaleAreas
    {
        [UserSetting("绘制完整绿色区域")]
        public bool ShowSafe { get; set; } = true;
        [UserSetting("危险区颜色")]
        public ScriptColor Red { get; set; } = new() { V4 = new(1,0.12f,0.08f,0.42f) };
        [UserSetting("安全区颜色")]
        public ScriptColor Green { get; set; } = new() { V4 = new(0.05f,0.94f,0.46f,0.43f) };
        [UserSetting("危险边缘扩展（米，0.1 到 1）")]
        public float Margin { get; set; } = 0.15f;
        [UserSetting("另画跟随点名的分散和直线")]
        public bool Targets { get; set; } = true;
        [UserSetting("预测火轮四次半场与优先级接线")]
        public bool PredictWheel { get; set; } = true;
        [UserSetting("输出机制与绘图日志")]
        public bool DebugLog { get; set; }

        public enum MoveMode { 只画区域, 预览落点, 自动TP }
        [UserSetting("移动模式（自动TP需开启 FA Move）")]
        public MoveMode Mode { get; set; } = MoveMode.只画区域;
        [UserSetting("优先级，按可达鸭队序填写 1234 的排列")]
        public string Priority { get; set; } = "1234";
        [UserSetting("空闲时靠拢优先级首位（关闭则靠拢首领）")]
        public bool FollowFirst { get; set; }

        [UserSetting("TP忽略水妖击退（保留击退绘图，不提供防击退）")]
        public bool IgnoreKnockback { get; set; } = true;

        [UserSetting("TP忽略水妖强制行进（需 FA Move 已屏蔽强制移动）")]
        public bool IgnoreMarch { get; set; } = true;

        readonly Movement movement = new();
        readonly FlowLink flow = new();
        int session;
        bool running, failed;
        long lastSend, lastChange, entryUntil;
        Movement.Goal? sent;
        Vector2? proposal;
        int stable;
        string lastHint="";

        [ScriptMethod(name:"玩家连线",eventType:EventTypeEnum.Tether,userControl:false)]
        public void Link(Event e,ScriptAccessory a)
        {
            if (!Hex(e,out uint id)) return;
            lock (board) movement.Tether(id,(uint)e.SourceId,(uint)e.TargetId,Environment.TickCount64);
        }
        [ScriptMethod(name:"解除连线",eventType:EventTypeEnum.TetherRemove,userControl:false)]
        public void Unlink(Event e,ScriptAccessory a)
        {
            Hex(e,out uint id);
            lock (board) movement.Remove((uint)e.SourceId,id,Environment.TickCount64);
        }
        static bool Hex(Event e,out uint id)
        {
            id=0;
            return e.TryGet("Id",out var raw) && uint.TryParse(raw,System.Globalization.NumberStyles.HexNumber,null,out id);
        }

        void Observe(Event e,ScriptAccessory a,uint id)
        {
            var c=Movement.ArenaAt(Board.XZ(e.SourcePosition));
            if (c==default) return;
            if (movement.Arena!=c)
            {
                movement.Enter(c);
                sent=null; proposal=null; stable=0;
            }
            long now=Environment.TickCount64;
            if (id is 45837 or 45516 or 48136 && !running && entryUntil==0) entryUntil=now+8000;
            movement.Cast(id,(uint)e.TargetId,now,Board.XZ(e.SourcePosition));
            lastChange=now;
            if (Mode==MoveMode.只画区域 || running || failed) return;
            running=true;
            Pulse(a,++session);
        }
        void Pulse(ScriptAccessory a,int ticket)
        {
            a.Method.RunDelayed(120,()=>a.Method.RunOnMainThreadAsync(()=>
            {
                lock (board)
                {
                    if (ticket!=session) return;
                    running=false;
                    if (Mode==MoveMode.只画区域 || failed) { flow.Close(); return; }
                    try
                    {
                        if (Mode!=MoveMode.自动TP) flow.Close();
                        if (!UpdateMovement(a)) { flow.Close(); return; }
                        running=true;
                        Pulse(a,ticket);
                    }
                    catch (Exception ex)
                    {
                        failed=true;
                        flow.Close();
                        a.Log.Error("[深读] 本次战斗的自动移动已停止。"+ex.GetBaseException().Message);
                    }
                }
            }));
        }
        bool UpdateMovement(ScriptAccessory a)
        {
            long now=Environment.TickCount64;
            uint me=a.Data.Me;
            var objects=a.Data.Objects;
            bool opening=entryUntil>now;
            if (objects.SearchByEntityId(me) is not KodakkuAssist.Data.IBattleChara player || player.IsDead ||
                (player.StatusFlags & StatusFlags.InCombat)==0) return opening;
            var pos=Board.XZ(player.Position);
            var center=movement.Arena;
            if (center==default && opening)
            {
                foreach (var candidate in new[]{Board.Sea,Board.Fire,Board.Sword})
                {
                    if (!Movement.EntryRange(pos,player.Position.Y,candidate)) continue;
                    if (!objects.Any(o=>o.DataId==Movement.BossId(candidate) && !o.IsDead && o.IsTargetable &&
                        o is KodakkuAssist.Data.IBattleChara enemy && (enemy.StatusFlags & StatusFlags.InCombat)!=0 &&
                        Board.Near(Board.XZ(o.Position),candidate,25))) continue;
                    movement.Enter(candidate);
                    center=candidate;
                    break;
                }
            }
            if (center==default || !Movement.EntryRange(pos,player.Position.Y,center) ||
                !opening && !Board.Near(pos,center,23) || now-lastChange>60000 && !flow.Managed) return opening;
            var boss=objects.FirstOrDefault(o=>o.DataId==Movement.BossId(center) && !o.IsDead &&
                Board.Near(Board.XZ(o.Position),center,25));
            bool bossActive=boss is KodakkuAssist.Data.IBattleChara active && active.IsTargetable &&
                (active.StatusFlags & StatusFlags.InCombat)!=0;
            if (Mode==MoveMode.自动TP && !flow.Connect(PluginInterface(),Movement.BossId(center)))
            {
                proposal=null; sent=null; stable=0;
                return true;
            }
            uint[] ids=Movement.Order(a.Data.PartyList,Priority);
            bool ready=ids.Contains(me) && boss!=null;
            var team=new Movement.Unit[ids.Length];
            for (int i=0;ready && i<ids.Length;i++)
            {
                var member=objects.SearchByEntityId(ids[i]);
                if (member==null || member.IsDead || MathF.Abs(member.Position.Y-center.Y)>2)
                {
                    ready=false;
                    break;
                }
                team[i]=new(ids[i],Board.XZ(member.Position),member.Rotation,
                    member is KodakkuAssist.Data.IBattleChara battle ? battle.ClassJob.RowId : 0u);
            }
            // 缺少队友或首领时不能安排分工，但仍可以按场地事件躲避个人危险。
            if (!ready) team=[new(me,pos)];
            float pad=float.IsFinite(Margin) ? Math.Clamp(Margin,0.1f,1f) : 0.15f;
            var goal=movement.Plan(board,now,me,team,boss==null ? default : Board.XZ(boss.Position),
                FollowFirst,pad,IgnoreKnockback,player.ClassJob.RowId,bossActive ? boss.HitboxRadius : 0,ready,opening && bossActive,IgnoreMarch);
            if (opening && bossActive && Board.Near(pos,center,19.5f) && goal?.Why!="进战入场")
                entryUntil=0;
            if (goal is { } hint && hint.Why!=lastHint)
            {
                lastHint=hint.Why;
                if (hint.Landing!=null || hint.Why.StartsWith("火轮") || hint.Why.StartsWith("剑士") || hint.Why.StartsWith("接刀") || hint.Why.Contains("死刑") || hint.Why.Contains("诱导"))
                    a.Method.TextInfo(hint.Landing!=null ? (Mode==MoveMode.自动TP ? "强制行进 · 到位后自动转向" : "强制行进 · 青色起点，金色终点") : hint.Why,1800,false);
            }
            if (goal is not { } g || !Board.Near(g.P,center,19) ||
                (!g.Urgent && (now-lastChange<160 || Vector2.DistanceSquared(g.P,pos)<0.45f*0.45f)))
            {
                proposal=null; stable=0;
                return true;
            }
            if ((g.Stage==0 || g.Rejoin) && boss?.IsTargetable!=true) return true;
            if (g.Landing is { } landing)
            {
                var end=a.Data.GetDefaultDrawProperties();
                end.Name=Prefix+"MarchEnd";
                end.Position=new Vector3(landing.X,center.Y,landing.Y);
                end.Scale=new(1.1f); end.Color=new(1,0.78f,0.1f,1.5f); end.DestoryAt=350;
                a.Method.RemoveDraw("^"+Prefix+"MarchEnd");
                a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,end);
                if (Mode==MoveMode.自动TP && center==Board.Sea)
                {
                    var result=flow.MarchStep(g,pos,player.Rotation,now,CanSend(g,1,sent,now-lastSend));
                    if (result==FlowLink.MarchResult.Moved) { sent=g; lastSend=now; }
                    if (result==FlowLink.MarchResult.Rejected)
                        a.Method.TextInfo("强制行进 · 移动或面向未获准，请手动处理",2500,true);
                    if (DebugLog && result!=FlowLink.MarchResult.Wait)
                        a.Log.Debug($"[深读] 行进 {g.Arrow} {result} 起点 {g.P} 实测 {pos} 终点 {landing} 面向 {Movement.MarchFacing(g.Arrow,g.P,landing):F3}");
                }
            }
            if (Vector2.DistanceSquared(g.P,pos)<0.35f*0.35f) return true;
            if (proposal is not { } prior || Vector2.DistanceSquared(prior,g.P)>0.36f)
            {
                proposal=g.P; stable=0;
            }
            var dp=a.Data.GetDefaultDrawProperties();
            dp.Name=Prefix+"Goal";
            dp.Position=new Vector3(g.P.X,center.Y,g.P.Y);
            dp.Scale=new(0.8f); dp.InnerScale=new(0.55f);
            dp.Color=new(0.15f,0.9f,1,1.8f); dp.DestoryAt=320;
            a.Method.RemoveDraw("^"+Prefix+"Goal");
            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Donut,dp);
            if (g.Landing!=null || Mode!=MoveMode.自动TP || !CanSend(g,++stable,sent,now-lastSend)) return true;
            if (!flow.Move(center,g.P)) return true;
            sent=g; lastSend=now;
            if (g.Why=="进战入场") entryUntil=0;
            if (DebugLog) a.Log.Debug($"[深读] 已请求 {g.Why} 紧急={g.Urgent} X={g.P.X:F2} Z={g.P.Y:F2}");
            return true;
        }

        static Dalamud.Plugin.IDalamudPluginInterface PluginInterface()
        {
            var service=typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service",true);
            return service.GetProperty("PluginInterface",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)
                ?.GetValue(null) as Dalamud.Plugin.IDalamudPluginInterface
                ?? throw new InvalidOperationException("无法获取可达鸭插件接口");
        }

        internal sealed class FlowLink
        {
            Dalamud.Plugin.IDalamudPluginInterface pi;
            long token;
            uint boss;
            public bool Managed { get; private set; }
            public bool Connect(Dalamud.Plugin.IDalamudPluginInterface api,uint id)
            {
                if (boss!=0 && boss!=id) return false;
                pi=api;
                boss=id;
                if (token>0)
                {
                    if (pi.GetIpcSubscriber<long,bool>("FAMove.Flow.Renew").InvokeFunc(token)) return true;
                    token=0;
                    return false;
                }
                var gate=pi.GetIpcSubscriber<uint,long>("FAMove.Flow.Acquire");
                long result=gate.HasFunction ? gate.InvokeFunc(id) : -1;
                if (result<0) return !Managed;
                Managed=true;
                token=result;
                return token>0;
            }
            public bool Move(Vector3 center,Vector2 to)
            {
                if (boss!=Movement.BossId(center) || !Board.Near(to,center,19)) return false;
                if (!Managed) return Send(pi,center,to);
                return token>0 && pi.GetIpcSubscriber<long,float,float,bool>("FAMove.Flow.Move")
                    .InvokeFunc(token,to.X,to.Y);
            }
            // 托管模式下只接受同一战斗令牌，不在授权失败后降级。
            bool CanFace()
            {
                if (pi==null || boss!=Movement.BossId(Board.Sea)) return false;
                if (Managed) return token>0 && pi.GetIpcSubscriber<long,float,bool>("FAMove.Flow.SetFacing").HasFunction;
                return pi.GetIpcSubscriber<float,bool>("FAMove.SetFacing").HasFunction &&
                    pi.GetIpcSubscriber<bool>("FAMove.IsReady").InvokeFunc();
            }
            internal enum MarchResult { Wait, Moved, Turned, Rejected }
            long lastTurn, rejectedStage;
            public MarchResult MarchStep(Movement.Goal goal,Vector2 position,float rotation,long now,bool canMove)
            {
                if (goal.Landing is not { } end || goal.Arrow is <2161 or >2164 ||
                    goal.Stage-now is <90 or >2500 || rejectedStage==goal.Stage ||
                    !Board.Near(goal.P,Board.Sea,18) || !Board.Near(end,Board.Sea,17) ||
                    !Board.Near(position,Board.Sea,23) || !float.IsFinite(rotation)) return MarchResult.Wait;
                MarchResult Reject()
                {
                    rejectedStage=goal.Stage;
                    return MarchResult.Rejected;
                }
                if (Vector2.DistanceSquared(position,goal.P)>=0.35f*0.35f)
                {
                    if (!canMove || goal.Stage-now<300) return MarchResult.Wait;
                    if (!CanFace() || !Move(Board.Sea,goal.P)) return Reject();
                    // 下一次主线程刷新重新续期、检查行进状态和实测位置。
                    return MarchResult.Moved;
                }
                float radians=Movement.MarchFacing(goal.Arrow,position,end);
                if (!float.IsFinite(radians) || now-lastTurn<150 ||
                    MathF.Abs(MathF.IEEERemainder(rotation-radians,MathF.Tau))<0.025f) return MarchResult.Wait;
                if (!CanFace()) return Reject();
                bool ok=Managed
                    ? pi.GetIpcSubscriber<long,float,bool>("FAMove.Flow.SetFacing").InvokeFunc(token,radians)
                    : pi.GetIpcSubscriber<float,bool>("FAMove.SetFacing").InvokeFunc(radians);
                if (!ok) return Reject();
                lastTurn=now;
                return MarchResult.Turned;
            }
            public void Close()
            {
                var release=Detach();
                release?.Invoke();
            }
            public Action? Detach()
            {
                var api=pi;
                long old=token;
                token=0; boss=0; Managed=false; lastTurn=rejectedStage=0;
                if (old<=0) return null;
                return ()=>
                {
                    try { api.GetIpcSubscriber<long,bool>("FAMove.Flow.Release").InvokeFunc(old); }
                    catch { /* The provider may already be unloaded. A lease expires without renewal. */ }
                };
            }
        }

        internal static bool CanSend(Movement.Goal goal,int stable,Movement.Goal? sent,long elapsed)
        {
            bool same=sent is { } prev && prev.Stage==goal.Stage && prev.Why==goal.Why &&
                Vector2.DistanceSquared(prev.P,goal.P)<1;
            // 紧急避险无需等两次相同预览。若被拉回危险区，允许重新发出同一落点。
            if (goal.Urgent) return sent==null || elapsed>=(same ? 450 : 120);
            if (stable<2 || elapsed<(goal.Stage==0 && !goal.Rejoin ? 1800 : 420)) return false;
            if (goal.Rejoin) return !same || elapsed>=1000;
            return !same || goal.Stage==0 && elapsed>=4000;
        }

        internal static bool Send(Dalamud.Plugin.IDalamudPluginInterface pi, Vector3 center, Vector2 target)
        {
            if (center!=Board.Sea && center!=Board.Fire && center!=Board.Sword || !Board.Near(target,center,19))
                throw new InvalidOperationException("落点不在当前场地内");
            if (!pi.GetIpcSubscriber<bool>("FAMove.IsReady").InvokeFunc()) return false;
            if (!pi.GetIpcSubscriber<float,float,bool>("FAMove.TeleportXZ").InvokeFunc(target.X,target.Y))
                throw new InvalidOperationException("FA Move 拒绝本次 TP");
            return true;
        }

        const string Prefix = "FA_MT1316_";
        readonly Board board = new();
        readonly Dictionary<ulong,uint> objects = new();
        int revision;

        public void Init(ScriptAccessory a)
        {
            lock (board)
            {
                revision++;
                if (flow.Detach() is { } release) a.Method.RunOnMainThreadAsync(release);
                session++; running=false; failed=false;
                sent=null; proposal=null; stable=0; lastSend=entryUntil=0;
                lastHint="";
                movement.Reset();
                board.Reset();
                objects.Clear();
                a.Method.RemoveDraw("^"+Prefix);
            }
        }

        [ScriptMethod(name:"战斗切换清理",eventType:EventTypeEnum.CombatChanged,userControl:false)]
        public void Combat(Event e, ScriptAccessory a)
        {
            lock (board)
            {
                if (running && flow.Managed && a.Data.Objects.SearchByEntityId(a.Data.Me) is KodakkuAssist.Data.IBattleChara me &&
                    !me.IsDead && (me.StatusFlags & StatusFlags.InCombat)!=0) return;
                Init(a);
                if (Mode==MoveMode.只画区域) return;
                // 事件和对象表可能相差几帧。仅在本人和指定首领都处于战斗中时进场。
                lastChange=Environment.TickCount64;
                entryUntil=lastChange+8000;
                running=true;
                Pulse(a,++session);
            }
        }

        [ScriptMethod(name:"结算确认与水流补画",eventType:EventTypeEnum.ActionEffect,
            eventCondition:["ActionId:regex:^(45[0-9]{3}|46[0-9]{3}|47[0-9]{3})$"],userControl:false)]
        public void Resolved(Event e, ScriptAccessory a)
        {
            uint id=e.ActionId;
            lock (board)
            {
                long now=Environment.TickCount64;
                bool changed=board.Resolve(id,now);
                movement.Resolve(id,now);
                if (id==45825) changed|=board.Current(Board.XZ(e.SourcePosition),e.SourceRotation,now);
                if (!changed) return;
                if (DebugLog) a.Log.Debug($"[深读] 结算 {id}，保留本轮 180ms");
                Schedule(a);
            }
        }

        [ScriptMethod(name:"读条与组合区域",eventType:EventTypeEnum.StartCasting,userControl:false)]
        public void Cast(Event e, ScriptAccessory a)
        {
            uint id = e.ActionId;
            if (Board.Duration(id)!=0 || id is 45771 or 45773 or 45809 or 45837 or 45516 or 48136 or
                45816 or 45811 or 45518 or 45836 or 47089 or 45821 or 45834 or 47090 or 46652 or 48652 or 46646 or
                45520 or 46677 or 46666 or 45483 or 45490 or 45199 or 45812 or 45815 or >=47562 and <=47565)
                lock (board) Observe(e,a,id);
            if (id is 45816 or 45811 or 45518 or 45836)
            {
                if (!Targets || e.TargetId is 0 or 0xE0000000) return;
                var dp = a.Data.GetDefaultDrawProperties();
                dp.Name = Prefix+"Target_"+id+"_"+e.TargetId;
                dp.Owner = e.TargetId;
                dp.Scale = new(id==45518 ? 4 : 15);
                dp.Color = Red.V4;
                if (id!=45836 && e.TargetId==a.Data.Me)
                    dp.Color=new Vector4(1f,0.72f,0.08f,0.28f);
                dp.DestoryAt = id==45811 ? 6000 : 5000;
                if (id==45836)
                {
                    dp.Owner=e.SourceId;
                    dp.TargetObject=e.TargetId;
                    dp.Scale=new(6,70);
                }
                a.Method.SendDraw(DrawModeEnum.Dx11,id==45836 ? DrawTypeEnum.Rect : DrawTypeEnum.Circle,dp);
                return;
            }
            if (Board.Duration(id)==0 && id is not (48652 or 45771 or 45773 or 45809 or 45837 or 45516 or 48136)) return;
            lock (board)
            {
                var src = Board.XZ(e.SourcePosition);
                var dest = e.TryGet("EffectPosition",out _) ? Board.XZ(e.EffectPosition) : default;
                int ms = Number(e,"DurationMilliseconds");
                if (DebugLog) a.Log.Debug($"[深读] 技能 {id} 源 {src} 目标 {dest} 角度 {e.SourceRotation} 时长 {ms}");
                if (id==48652)
                {
                    if (!Board.Near(dest,Board.Sword) && e.TryGet("TargetPosition",out _)) dest=Board.XZ(e.TargetPosition);
                    movement.Blade((uint)e.SourceId,(uint)e.TargetId,src,dest,Environment.TickCount64);
                }
                if (board.Cast(id,src,dest,e.SourceRotation,Environment.TickCount64,ms)) Schedule(a);
            }
        }

        static int Number(Event e,string key) => e.TryGet(key,out var s) && int.TryParse(s,out int n) ? n : 0;

        [ScriptMethod(name:"歌队站位",eventType:EventTypeEnum.AddCombatant,userControl:false)]
        public void Singer(Event e, ScriptAccessory a)
        {
            int oid=Number(e,"DataId");
            if (oid==0) oid=Number(e,"SourceDataId");
            if (oid is >=19093 and <=19096) lock(board) board.Singer(oid,Board.XZ(e.SourcePosition));
        }
        [ScriptMethod(name:"歌队顺序",eventType:EventTypeEnum.VfxEvent,userControl:false)]
        public void Song(Event e, ScriptAccessory a)
        {
            int id=Number(e,"Id");
            if (id==0) id=Number(e,"VfxId");
            if (id is <2741 or >2744) return;
            lock (board) if (board.Song(id,Environment.TickCount64)) Schedule(a);
        }
        [ScriptMethod(name:"火轮转向与玩家点名",eventType:EventTypeEnum.TargetIcon,userControl:false)]
        public void Icon(Event e, ScriptAccessory a)
        {
            if (Hex(e,out uint marker))
                lock (board) movement.Icon(marker,(uint)e.TargetId,Environment.TickCount64);
            if (!PredictWheel || !e.TryGet("Id",out var raw) ||
                !uint.TryParse(raw,System.Globalization.NumberStyles.HexNumber,null,out var icon)) return;
            lock (board) if (board.Wheel(icon,Environment.TickCount64)) Schedule(a);
        }
        [ScriptMethod(name:"水球与宝物记录",eventType:EventTypeEnum.ObjectChanged,userControl:false)]
        public void ObjectChange(Event e, ScriptAccessory a)
        {
            uint oid=(uint)Number(e,"DataId");
            if (oid is <0x1EBF1B or >0x1EBF1D || !e.TryGet("Operate",out var op)) return;
            lock (board)
            {
                if (op!="Add") { objects.Remove(e.SourceId); return; }
                objects[e.SourceId]=oid;
                if (oid==0x1EBF1B && board.Hydro(Board.XZ(e.SourcePosition),Environment.TickCount64)) Schedule(a);
            }
        }
        [ScriptMethod(name:"宝物启动",eventType:EventTypeEnum.ObjectEffect,userControl:false)]
        public void Treasure(Event e, ScriptAccessory a)
        {
            if (Number(e,"Id1")!=16 || Number(e,"Id2")!=32) return;
            lock (board)
            {
                if (objects.TryGetValue(e.SourceId,out uint oid) && oid is 0x1EBF1C or 0x1EBF1D &&
                    board.Treasure(Board.XZ(e.SourcePosition),oid==0x1EBF1D,Environment.TickCount64)) Schedule(a);
            }
        }

        [ScriptMethod(name:"个人方向与分工状态获得",eventType:EventTypeEnum.StatusAdd,userControl:false)]
        public void Gain(Event e,ScriptAccessory a) => Status(e,a,true);
        [ScriptMethod(name:"个人方向与分工状态消失",eventType:EventTypeEnum.StatusRemove,userControl:false)]
        public void Lose(Event e,ScriptAccessory a) => Status(e,a,false);
        void Status(Event e,ScriptAccessory a,bool gain)
        {
            lock (board) movement.Status(e.StatusId,(uint)e.TargetId,gain,Environment.TickCount64,Number(e,"DurationMilliseconds"));
            if (e.TargetId!=a.Data.Me || e.StatusId is <4773 or >4787) return;
            lock (board)
            {
                int mask=(int)e.StatusId-4772;
                if (!gain && mask!=board.Mask) return;
                board.SetMask(gain ? mask : 0,Environment.TickCount64);
                Schedule(a);
            }
        }

        void Schedule(ScriptAccessory a,int delay=65)
        {
            int ticket=++revision;
            a.Method.RunDelayed(delay,()=>a.Method.RunOnMainThreadAsync(()=>
            {
                lock(board)
                {
                    if (ticket!=revision) return;
                    long now=Environment.TickCount64;
                    var frame=board.Frame(now);
                    a.Method.RemoveDraw("^"+Prefix+"Floor");
                    if (frame.Next==0) return;
                    int wait=(int)Math.Max(1,frame.Next-now);
                    if (frame.Danger.Count>0)
                    {
                        float pad=float.IsFinite(Margin) ? Math.Clamp(Margin,0.1f,1) : 0.15f;
                        var safe=Outline.Trace(board.Center,frame.Danger,pad);
                        void Paint(List<Vector3[]> rings, bool green, string suffix="")
                        {
                            var dp=a.Data.GetDefaultDrawProperties();
                            dp.Name=Prefix+"Floor"+(green ? "G" : "R")+ticket+suffix;
                            dp.Position=board.Center;
                            dp.Scale=Vector2.One;
                            dp.PolygonSpace=PolygonSpace.World;
                            dp.Polygon=rings;
                            dp.Color=green ? Green.V4 : Red.V4;
                            dp.DestoryAt=wait;
                            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Polygon,dp);
                        }
                        // 炎舞直条从场边向外延伸，不能用场内绿区的补集代替原始范围。
                        if (frame.Ids.All(Board.IsFireStrip))
                        {
                            for (int i=0;i<frame.Danger.Count;i++)
                                Paint([Outline.Rectangle(frame.Danger[i],board.Center.Y)],false,"_"+i);
                        }
                        else Paint(new List<Vector3[]>(safe) { Outline.Border(board.Center) },false);
                        if (ShowSafe && frame.Green && safe.Count>0) Paint(safe,true);
                        if (DebugLog) a.Log.Debug($"[深读] {string.Join(",",frame.Ids)} 空地轮廓 {safe.Count} 绿区 {frame.Green} 刷新 {wait}ms");
                    }
                    Schedule(a,wait);
                }
            }));
        }
    }

    // 只记录当前战斗的事件。每次执行都用当前轮次、实际队伍和实时坐标重新求解。
    internal sealed class Movement
    {
        internal readonly record struct Unit(uint Id, Vector2 P,float Rotation=float.NaN,uint Job=0);
        internal readonly record struct Goal(Vector2 P, string Why, long Stage, bool Urgent=false,Vector2? Landing=null,uint Arrow=0,bool Rejoin=false);
        readonly record struct Mark(uint Key, long Until, float Spread);
        internal const float WaterGap=16f;
        internal readonly record struct Chain(uint Other, uint Kind, long Since, long Until)
        {
            // 376 初始也会出现，先留出转为 377 的时间，持续过近才退到旧间距。
            internal float Gap(long now) => Kind switch
            {
                376 when now-Since>=3500 => 25.5f,
                376 or 377 => WaterGap,
                163 => 21,
                _ => 27
            };
        }
        readonly Dictionary<uint,Mark> marks = new();
        readonly Dictionary<uint,(uint Icon,long Until)> gathering = new();
        readonly Dictionary<uint,Chain> chains = new();
        readonly Dictionary<uint,long> brokenAt = new();
        readonly Dictionary<uint,(int Value,long Until)> masks = new();
        readonly Dictionary<uint,long> forced = new();
        long lockonTime, heavenTime, blocked, settle, lastEvent, march, marchPause;
        uint lockon, heaven;
        // 以点名读条为准。图标给出较早的目标，有些辅助单位读条仅指向自身。
        uint tankAction,tankPlayer;
        long tankUntil, tankStage;
        Vector2? tankOrigin,tankSpot;
        enum Bait { None, Water, Fire, Sword }
        Bait bait;
        int drops;
        long baitStart, lastDrop, baitUntil;
        bool bladeCombo;
        void ResetAssignments()
        {
            tankAction=tankPlayer=0; tankUntil=tankStage=0; tankOrigin=tankSpot=null;
            bait=Bait.None; drops=0; baitStart=lastDrop=baitUntil=0; bladeCombo=false;
        }
        internal void Tank(uint id,uint target,long now,Vector2? source=null)
        {
            if (target is 0 or 0xe0000000 || target>=0x40000000) return;
            if (source==null && id==tankAction && now<tankUntil && tankOrigin!=null) return;
            if (id!=tankAction || tankPlayer!=target || tankUntil<now)
            {
                tankOrigin=tankSpot=null;
                tankStage=now;
            }
            tankPlayer=target; tankAction=id;
            if (source is { } p && Board.Near(p,Arena,24) && tankOrigin!=p)
            {
                tankOrigin=p;
                tankSpot=null;
            }
            tankUntil=now+5480;
            settle=Math.Max(settle,tankUntil);
        }

        Goal? TankPlan(long now,uint me,Unit[] team,Vector2 boss,List<Area> danger,float pad,float radius)
        {
            if (now>=tankUntil || now-tankStage<130) return null;
            int slot=Array.FindIndex(team,u=>u.Id==tankPlayer);
            if (slot<0) return null;
            var center=Board.XZ(Arena);
            tankOrigin??=boss;
            var origin=tankOrigin.Value;
            var axis=origin-center;
            axis=axis.LengthSquared()<4 ? -Vector2.UnitY : Vector2.Normalize(axis);
            // 以首领为原点向外引，优先让危险方向背离场中。单体死刑不设虚构的溅射圈。
            bool single=tankAction==46646, laser=tankAction==45836;
            // 仍向场外引死刑，按目标圈调节距离，不改变其他人躲避的方向。
            float pull=radius>0 ? Math.Clamp(radius+2.7f,4.5f,6) : 6;
            var desired=origin+axis*(single ? 3 : pull);
            Vector2? tank=tankSpot is { } locked && Safe(locked,center,danger,pad) ? locked : null;
            var grid=tank==null ? Grid(center,danger,pad) : [];
            float best=float.MaxValue;
            foreach (var p in grid)
            {
                var d=p-origin;
                if (d.LengthSquared()<(single ? 4 : 16) || d.LengthSquared()>81) continue;
                float cost=Vector2.DistanceSquared(desired,p);
                if (!single)
                {
                    var zone=laser ? Area.Front(origin,Vector2.Normalize(d),3,70) : Area.Circle(p,4);
                    foreach (var u in team)
                        if (u.Id!=tankPlayer && zone.Clearance(u.P)<pad) cost+=35;
                }
                if (cost<best) { tank=p; best=cost; }
            }
            if (tank is not { } target) { tankSpot=null; return null; }
            tankSpot=target;
            if (me==tankPlayer) return new Goal(target,laser ? "直线死刑外引" : single ? "单体死刑定位" : "圆形死刑外引",tankStage);
            if (single) return null;
            var actual=team[slot].P;
            var away=new List<Area>(danger);
            foreach (var anchor in new[]{target,actual})
            {
                if (laser && Vector2.DistanceSquared(origin,anchor)<0.01f) continue;
                away.Add(laser ? Area.Front(origin,Vector2.Normalize(anchor-origin),3,70) : Area.Circle(anchor,4));
            }
            var safe=Grid(center,away,pad);
            if (safe.Count==0) return null;
            var behind=origin-Vector2.Normalize(target-origin)*5;
            var dodge=Nearest(safe,behind,away,center);
            if (radius>0 && Reach(team.First(u=>u.Id==me).Job)==3 && Vector2.Distance(dodge,boss)>radius+3)
            {
                var back=safe.Where(p=>Vector2.Dot(p-origin,target-origin)<0).ToList();
                if (back.Count>0) dodge=CombatPoint(back,boss,radius,behind,away,center);
            }
            return new Goal(dodge,"避让死刑",tankStage);
        }

        void BeginBait(Bait kind,long now,int duration)
        {
            bait=kind; baitStart=now; baitUntil=now+duration; drops=0; lastDrop=0;
            bladeCombo=false;
        }
        void Drop(Bait kind,long now)
        {
            if (bait!=kind || now>baitUntil) BeginBait(kind,now,kind==Bait.Sword ? 26000 : 11000);
            // 同一波每人都有一个读条，按波次推进，不按包数推进。
            if (lastDrop!=0 && now-lastDrop<900) return;
            lastDrop=now;
            drops++;
        }
        void BaitCast(uint id,long now)
        {
            switch (id)
            {
                case 45834: BeginBait(Bait.Water,now,11500); break;
                case 45835: Drop(Bait.Water,now); break;
                case 45483: BeginBait(Bait.Fire,now,28000); break;
                case 45526: Drop(Bait.Fire,now); break;
                case 46666: BeginBait(Bait.Sword,now,33000); break;
                case 46747: Drop(Bait.Sword,now); break;
                case 46667: Drop(Bait.Sword,now); drops=4; baitUntil=now+4250; break;
                case 46671: case 46677: case 45490:
                case >=47562 and <=47565: bait=Bait.None; break;
            }
        }

        // 赋予方向的扇形和按方向判定的四格剑阵分别处理。方向位表示剑的来向。
        Goal? SwordGrid(Board board,long now,uint me,Unit[] team,float pad)
        {
            var wave=board.Waves.Where(w=>w.Id is 46673 or 47762).OrderBy(w=>w.Due).ToArray();
            if (wave.Length==0) return null;
            var first=wave[0];
            var blades=wave.Where(w=>w.Id==first.Id && w.Due-first.Due<500).ToArray();
            if (blades.Length!=4 || blades.Aggregate(0,(bits,w)=>bits|w.Bit)!=15) return null;
            bool align=first.Id==46673;
            var center=Board.XZ(Arena);
            int mine=MaskOf(me,now);
            if (!align && mine==0) return null;
            // 后段已有两个红方向时保留原来的个人避让与换线分工。
            if (align && (BitOperations.PopCount((uint)mine)>=2 || board.Waves.Any(w=>w.Id==46681))) return null;
            // 同一轮落圈会在剑阵判定前数百毫秒锁定。新圈尚未爆炸，不能为避它提前换格。
            var floor=board.Waves.Where(w=>w.Bit==0 && (w.Release<=now || w.Due<=first.Due+500 ||
                w.Id==46747 && w.Due<=first.Due+4000))
                .Select(w=>w.Shape).Distinct().ToList();
            int common=mine;
            foreach (var u in team) common|=MaskOf(u.Id,now);
            Goal? Pick(int mask)
            {
                var hazards=new List<Area>(floor);
                foreach (var w in blades)
                    if ((mask&w.Bit)!=0 && !hazards.Contains(w.Shape)) hazards.Add(w.Shape);
                var grid=Grid(center,hazards,pad);
                if (grid.Count==0) return null;
                if (align)
                {
                    // 先南后东。已有一个红方向时改选相邻轴，保留一横一纵两个可用方向。
                    foreach (int bit in new[]{8,2,4,1})
                    {
                        if ((mask&bit)!=0 || (mine is 1 or 2 && bit<=2) || (mine is 4 or 8 && bit>=4)) continue;
                        var cone=blades.First(w=>w.Bit==bit).Shape;
                        var inside=grid.Where(p=>cone.Clearance(p)<=-pad).ToList();
                        if (inside.Count!=0) return new Goal(Nearest(inside,center+cone.Forward*8,hazards,center),
                            "剑士扇形选向",first.Due);
                    }
                    return null;
                }
                // 每端使用同一场地坐标评分，不受玩家起点、朝向或队序影响。
                var point=grid.MinBy(p=>
                {
                    var r=Vector2.Abs(p-center);
                    return Score(p,center,hazards,center)+2*(MathF.Abs(r.X-16)+MathF.Abs(r.Y-16));
                });
                return new Goal(point,"剑士四格诱导",first.Due);
            }
            return Pick(common) ?? (common!=mine ? Pick(mine) : null);
        }

        Goal? BaitPlan(Board board,long now,uint me,Unit[] team,List<Area> current,float pad,Vector2 boss,float radius)
        {
            if (bait==Bait.None || now>=baitUntil || now<blocked || now-baitStart<160 ||
                lastDrop!=0 && now-lastDrop<150 || now<tankUntil) return null;
            var center=Board.XZ(Arena);
            var hazards=new List<Area>(current);
            bool finish=false, exit=false;
            string label;
            Vector2 preferred;
            // 选下一次引导站位时也排除已经锁定但尚未爆炸的圈。
            foreach (var w in board.Waves)
            {
                if (w.Id is 45835 or 45526 or 46747 or 46667 ||
                    w.Id is 45487 or 46669 && w.Due<=now+2450)
                    if (!hazards.Contains(w.Shape)) hazards.Add(w.Shape);
            }
            if (bait==Bait.Water)
            {
                if (marks.Values.Any(x=>x.Until>now)) return null;
                exit=drops>=3;
                preferred=center+new Vector2(-10+10*drops,-13);
                label="水球诱导";
            }
            else if (bait==Bait.Fire)
            {
                // 读条开始即在同一边集合，火球出现后根据新危险修正。
                var stack=team.Where(u=>marks.TryGetValue(u.Id,out var mark) && mark.Key==318 && mark.Until>now).ToArray();
                if (stack.Length>1) return null;
                exit=drops>=4 || stack.Length==1;
                if (stack.Length==1 && me!=stack[0].Id && Safe(stack[0].P,center,hazards,pad))
                    return new Goal(stack[0].P,"火圈后跟随分摊",lastDrop);
                preferred=center+(drops switch
                {
                    0=>new Vector2(17,17), 1=>new Vector2(17,4),
                    2=>new Vector2(17,-10), _=>new Vector2(4,-17)
                });
                label="火圈诱导";
            }
            else
            {
                if (bladeCombo) return null;
                exit=drops>3;
                finish=drops==3;
                label=finish ? "八方诱导" : "剑士落圈诱导";
                preferred=center+(drops switch
                {
                    0=>new Vector2(16,-16), 1=>new Vector2(16,-4),
                    2=>new Vector2(16,8), _=>new Vector2(17,17)
                });
            }
            var grid=Grid(center,hazards,pad);
            if (grid.Count==0) return null;
            if (exit)
            {
                // 最后一轮已锁定后再靠近，保持全队相同的集合点，水球仍预留强制行进起点。
                var rally=radius>0 && bait!=Bait.Water ? CombatPoint(grid,boss,radius,center,hazards,center)
                    : Nearest(grid,center,hazards,center);
                return new Goal(rally,bait==Bait.Fire ? "火圈后集合" : "诱导后撤离",lastDrop);
            }
            Vector2 next=default;
            float best=float.MaxValue;
            foreach (var p in grid)
            {
                float cost=Score(p,preferred,hazards,center);
                if (bait!=Bait.Water)
                {
                    var r=Vector2.Abs(p-center);
                    cost+=3*Math.Max(0,15-Math.Max(r.X,r.Y));
                    if (finish) cost+=2*Math.Max(0,15-Math.Min(r.X,r.Y));
                }
                if (cost<best) { best=cost; next=p; }
            }
            return new Goal(next,label+" "+(drops+1),lastDrop==0 ? baitStart : lastDrop);
        }

        readonly Dictionary<uint,(uint Id,long Due)> arrows=new();
        readonly Dictionary<uint,long> dark=new();
        readonly Dictionary<uint,uint> swords=new();
        readonly Dictionary<uint,uint> bends=new();
        readonly Dictionary<uint,(Vector2 Start,Vector2 Bend)> blades=new();
        uint fireHolder;
        long fireStart,fireLink,swordStart,bladeStart,seaStart;
        internal void ResetSpecial()
        {
            marchPlan=null; arrows.Clear(); dark.Clear(); swords.Clear(); bends.Clear(); blades.Clear();
            fireHolder=0; fireStart=fireLink=swordStart=bladeStart=seaStart=0;
        }
        internal void Blade(uint source,uint bend,Vector2 start,Vector2 turn,long now)
        {
            if (Arena!=Board.Sword || !Board.Near(start,Arena,21) || !Board.Near(turn,Arena,21)) return;
            if (now-bladeStart>1500) { blades.Clear(); bladeStart=now; }
            blades[source]=(start,turn);
            if (bend!=0 && bend!=0xe0000000) bends[source]=bend;
        }
        static Vector2 UnitDir(float rad) => new(MathF.Sin(rad),MathF.Cos(rad));
        static float Offset(uint status) => status switch
        {
            2161=>0, 2162=>MathF.PI, 2163=>MathF.PI/2, 2164=>-MathF.PI/2, _=>float.NaN
        };
        internal static Vector2 MarchVector(uint status,float rotation) => UnitDir(rotation+Offset(status))*18;
        internal static float MarchFacing(uint status,Vector2 start,Vector2 end)
        {
            var path=end-start;
            if (path.LengthSquared()<1) return float.NaN;
            return MathF.IEEERemainder(MathF.Atan2(path.X,path.Y)-Offset(status),MathF.Tau);
        }

        // 高优先级从东北开始，双人取对角。每个终点只在本象限的小范围内微调。
        // 反推半径 18 米的起点，不把会被技能改变的瞬时朝向作为选点输入。
        Goal? marchPlan;
        Goal? March(Board board,Unit[] team,uint me,long now,float pad)
        {
            if (!arrows.TryGetValue(me,out var my) || my.Due-now is >2500 or <90) return null;
            int mine=Array.FindIndex(team,u=>u.Id==me);
            if (mine<0) return null;
            var center=Board.XZ(Board.Sea);
            int corner=team.Length==2 ? mine*2 : mine;
            var signs=new Vector2(corner<2 ? 1 : -1, corner is 0 or 3 ? -1 : 1);
            var anchor=center+signs*14.5f;
            bool Clear(Vector2 p,Vector2 end)
            {
                if (!Board.Near(p,Arena,18) || !Board.Near(end,Arena,17)) return false;
                foreach (var w in board.Waves)
                {
                    if (w.Id==45820 || w.Expire<=now || w.Due>my.Due+3400) continue;
                    // 起步前的水球会消失，只检查起点。其余伤害按预计判定位置检查。
                    if (w.Due<=my.Due && w.Shape.Clearance(p)<pad) return false;
                    if (w.Expire<my.Due) continue;
                    int lo=Math.Clamp((int)((w.Due-my.Due-200)/100),0,30);
                    int hi=Math.Clamp((int)((w.Expire-my.Due+200)/100),0,30);
                    for (int k=lo;k<=hi;k++)
                        if (w.Shape.Clearance(Vector2.Lerp(p,end,k/30f))<pad+0.3f) return false;
                }
                return true;
            }
            if (marchPlan is { Landing: { } previous } old && old.Stage==my.Due && old.Arrow==my.Id &&
                Vector2.DistanceSquared(previous,anchor)<=9 && Clear(old.P,previous)) return old;
            marchPlan=null;
            float angle=MathF.Atan2(signs.X,signs.Y);
            for (int radius=0;radius<=2;radius++)
            for (int x=-radius;x<=radius;x++)
            for (int z=-radius;z<=radius;z++)
            {
                if (Math.Max(Math.Abs(x),Math.Abs(z))!=radius) continue;
                var end=anchor+new Vector2(x,z);
                for (int step=0;step<72;step++)
                {
                    int turn=(step+1)/2*(step%2==0 ? -1 : 1);
                    var start=end-18*UnitDir(angle+turn*MathF.PI/36);
                    if (!Clear(start,end)) continue;
                    return marchPlan=new Goal(start,"强制行进起点",my.Due,true,end,my.Id);
                }
            }
            return null;
        }

        Goal? WheelPlan(Board board,long now,uint me,Unit[] team,Vector2 boss,List<Area> danger,float pad,float meleeRadius)
        {
            if (fireStart==0 || now-fireStart>34200 || !board.WheelReady) return null;
            var next=board.Waves.Where(w=>w.Id==45463 && w.Expire>now).OrderBy(w=>w.Due).ToArray();
            if (next.Length==0) return null;
            int round=4-next.Length;
            if (round is <0 or >3) return null;
            // 半场按结算推进，线转手本身不算下一轮。
            int index=-1;
            for (int j=0;j<team.Length;j++)
            {
                int n=(round+j)%team.Length;
                if (dark.GetValueOrDefault(team[n].Id)<=next[0].Due) { index=n; break; }
            }
            int mine=Array.FindIndex(team,u=>u.Id==me);
            var center=Board.XZ(Arena);
            var safe=-next[0].Shape.Forward;
            long stage=next[0].Due;
            bool taking=mine==index;
            var anchor=center+safe*(taking ? 3.5f : 10)+Vector2.UnitX*(taking ? 0 : (mine-(team.Length-1)*0.5f)*3);
            if (taking && fireHolder!=0 && fireHolder!=me && now-fireLink<22000)
            {
                int old=Array.FindIndex(team,u=>u.Id==fireHolder);
                if (old>=0)
                {
                    var line=team[old].P-boss;
                    if (line.LengthSquared()>4)
                    {
                        var intercept=boss+Vector2.Normalize(line)*Math.Min(2.2f,line.Length()*0.5f);
                        if (Safe(intercept,center,danger,pad) && Vector2.Dot(intercept-center,safe)>pad)
                            return new Goal(intercept,$"火轮第{round+1}次截线",stage);
                    }
                }
            }
            // 让线者仍沿自己的射线站在截线点外侧，已持线的人先维持原让线距离。
            if (!taking && fireHolder!=me && meleeRadius>0)
            {
                var ray=Vector2.Normalize(anchor-center);
                var near=center+ray*Math.Clamp(meleeRadius+2.7f,6,Vector2.Distance(anchor,center));
                if (Vector2.Distance(near,boss)>=5.5f && Vector2.Dot(near-center,safe)>pad &&
                    Safe(near,center,danger,pad)) anchor=near;
            }
            if (!Safe(anchor,center,danger,pad)) return null;
            return new Goal(anchor,$"火轮第{round+1}次"+(taking ? "接线" : "让线"),stage);
        }

        static int SwordBit(uint kind) => kind switch {357=>8,358=>1,359=>2,360=>4,_=>0};
        // 同时匹配所有方向，防止两个方向都选中同一名队员。
        Goal? Swap(long now,uint me,Unit[] team,Vector2 boss,List<Area> danger,float pad)
        {
            if (swordStart==0 || now-swordStart is <280 or >7800 || swords.Count==0) return null;
            var lines=swords.OrderBy(k=>k.Value).ThenBy(k=>k.Key).ToArray();
            if (lines.Length>team.Length || lines.Any(k=>!team.Any(u=>u.Id==k.Key))) return null;
            int best=int.MaxValue;
            var used=new bool[team.Length];
            var picks=new int[lines.Length];
            int[] assigned=null;
            void Match(int i,int cost)
            {
                if (cost>=best) return;
                if (i==lines.Length) { best=cost; assigned=(int[])picks.Clone(); return; }
                int bit=SwordBit(lines[i].Value);
                for(int j=0;j<team.Length;j++)
                {
                    int mask=MaskOf(team[j].Id,now);
                    if (used[j] || mask==0 || (mask&bit)!=0) continue;
                    int after=mask|bit;
                    int penalty=((after&3)==3 || (after&12)==12) && BitOperations.PopCount((uint)mask)==1 ? 20 : 0;
                    used[j]=true; picks[i]=j;
                    Match(i+1,cost+penalty+(team[j].Id==lines[i].Key ? 0 : 5+j+(swords.ContainsKey(team[j].Id) ? 6 : 0)));
                    used[j]=false;
                }
            }
            Match(0,0);
            if (assigned==null) return null;
            var center=Board.XZ(Arena);
            int mine=Array.FindIndex(team,u=>u.Id==me);
            int take=Array.IndexOf(assigned,mine);
            int give=Array.FindIndex(lines,k=>k.Key==me);
            if (take<0 && give<0) return null;
            if (give>=0 && take==give && Safe(team[mine].P,center,danger,pad)) return new Goal(team[mine].P,"剑士持线",swordStart);
            // 两名持线者互换时由优先级高者先穿线，另一人维持线段。
            if (take>=0 && give!=take)
            {
                int old=Array.FindIndex(team,u=>u.Id==lines[take].Key);
                if (give<0 || mine<old || !assigned.Contains(old))
                {
                    Vector2 ray=team[old].P-boss;
                    for(int j=5;j>=2;j--)
                    {
                        var p=boss+ray*(0.1f*j);
                        if (ray.LengthSquared()>4 && Safe(p,center,danger,pad))
                            return new Goal(p,"剑士换线",swordStart+lines[take].Value);
                    }
                }
            }
            if (give>=0)
            {
                var axis=team[mine].P-boss;
                if (axis.LengthSquared()>=36 && Safe(team[mine].P,center,danger,pad)) return new Goal(team[mine].P,"剑士送线",swordStart);
                for (int i=0;i<8;i++)
                {
                    var p=boss+UnitDir((mine*2+i)*MathF.PI/4)*9;
                    if (Safe(p,center,danger,pad)) return new Goal(p,"剑士送线",swordStart);
                }
            }
            return null;
        }

        Goal? BladePlan(long now,uint me,List<Area> danger,float pad)
        {
            int mask=MaskOf(me,now);
            if (bladeStart==0 || now-bladeStart is <320 or >7100 || mask==0) return null;
            foreach (var (source,blade) in blades)
            {
                if (!bends.TryGetValue(source,out uint joint) || bends.GetValueOrDefault(joint)!=me) continue;
                var d=blade.Bend-blade.Start;
                if (d.LengthSquared()<1) continue;
                d=Vector2.Normalize(d);
                var center=Board.XZ(Arena);
                bool Clear(Vector2 p)
                {
                    if (!Safe(p,center,danger,pad)) return false;
                    foreach(var (id,other) in blades)
                    {
                        if (id==source) continue;
                        var path=other.Bend-other.Start;
                        var closest=other.Start+path*Math.Clamp(Vector2.Dot(p-other.Start,path)/Math.Max(0.01f,path.LengthSquared()),0,1);
                        if (Vector2.DistanceSquared(p,closest)<9) return false;
                    }
                    return true;
                }
                if ((mask&Board.DirectionBit(d))==0)
                {
                    var p=blade.Start+d*3;
                    if (Clear(p)) return new Goal(p,"接刀直线",bladeStart);
                }
                var side=new Vector2(d.Y,-d.X);
                foreach (var dir in new[]{side,-side})
                {
                    if ((mask&Board.DirectionBit(dir))!=0) continue;
                    for (int k=6;k>=3;k--)
                    {
                        var p=blade.Bend+dir*k;
                        if (Clear(p)) return new Goal(p,"接刀折线",bladeStart);
                    }
                }
            }
            return null;
        }

        internal Vector3 Arena;
        internal static uint BossId(Vector3 c) => c==Board.Sea ? 0x4A94u : c==Board.Fire ? 0x4A6Du : 0x4B17u;
        internal static Vector3 ArenaAt(Vector2 p) => Board.Near(p,Board.Sea,32) ? Board.Sea :
            Board.Near(p,Board.Fire,32) ? Board.Fire : Board.Near(p,Board.Sword,32) ? Board.Sword : default;

        internal void Reset()
        {
            ResetSpecial();
            ResetAssignments();
            Arena=default;
            marks.Clear(); gathering.Clear(); chains.Clear(); brokenAt.Clear(); masks.Clear(); forced.Clear();
            lockon=heaven=0; lockonTime=heavenTime=blocked=settle=lastEvent=march=marchPause=0;
        }
        internal void Enter(Vector3 c)
        {
            if (Arena==c) return;
            Reset();
            Arena=c;
        }
        internal static uint[] Order(IEnumerable<uint> party,string digits)
        {
            var ids=party.ToArray();
            if (ids.Length is <1 or >4 || ids.Contains(0u) || ids.Distinct().Count()!=ids.Length ||
                digits==null || digits.Length!=4 || string.Concat(digits.OrderBy(c=>c))!="1234") return [];
            return digits.Where(c=>c-'1'<ids.Length).Select(c=>ids[c-'1']).ToArray();
        }

        void Put(uint who,uint key,long until,float radius,long now)
        {
            if (who is 0 or 0xE0000000 || until<=now) return;
            // 同一时间先处理分散，避免被后到的分摊事件覆盖。
            if (radius==0 && marks.TryGetValue(who,out var old) && old.Until>now && old.Spread>0) return;
            marks[who]=new(key,until,radius);
            lastEvent=now;
        }
        void Heaven()
        {
            if (lockon!=0 && heaven!=0 && Math.Abs(heavenTime-lockonTime)<1800)
                Put(lockon,heaven,heavenTime+7650,heaven is 47562 or 47563 ? 5 : 0,Math.Max(heavenTime,lockonTime));
        }
        internal void Cast(uint id,uint target,long now,Vector2? source=null)
        {
            BaitCast(id,now);
            switch (id)
            {
                case 45811: case 45816:
                    if (id==45816 && now<march) marchPause=now+5350;
                    Put(target,id,now+(id==45811 ? 6480 : 5480),15,now); break;
                case 47089: Put(target,id,now+6480,0,now); break;
                case >=47562 and <=47565:
                    heaven=id; heavenTime=now; Heaven(); break;
                case 45836: case 45518: case 46646:
                    Tank(id,target,now,source);
                    Pause(now+5480); break;
                case 45834: settle=Math.Max(settle,now+11200); break;
                case 47090: marchPlan=null; arrows.Clear(); seaStart=now; march=now+25100; marchPause=0; break;
                case 46652:
                    if (now-swordStart>1000) swords.Clear();
                    swordStart=now; Pause(now+8200); break;
                case 48652: Pause(now+7450); break;
                case 45461: case 45462:
                    fireStart=now; Pause(now+34200); break;
                case 45426: case 45427: case 47025: case 47026: Pause(now+10500); break;
                case 45821: settle=Math.Max(settle,now+5200); break;
                case 45809: settle=Math.Max(settle,now+11000); break;
                case 45520: settle=Math.Max(settle,now+6200); break;
                case 46677: settle=Math.Max(settle,now+4150); break;
            }
        }
        void Pause(long until) => blocked=Math.Max(blocked,until);
        internal void Resolve(uint id,long now)
        {
            if (id==tankAction && now>=tankStage+3500 && now<tankUntil)
                tankUntil=now+200;
            if (id==45528) bait=Bait.None;
            if (id==46653) { swords.Clear(); swordStart=0; }
            if (id==46656) { blades.Clear(); bends.Clear(); bladeStart=0; }
            if (id==45473 && fireLink<now-250) fireHolder=0;
            uint key=id switch
            {
                46658 => 47562, 46659 => 47563, 46660 => 47564, 46661 => 47565,
                45528 => 318, 46678 => 499, 45521 => 4615, 45522 => 4616,
                45811 or 45816 or 47089 => id, _ => 0
            };
            if (key==0) return;
            foreach (var who in marks.Keys.ToArray())
            {
                var m=marks[who];
                if (m.Key==key && Math.Abs(m.Until-now)<1200) marks[who]=m with { Until=now+180 };
            }
            settle=Math.Max(settle,now+450);
        }
        internal void Icon(uint id,uint who,long now)
        {
            switch (id)
            {
                case 471 when Arena==Board.Sea: Tank(45836,who,now); break;
                case 342 when Arena==Board.Fire: Tank(45518,who,now); break;
                case 218 when Arena==Board.Sword: Tank(46646,who,now); break;
                case 97: case 653:
                    gathering[who]=(id,now+5400); lastEvent=now; break;
                case 648: lockon=who; lockonTime=now; Heaven(); break;
                case 499: Put(who,id,now+5480,8,now); break;
                case 318 when Arena==Board.Fire: Put(who,id,now+6600,0,now); break;
                case 658 when Arena==Board.Sea: Put(who,id,now+6480,15,now); break;
                case 23 when Arena==Board.Sea: Put(who,id,now+5480,15,now); break;
            }
        }
        internal void Status(uint id,uint who,bool add,long now,int duration=0)
        {
            if (id==3619)
            {
                if (add) dark[who]=now+(duration is >0 and <30000 ? duration : 7000);
                else dark.Remove(who);
            }
            if (id is >=2161 and <=2164 && add)
            {
                long due=duration is >1000 and <30000 ? now+duration :
                    seaStart!=0 && now-seaStart<21000 ? seaStart+21250 : now+16000;
                arrows[who]=(id,due);
            }
            if ((id==1257 && add) || (!add && arrows.TryGetValue(who,out var oldArrow) && oldArrow.Id==id))
                arrows.Remove(who);
            if (id is >=4773 and <=4787)
            {
                if (add) masks[who]=((int)id-4772,now+60000);
                else if (masks.GetValueOrDefault(who).Value==id-4772) masks.Remove(who);
                return;
            }
            if (id is 4615 or 4616)
            {
                if (add) Put(who,id,now+(duration is >0 and <30000 ? duration : 19200)+170,id==4615 ? 15 : 0,now);
                else if (marks.TryGetValue(who,out var m) && m.Key==id) marks[who]=m with { Until=now+240 };
            }
            if (id is 769 or 4724 && !add && chains.TryGetValue(who,out var link) &&
                (id==769 ? link.Kind==9 : link.Kind is 376 or 377)) Remove(who,link.Kind,now);
            if (id is 1257 or >=2161 and <=2164)
            {
                if (add && id==1257) forced[who]=now+3600;
                else if (add) march=now+22000;
                else if (id==1257) forced.Remove(who);
            }
        }
        internal void Tether(uint id,uint a,uint b,long now)
        {
            if (id==84 && Arena==Board.Fire) { fireHolder=b; fireLink=now; return; }
            if (id is >=357 and <=360 && Arena==Board.Sword)
            {
                if (now-swordStart>9000) { swords.Clear(); swordStart=now; }
                swords[a]=id; return;
            }
            if (id==371 && Arena==Board.Sword) { bends[a]=b; return; }
            if (id is not (9 or 163 or 376 or 377) || a==b || a is 0 or 0xE0000000 || b is 0 or 0xE0000000) return;
            long end=now+(id is 376 or 377 ? 30000 : 10000);
            if (chains.TryGetValue(a,out var prior) && prior.Other==b && prior.Kind==id && prior.Until>now) return;
            gathering.Remove(a); gathering.Remove(b);
            brokenAt.Remove(a); brokenAt.Remove(b);
            chains[a]=new(b,id,now,end); chains[b]=new(a,id,now,end);
            lastEvent=now;
        }
        internal void Remove(uint who,uint kind,long now)
        {
            if (swords.TryGetValue(who,out uint line) && (kind==0 || kind==line)) swords.Remove(who);
            if (kind==371) bends.Remove(who);
            if (!chains.TryGetValue(who,out var link) || kind!=0 && link.Kind!=kind) return;
            if (link.Kind is 9 or 163 && now<link.Until)
                brokenAt[who]=brokenAt[link.Other]=now;
            chains.Remove(who);
            if (chains.GetValueOrDefault(link.Other).Other==who) chains.Remove(link.Other);
            settle=Math.Max(settle,now+600);
        }

        static bool Safe(Vector2 p,Vector2 center,List<Area> danger,float pad)
        {
            var delta=Vector2.Abs(p-center);
            if (!(delta.X<=19 && delta.Y<=19)) return false;
            foreach (var h in danger) if (!(h.Clearance(p)>=pad)) return false;
            return true;
        }
        static List<Vector2> Grid(Vector2 center,List<Area> danger,float pad,float step=1)
        {
            var points=new List<Vector2>(1521);
            for (float z=-19;z<=19;z+=step)
            for (float x=19;x>=-19;x-=step)
            {
                var p=center+new Vector2(x,z);
                if (Safe(p,center,danger,pad)) points.Add(p);
            }
            return points;
        }
        static float Score(Vector2 p,Vector2 anchor,List<Area> danger,Vector2 center)
        {
            var delta=Vector2.Abs(p-center);
            float clearance=20-Math.Max(delta.X,delta.Y);
            foreach (var h in danger) clearance=Math.Min(clearance,h.Clearance(p));
            // 方向相近时尽量取空地内部，给判定边缘与场地边界留出更多余量。
            return Vector2.Distance(p,anchor)+1.6f*Math.Max(0,3.6f-clearance);
        }
        static Vector2 Nearest(List<Vector2> points,Vector2 anchor,List<Area> danger,Vector2 center)
        {
            float best=float.MaxValue;
            Vector2 pick=default;
            foreach (var p in points)
            {
                float cost=Score(p,anchor,danger,center);
                if (cost<best) { pick=p; best=cost; }
            }
            return pick;
        }

        // 按北起顺时针选择分散位置。无分散的队员合并为一组，必须同样避开所有分散圈。
        // 仅从已通过本轮边界检查的候选中选点。能打到时优先余量充足、靠近原方向的点。
        static Vector2 CombatPoint(List<Vector2> points,Vector2 boss,float radius,Vector2 anchor,
            List<Area> danger,Vector2 center)
        {
            float best=float.MaxValue, closest=float.MaxValue;
            Vector2 result=default;
            foreach (var p in points)
            {
                float gap=MathF.Max(0,Vector2.Distance(p,boss)-radius-3);
                if (gap>closest) continue;
                var cost=Score(p,anchor,danger,center);
                if (gap<closest || cost<best) { result=p; best=cost; closest=gap; }
            }
            return result;
        }

        // 先完成全队同一套分散分配，再在原方向内拉近近战。每次都检查与所有其他分配点的距离。
        static void TightenSpread(Vector2[] points,float[] gaps,bool[] melee,List<Vector2> grid,
            Vector2 center,Vector2 boss,float radius,List<Area> danger)
        {
            for (int i=0;i<points.Length;i++)
            {
                if (!melee[i] || Vector2.Distance(points[i],boss)<=radius+3) continue;
                var axis=points[i]-center;
                var choices=new List<Vector2>{points[i]};
                foreach (var p in grid)
                {
                    var d=p-center;
                    if (d.LengthSquared()<1 || Vector2.Dot(axis,d)<0.924f*axis.Length()*d.Length()) continue;
                    int j=0;
                    for (;j<points.Length;j++)
                    {
                        if (j==i) continue;
                        float min=MathF.Max(gaps[j],gaps[i])+1;
                        if (Vector2.DistanceSquared(p,points[j])<min*min) break;
                    }
                    if (j==points.Length) choices.Add(p);
                }
                points[i]=CombatPoint(choices,boss,radius,points[i],danger,center);
            }
        }

        static Vector2[] Allocate(List<Vector2> grid, Vector2 center, float[] radii, bool corners,List<Area> danger)
        {
            int n=radii.Length;
            var chosen=new Vector2[n];
            var choices=new List<Vector2>[n];
            for (int i=0;i<n;i++)
            {
                float angle=(corners ? MathF.PI/4 : MathF.PI/8) + MathF.Tau*i/n;
                var aim=center+new Vector2(MathF.Sin(angle),-MathF.Cos(angle))*(corners ? 25 : 18);
                // 只合并近邻候选，保留场地另一侧的孤立小块。
                var selected=new List<Vector2>();
                foreach (var p in grid.OrderBy(p=>Score(p,aim,danger,center)))
                {
                    bool duplicate=false;
                    foreach (var q in selected) if (Vector2.DistanceSquared(p,q)<5) { duplicate=true; break; }
                    if (!duplicate) selected.Add(p);
                }
                choices[i]=selected;
            }
            int budget=60000;
            bool Fill(int i)
            {
                if (i==n) return true;
                foreach (var p in choices[i])
                {
                    if (--budget<0) return false;
                    bool ok=true;
                    for (int k=0;k<i;k++)
                    {
                        float gap=Math.Max(radii[k],radii[i])+1;
                        if (Vector2.DistanceSquared(chosen[k],p)<gap*gap) { ok=false; break; }
                    }
                    if (!ok) continue;
                    chosen[i]=p;
                    if (Fill(i+1)) return true;
                }
                return false;
            }
            return Fill(0) ? chosen : null;
        }

        int MaskOf(uint id,long now) => masks.TryGetValue(id,out var m) && m.Until>now ? m.Value : 0;
        internal static bool EntryRange(Vector2 pos,float height,Vector3 center) =>
            center!=default && MathF.Abs(height-center.Y)<=2 && Board.Near(pos,center,42);

        // ClassJob 表的行号。无法识别职业时仅暂停空闲回位，避免把远程角色拉到脚下。
        internal static float Reach(uint job) => job switch
        {
            1 or 3 or 19 or 21 or 32 or 37 => 3,                 // 防护
            2 or 4 or 20 or 22 or 29 or 30 or 34 or 39 or 41 => 3, // 近战
            5 or 23 or 31 or 38 => 25,                          // 远敏
            6 or 24 or 28 or 33 or 40 => 25,                    // 治疗
            7 or 25 or 26 or 27 or 35 or 36 or 42 => 25,        // 法系
            _ => float.PositiveInfinity
        };

        // 未画绿区只表示组合尚未确认。先尝试兼顾原分工，无法兼顾时单独躲避已知伤害。
        internal Goal? Plan(Board board,long now,uint me,Unit[] team,Vector2 boss,bool follow,float margin,
            bool ignoreKnockback=true,uint job=0,float bossRadius=0,bool partyReady=true,bool opening=false,bool ignoreMarch=false)
        {
            bool skipMarch=ignoreMarch && Arena==Board.Sea;
            bool marching=!skipMarch && now<march;
            if (skipMarch) marchPlan=null;
            if (Arena==default || board.Center!=default && Arena!=board.Center || team.Length is <1 or >4 ||
                !skipMarch && forced.GetValueOrDefault(me)>now) return null;
            int mine=Array.FindIndex(team,u=>u.Id==me);
            if (mine<0 || !Board.Near(team[mine].P,Arena,opening ? 42 : 23)) return null;
            var center=Board.XZ(Arena);
            var self=team[mine].P;
            float pad=Math.Max(0.65f,margin+0.35f);
            int mask=MaskOf(me,now);
            var frame=board.Frame(now,mask,ignoreKnockback);
            // 仅有钢铁且默认额外余量会让近战超距时，在用户边界外保留至少 0.1 米。
            if (frame.Danger.Count==1 && frame.Ids.Any(id=>id is 46662 or 46664) &&
                float.IsFinite(bossRadius) && bossRadius>0)
            {
                float available=bossRadius+3-frame.Danger[0].HalfWidth-0.1f;
                if (available>=margin+0.1f) pad=Math.Min(pad,available);
            }
            // 进战时独立判断，不等第一条技能和完整队伍。场外即使仍在远程射程也要先进场。
            if (opening && !marching && Board.Near(boss,Arena,25) && now>=blocked && now>=settle &&
                !marks.Values.Any(v=>v.Until>now) && !chains.Values.Any(v=>v.Until>now) &&
                !gathering.Values.Any(v=>v.Until>now) && frame.Next==0)
            {
                bool outside=!Board.Near(self,Arena,19.5f);
                if (outside || float.IsFinite(bossRadius) && bossRadius>0 &&
                    Vector2.Distance(self,boss)-bossRadius>Reach(job))
                {
                    var inside=Vector2.Clamp(boss,center-new Vector2(16),center+new Vector2(16));
                    return new Goal(inside,"进战入场",0);
                }
            }
            bool separate=marks.Values.Any(m=>m.Until>now && m.Spread>0) ||
                chains.Values.Any(link=>link.Until>now);
            if (Arena==Board.Sword && now>=blocked && now>=tankUntil && board.Waves.Any(w=>w.Id is 46673 or 47762))
            {
                if (board.Waves.Any(w=>w.Id==47762))
                {
                    bladeCombo=true;
                    settle=Math.Max(settle,now+1700);
                }
                if (!separate && SwordGrid(board,now,me,team,pad) is { } sword)
                    return sword with { Urgent=frame.Danger.Any(h=>h.Clearance(self)<margin) &&
                        Safe(sword.P,center,frame.Danger,pad) };
            }
            float radius=float.IsFinite(bossRadius) && bossRadius>0 && Board.Near(boss,Arena,25) ? bossRadius : 0;
            bool melee=Reach(job)==3 && radius>0;
            Goal? special=null;
            if (partyReady && Board.Near(boss,Arena,25))
            {
                if (now<tankUntil) special=TankPlan(now,me,team,boss,frame.Danger,pad,radius);
                if (special==null && Arena==Board.Sea && !skipMarch) special=March(board,team,me,now,pad);
                if (special==null && Arena==Board.Fire) special=WheelPlan(board,now,me,team,boss,frame.Danger,pad,melee ? radius : 0);
                if (special==null && Arena==Board.Sword) special=Swap(now,me,team,boss,frame.Danger,pad) ??
                    BladePlan(now,me,frame.Danger,pad);
            }
            // 落圈集合锚点只依赖场地和已知危险。队友暂时缺失时也可独立选到同一站。
            if (!separate && (partyReady || !marks.Values.Any(m=>m.Until>now)))
                special??=BaitPlan(board,now,me,team,frame.Danger,pad,boss,radius);
            if (special is { } assignment)
            {
                if (frame.Danger.Any(h=>h.Clearance(self)<margin) &&
                    Safe(assignment.P,center,frame.Danger,pad)) return assignment with { Urgent=true };
                return assignment;
            }
            // 两组刀读条间隔约一秒，上一组刚放下的圈还要数秒才爆炸，等下一组刀向再动。
            bool waitForBlades=bladeCombo && bait==Bait.Sword && now<baitUntil && now<settle &&
                !separate && frame.Ids.All(id=>id==46747);
            Goal? regular=!waitForBlades && (skipMarch || now>=marchPause) && partyReady && now>=blocked && now-lastEvent>=130 && Board.Near(boss,Arena,25) &&
                team.All(u=>Board.Near(u.P,Arena,22))
                ? Assigned(board,now,me,team,boss,follow,pad,ignoreKnockback,job,bossRadius,mine,marching,frame)
                : null;
            if (frame.Next==0) return regular;
            bool stackTarget=marks.TryGetValue(me,out var marker) && marker.Until>now && marker.Spread==0;

            // 只比较已生效的地板和最早一批判定。后一轮的反向圆环不能覆盖本轮的解。
            bool Applies(Board.Wave w) => (!ignoreKnockback || w.Id!=45820) && (w.Bit==0 || (w.Bit & mask)!=0);
            long first=long.MaxValue;
            foreach (var w in board.Waves)
                if (w.Release>now && Applies(w)) first=Math.Min(first,w.Due);
            var urgent=new List<Area>();
            foreach (var w in board.Waves)
                if (Applies(w) && (w.Release<=now || w.Due<=now+(stackTarget ? 4500 : 2300) && w.Due-first<=180))
                    urgent.Add(w.Shape);
            if (!urgent.Any(h=>h.Clearance(self)<margin)) return regular;
            if (regular is { } valid && Safe(valid.P,center,urgent,pad) && Safe(valid.P,center,frame.Danger,pad))
                return valid with { Urgent=true };

            // 紧急时允许缩小普通落点的额外余量，但不越过用户设置的危险边界。
            Vector2? Escape(List<Area> hazards)
            {
                var points=Grid(center,hazards,pad);
                if (points.Count==0)
                    points=Grid(center,hazards,Math.Max(margin,0.1f),0.25f);
                if (points.Count==0) return null;
                float best=float.PositiveInfinity;
                Vector2 dest=default;
                foreach (var p in points)
                {
                    float score=Score(p,self,hazards,center);
                    foreach (var u in team)
                    {
                        if (u.Id==me) continue;
                        float separation=0;
                        if (marks.TryGetValue(u.Id,out var them) && them.Until>now) separation=them.Spread;
                        if (marks.TryGetValue(me,out var my) && my.Until>now) separation=Math.Max(separation,my.Spread);
                        if (chains.TryGetValue(me,out var link) && link.Other==u.Id && link.Until>now)
                            separation=Math.Max(separation,link.Gap(now));
                        if (separation>0) score+=5*Math.Max(0,separation+0.5f-Vector2.Distance(u.P,p));
                    }
                    if (score<best) { best=score; dest=p; }
                }
                return dest;
            }
            var combined=frame.Danger;
            if (urgent.Any(h=>!combined.Contains(h))) combined=combined.Union(urgent).ToList();
            var safe=Escape(combined);
            if (safe==null && combined.Any(h=>!urgent.Contains(h))) safe=Escape(urgent);
            return safe.HasValue ? new Goal(safe.Value,"紧急避险",frame.Next,true) : null;
        }

        Goal? Assigned(Board board,long now,uint me,Unit[] team,Vector2 boss,bool follow,float pad,
            bool ignoreKnockback,uint job,float bossRadius,int mine,bool marching,
            (List<Area> Danger,bool Green,long Next,uint[] Ids) frame)
        {
            var center=Board.XZ(Arena);
            var self=team[mine].P;
            bool wave=frame.Next!=0;
            bool staging=gathering.TryGetValue(me,out var pre) && pre.Until>now;
            bool linked=chains.TryGetValue(me,out var pair) && pair.Until>now;
            bool immediate=board.Waves.Any(w=>(!ignoreKnockback || w.Id!=45820) && w.Release>now && w.Due<=now+2300);
            long stage=wave ? frame.Next : 0;
            Goal? Pick(Vector2 p,string why,long key=0) => Safe(p,center,frame.Danger,pad)
                ? new Goal(p,why,key==0 ? stage : key) : null;
            // 本轮已进入结算窗口时不做常规换位，离开已知危险仍交给外层检查。
            if (wave && frame.Next-now<190) return null;
            if (staging && !linked)
            {
                // 刀线可在连线出现前先开始读条。此时只避开已生效的边缘火地板。
                if (immediate) return null;
                var floor=board.Waves.Where(w=>w.Due<=now && w.End>now).Select(w=>w.Shape).ToList();
                if (!Safe(center,center,floor,pad)) return null;
                return new Goal(center,"连线前集合",pre.Until);
            }
            // 飞毯十字还在等待方向时只允许已成线的人提前拉断。
            bool earlyBreak=linked && pair.Kind==9 && !immediate && !frame.Green;
            if (wave && !frame.Green && !earlyBreak) return null;
            if (earlyBreak) frame.Danger=board.Waves.Where(w=>w.Due<=now && w.End>now).Select(w=>w.Shape).ToList();
            if (linked)
            {
                int other=Array.FindIndex(team,u=>u.Id==pair.Other);
                if (other<0 || now-pair.Since<180) return null;
                bool water=pair.Kind is 376 or 377;
                float need=pair.Gap(now);
                if (water && pair.Kind==377 && Safe(self,center,frame.Danger,pad) &&
                    Safe(team[other].P,center,frame.Danger,pad) && Vector2.Distance(self,team[other].P)>=need) return Pick(self,"保持拉线距离",pair.Since);
                var their=board.Frame(now,MaskOf(pair.Other,now),ignoreKnockback);
                if (wave && !their.Green && !earlyBreak) return null;
                var mineGrid=Grid(center,frame.Danger,pad);
                var otherGrid=Grid(center,earlyBreak ? frame.Danger : their.Danger,pad);
                if (mineGrid.Count==0 || otherGrid.Count==0) return null;
                bool high=mine<other;
                var first=high ? mineGrid : otherGrid;
                var second=high ? otherGrid : mineGrid;
                // 两端用同一对优先级与方向，个人方向状态分别过滤。
                var axis=new Vector2(16,-18);
                var firstOfPair=team[Math.Min(mine,other)].Id;
                if (team.Take(Math.Min(mine,other)).Any(u=>chains.TryGetValue(u.Id,out var prev) &&
                    prev.Until>now && prev.Other!=firstOfPair)) axis=new(-16,-18);
                // 水流链只需保持距离。两组分别在场中两条对角线上站位，留出格点取整余量。
                if (water) axis=new Vector2(MathF.Sign(axis.X),-1)*MathF.Ceiling(need/MathF.Sqrt(8));
                var otherDanger=earlyBreak ? frame.Danger : their.Danger;
                Vector2 a=Nearest(first,center+axis,high ? frame.Danger : otherDanger,center);
                Vector2 b=Nearest(second,center-axis,high ? otherDanger : frame.Danger,center);
                if (Vector2.DistanceSquared(a,b)<need*need)
                {
                    float best=float.MaxValue;
                    foreach (var p in first)
                    {
                        float ca=Vector2.DistanceSquared(p,center+axis);
                        if (ca>=best) continue;
                        foreach (var q in second)
                        {
                            if (Vector2.DistanceSquared(p,q)<need*need) continue;
                            float cost=ca+Vector2.DistanceSquared(q,center-axis);
                            if (cost<best) { best=cost; a=p; b=q; }
                        }
                    }
                    if (best==float.MaxValue) return null;
                }
                var goal=high ? a : b;
                // 队友仍在原地时，尝试从其实际位置拉开，避免反复换边。
                if (now-pair.Since>1050 && Vector2.Distance(self,goal)<1 && Vector2.Distance(goal,team[other].P)<need &&
                    Vector2.Distance(self,team[other].P)<need)
                {
                    var far=mineGrid.Where(p=>Vector2.DistanceSquared(p,team[other].P)>=need*need &&
                        Vector2.DistanceSquared(p,high ? b : a)>=need*need).ToList();
                    if (far.Count>0) goal=Nearest(far,goal,frame.Danger,center);
                }
                return Pick(goal,water ? "水线保持距离" : "拉断连线",stage==0 ? pair.Since : stage);
            }
            if (gathering.Values.Any(v=>v.Until>now)) return null;
            // 钢铁的圆心是本轮施法点，不一定是场心。先沿外缘选点，再回退到全场安全格。
            var steel=frame.Ids.Any(id=>id is 46662 or 46664)
                ? board.Waves.FirstOrDefault(w=>w.Id is 46662 or 46664 && frame.Danger.Contains(w.Shape))
                : default;
            var ring=new List<Vector2>();
            if (steel.Id!=0)
            {
                for (int i=0;i<96;i++)
                {
                    var p=steel.Shape.P+UnitDir(i*MathF.Tau/96)*(steel.Shape.HalfWidth+pad+0.02f);
                    if (Safe(p,center,frame.Danger,pad)) ring.Add(p);
                }
            }
            bool safeHere=Safe(self,center,frame.Danger,pad);
            bool knownBoss=float.IsFinite(bossRadius) && bossRadius>0;
            bool melee=knownBoss && Reach(job)==3;
            bool outOfReach=knownBoss && Vector2.Distance(self,boss)>bossRadius+Reach(job);
            Vector2 ClosePoint(List<Vector2> candidates)
            {
                // 优先进入近战范围，再选离原位置最近的一侧，减少无意义的换边。
                float limit=knownBoss ? bossRadius+2.95f : 0;
                return candidates.MinBy(p=>100*MathF.Max(0,Vector2.Distance(p,boss)-limit)+Vector2.Distance(p,self));
            }
            var marked=team.Where(u=>marks.TryGetValue(u.Id,out var m) && m.Until>now).ToArray();
            if (marks.Any(kv=>kv.Value.Until>now && !team.Any(u=>u.Id==kv.Key))) return null;
            if (heaven!=0 && now-heavenTime<7500 && Math.Abs(heavenTime-lockonTime)>=1800) return null;
            if (marked.Length>0)
            {
                var spread=marked.Where(u=>marks[u.Id].Spread>0).ToArray();
                var stack=marked.Where(u=>marks[u.Id].Spread==0).ToArray();
                int role=Array.FindIndex(spread,u=>u.Id==me);
                if (stack.Length>1) return null;
                long key=stage==0 ? marked.Max(u=>marks[u.Id].Until) : stage;
                if (marked.Any(u=>marks[u.Id].Key is 4615 or 4616) && !frame.Ids.Contains(47397u)) return null;
                if (marked.Any(u=>marks[u.Id].Key is 45811 or 658) && !frame.Ids.Contains(45810u)) return null;
                if (marked.Any(u=>marks[u.Id].Key is >=47562 and <=47565) &&
                    !frame.Ids.Any(id=>id is 46662 or 46663)) return null;
                if (!stack.Any(u=>u.Id==me) && marked.Any(u=>marks[u.Id].Key==318 && marks[u.Id].Until-now>2300)) return null;
                if (role<0 && stack.Length==1 && stack[0].Id!=me)
                {
                    Vector2 dest=stack[0].P;
                    if (spread.Any(u=>Vector2.Distance(dest,u.P)<marks[u.Id].Spread+0.7f)) return null;
                    return Pick(dest,"跟随分摊",key);
                }
                if (spread.Length>0)
                {
                    var radii=spread.Select(u=>marks[u.Id].Spread).ToList();
                    if (team.Length>spread.Length) radii.Add(0);
                    bool corners=spread.Any(u=>marks[u.Id].Key==499);
                    var gaps=radii.ToArray();
                    var points=ring.Count>0 && !corners ? Allocate(ring,steel.Shape.P,gaps,false,frame.Danger) : null;
                    if (points==null)
                    {
                        var available=Grid(center,frame.Danger,pad);
                        points=Allocate(available,center,gaps,corners,frame.Danger);
                        if (points!=null && !corners && knownBoss)
                        {
                            var roles=spread.Select(u=>Reach(u.Job)==3).ToList();
                            if (points.Length>spread.Length) roles.Add(team.Any(u=>!spread.Contains(u) && Reach(u.Job)==3));
                            TightenSpread(points,gaps,roles.ToArray(),available,center,boss,bossRadius,frame.Danger);
                        }
                    }
                    if (points==null) return null;
                    if (role>=0) return Pick(points[role],"顺时针分散",key);
                    return Pick(points[^1],stack.Length==1 ? "分摊落位" : "避让分散",key);
                }
                // 分摊目标即使是远程，也为同组近战保留输出距离。
                if (ring.Count>0 && (!safeHere || Vector2.Distance(self,boss)>(knownBoss ? bossRadius+3 : 9)))
                    return Pick(ClosePoint(ring),"钢铁分摊落位",key);
                bool stackClose=knownBoss && (melee || team.Any(u=>Reach(u.Job)==3));
                if (safeHere && (!stackClose || Vector2.Distance(self,boss)<=bossRadius+3))
                    return Pick(self,"分摊原地",key);
                var options=Grid(center,frame.Danger,pad);
                if (options.Count==0) return null;
                if (safeHere) options.Add(self);
                var regroup=stackClose ? CombatPoint(options,boss,bossRadius,self,frame.Danger,center)
                    : Nearest(options,boss,frame.Danger,center);
                return Pick(regroup,"分摊落位",key);
            }
            if (ring.Count>0 && (!safeHere || outOfReach && Reach(job)==3))
                return Pick(ClosePoint(ring),"钢铁贴边",stage);
            // 只在本人的火链或剑士连线确实解除后回位。其他组仍在拉线时不必等待。
            if (brokenAt.TryGetValue(me,out var cleared) && now-cleared is >=180 and <5000 &&
                outOfReach && now>=tankUntil && !marching && (bait==Bait.None || now>=baitUntil))
            {
                var candidates=Grid(center,frame.Danger,pad);
                if (candidates.Count>0)
                {
                    var close=ClosePoint(candidates);
                    if (Vector2.Distance(close,boss)+0.45f<Vector2.Distance(self,boss))
                        return new Goal(close,"断线后回位",cleared,Rejoin:true);
                }
            }
            if (wave)
            {
                bool knockback=frame.Ids.Contains(45820u);
                bool free=now>=settle && !marching && now>=tankUntil &&
                    (bait==Bait.None || now>=baitUntil) && !knockback &&
                    !frame.Ids.Any(Board.Personal) && !chains.Values.Any(x=>x.Until>now);
                if (safeHere && !(free && melee && outOfReach)) return Pick(self,"本轮已安全");
                var grid=Grid(center,frame.Danger,pad);
                if (grid.Count==0) return safeHere ? Pick(self,"本轮已安全") : null;
                if (melee && free)
                {
                    var close=CombatPoint(grid,boss,bossRadius,self,frame.Danger,center);
                    if (!safeHere) return Pick(close,"本轮避险");
                    if (Vector2.Distance(close,boss)+0.45f<Vector2.Distance(self,boss) ||
                        Vector2.Distance(close,boss)<=bossRadius+3)
                        return new Goal(close,"安全区内回位",stage,Rejoin:true);
                    return Pick(self,"本轮已安全");
                }
                return Pick(Nearest(grid,boss,frame.Danger,center),knockback ? "击退起点" : "本轮避险");
            }
            if (marching || now<settle || bait!=Bait.None && now<baitUntil || chains.Values.Any(v=>v.Until>now) || now-heavenTime<7800) return null;
            // 地面判定在 Board 中已保留到实际结算后或保守超时。回位仍须通过稳定性和限频检查。
            long ended=Math.Max(board.LastEnd,Math.Max(lastEvent,Math.Max(blocked,settle)));
            bool recent=melee && outOfReach && !follow && ended>0 && now-ended is >=0 and <5000;
            if (now-lastEvent<(recent ? 180 : 600) || now-board.LastEnd<(recent ? 160 : 650)) return null;
            if (recent)
                return new Goal(Vector2.Clamp(boss,center-new Vector2(18),center+new Vector2(18)),
                    "判定后回位",ended,Rejoin:true);
            if (follow && mine==0) return null;
            var anchor=follow ? team[0].P : boss;
            if (follow)
            {
                if (Vector2.DistanceSquared(self,anchor)<9) return null;
            }
            else
            {
                if (!float.IsFinite(bossRadius) || bossRadius<=0) return null;
                float edge=Math.Max(0,Vector2.Distance(self,boss)-bossRadius);
                if (edge<=Reach(job)) return null;
            }
            var target=Vector2.Clamp(anchor,center-new Vector2(18),center+new Vector2(18));
            return Pick(target,follow ? "靠拢首位" : "靠拢首领");
        }
    }

    internal sealed class Board
    {
        internal static readonly Vector3 Sea = new(375,-29.5f,530), Fire = new(-760,-54,-805), Sword = new(170,-16,-815);
        internal static Vector2 XZ(Vector3 v) => new(v.X,v.Z);
        internal Vector3 Center;
        internal int Mask;
        internal long MaskUntil, LastEnd;
        internal readonly record struct Wave(uint Id, Area Shape, long Due, long End, int Bit = 0, bool Followup = false,long Confirmed=0)
        {
            // 尚未收到结算时保留上一波。剑士第一击之后还有一次分散或分摊伤害。
            internal long Release => Confirmed!=0 ? Confirmed+180 :
                Due+(Id is 46662 or 46663 ? 650 : 480);
            internal long Expire => End>Due ? End+130 : Release;
        }
        internal bool Resolve(uint action,long now)
        {
            // 只匹配距离本次事件最近的同技能波次，避免稍后的同 ID 连击被一并清掉。
            uint id=action switch
            {
                45825 => 45824,
                45464 or 45465 or 45466 => 45463,
                46658 or 46660 => 46662,
                46659 or 46661 => 46663,
                46662 or 46663 => 0, // 以稍后真正的分摊/分散结算放行
                _ => action
            };
            if (id==0 || id==46681) return false;
            long due=0, gap=long.MaxValue;
            foreach (var w in Waves)
            {
                long diff=Math.Abs(w.Due-now);
                if (w.Id==id && diff<gap && w.Due<=now+350 && now<=w.Due+850)
                    (due,gap)=(w.Due,diff);
            }
            if (gap==long.MaxValue) return false;
            bool changed=false;
            for (int i=0;i<Waves.Count;i++)
            {
                var w=Waves[i];
                if (w.Id!=id || Math.Abs(w.Due-due)>150 || now<=w.Confirmed ||
                    w.Confirmed!=0 && now-w.Confirmed>160) continue;
                Waves[i]=w with { Confirmed=now };
                changed=true;
            }
            return changed;
        }
        internal readonly List<Wave> Waves = new();
        readonly Dictionary<int,List<Vector2>> choir = new();
        readonly List<int> song = new();
        readonly List<uint> icons = new();
        long songStart, wheel, hydro, spearStart, flameEnd, treasureStart;
        bool right;
        internal void SetMask(int value,long now)
        {
            Enter(Sword); Mask=value; MaskUntil=now+60000;
        }
        internal void Reset()
        {
            Waves.Clear(); choir.Clear(); song.Clear(); icons.Clear();
            Mask = 0; LastEnd = MaskUntil = treasureStart = songStart = wheel = hydro = spearStart = flameEnd = 0;
            Center = default;
        }
        void Enter(Vector3 center)
        {
            if (center == Center) return;
            Reset();
            Center = center;
        }
        internal static bool Near(Vector2 p, Vector3 c, float limit = 21)
        {
            var v = Vector2.Abs(p-XZ(c));
            return v.X <= limit && v.Y <= limit;
        }
        void Add(uint id, Area h, long due, long keep = 0, int bit = 0, bool followup = false)
        {
            if (Waves.Any(w => w.Id == id && w.Shape == h && Math.Abs(w.Due-due) < 350)) return;
            Waves.Add(new(id,h,due,due+keep,bit,followup));
        }
        internal void Singer(int oid, Vector2 p)
        {
            if (oid is < 19093 or > 19096 || !Near(p,Sea)) return;
            Enter(Sea);
            if (!choir.TryGetValue(oid, out var group)) choir[oid] = group = new();
            if (!group.Contains(p)) group.Add(p);
        }
        static Vector2 Inward(Vector2 p)
        {
            var v = XZ(Sea)-p;
            return MathF.Abs(v.X)>MathF.Abs(v.Y) ? new(MathF.Sign(v.X),0) : new(0,MathF.Sign(v.Y));
        }
        internal bool Song(int vfx, long now)
        {
            if (songStart == 0 || now-songStart > 8000 || vfx is < 2741 or > 2744 || song.Contains(vfx)) return false;
            long due = songStart+12000+song.Count*3110;
            song.Add(vfx);
            if (!choir.TryGetValue(vfx-2741+19093,out var group) || group.Count is < 2 or > 3) return false;
            foreach (var p in group) Add((uint)(45805+vfx-2741), Area.Front(p,Inward(p),4,40),due);
            return true;
        }
        internal bool WheelReady => icons.Count==4;
        internal bool Wheel(uint icon, long now)
        {
            if (wheel == 0 || now > wheel || icons.Count >= 4 || icon is not (624 or 625 or 644 or 645)) return false;
            bool clockwise = icon is 624 or 644;
            if (icons.Count == 0) right = clockwise != right;
            else if (icons[^1] == icon) right = !right;
            long due = wheel+2150+icons.Count*4540;
            icons.Add(icon);
            Add(45463,Area.Front(XZ(Fire),right ? -Vector2.UnitY : Vector2.UnitY,30,30),due);
            return true;
        }
        internal bool Treasure(Vector2 pos, bool donut, long now)
        {
            if (!Near(pos,Sea)) return false;
            Enter(Sea);
            if (treasureStart==0 || now-treasureStart>10000) treasureStart=now;
            Add(donut ? 45814u : 45813u, donut ? Area.Circle(pos,20,4) : Area.Circle(pos,18),
                now+7160, followup: now-treasureStart>3000);
            return true;
        }
        internal bool Hydro(Vector2 pos, long now)
        {
            if (!Near(pos,Sea) || hydro == 0 || now > hydro) return false;
            Add(45810,Area.Circle(pos,12),hydro);
            return true;
        }

        // 若未收到首次水流读条，利用实际经过中心或相邻一格的水流补齐后续波次。
        internal bool Current(Vector2 p,float rot,long now)
        {
            if (!Near(p,Sea) || !float.IsFinite(rot)) return false;
            Enter(Sea);
            var d = new Vector2(MathF.Round(MathF.Sin(rot)), MathF.Round(MathF.Cos(rot)));
            if (d.LengthSquared()!=1) return false;
            var delta=p-XZ(Sea);
            int cell=(int)MathF.Round(Vector2.Dot(delta,d)/8);
            if (cell is < -2 or >= 2 || Vector2.Distance(delta,d*(cell*8))>0.6f) return false;
            Waves.RemoveAll(w=>w.Id==45824 && w.Shape.Forward==d && w.Due>now+400);
            for (int i=cell+1;i<=2;i++)
                Add(45824,Area.Box(XZ(Sea)+8*i*d,d,20,4),now+(i-cell)*2060);
            return true;
        }
        internal static bool Ground(uint id) => id is 45810 or 45835 or 45829 or 45832 or 46667 or 46747 or 46676;
        internal static bool Personal(uint id) => id is 46673 or 47762 or 46683;
        internal static int DirectionBit(Vector2 d) => MathF.Abs(d.X)>MathF.Abs(d.Y) ? (d.X<0 ? 1 : 2) : (d.Y<0 ? 4 : 8);
        internal static bool IsFireStrip(uint id) => id is 45426 or 45427 or 45428 or 45429
            or 47025 or 47026 or 46946 or 46947 or 45461 or 45462;

        // 普通与分身起手时面向场心。事件若给出人物朝向而非技能朝向，二者相差 90°。
        static Vector2 FireStripDirection(uint id,Vector2 src,Vector2 cast)
        {
            var inward=XZ(Fire)-src;
            static float Snap(float v) => MathF.Abs(v)<0.25f ? 0 : v;
            inward=new Vector2(Snap(inward.X),Snap(inward.Y));
            if (inward.LengthSquared()<1) return cast;
            var left=Vector2.Normalize(new Vector2(inward.Y,-inward.X));
            return id is 45427 or 45429 or 47026 or 46947 ? left : -left;
        }
        internal static int Duration(uint id) => id switch
        {
            45805 or 45806 or 45807 or 45808 or 45810 => 1000,
            45432 or 45433 or 46950 or 46951 or 45447 => 2000,
            45818 or 45835 or 46671 => 3000,
            47020 or 47021 => 3700,
            45829 or 45832 or 45526 or 46655 or 46667 or 46673 => 4000,
            45824 or 46669 or 46680 or 46681 => 5000,
            45820 or 45487 or 46676 or 47762 or 46683 => 6000,
            45499 or 46662 or 46663 => 7000,
            46747 => 7500,
            45827 or 47397 => 8000,
            46664 or 46665 => 9000,
            46946 or 46947 => 9600,
            45426 or 45427 or 47025 or 47026 => 10000,
            45428 or 45429 => 10500,
            45043 => 14000,
            45461 or 45462 => 17000,
            _ => 0
        };
        internal bool Cast(uint id, Vector2 src, Vector2 dest, float rot, long now, int duration = 0)
        {
            if (id == 45771) { Enter(Sea); choir.Clear(); song.Clear(); songStart = 0; return false; }
            if (id == 45773) { Enter(Sea); songStart = now; song.Clear(); return false; }
            if (id == 45809) { Enter(Sea); hydro = now+17500; return false; }
            if (id is 45837 or 45516 or 48136) { Reset(); return true; }
            int ms = Duration(id);
            if (ms == 0) return false;
            if (duration > 0 && Math.Abs(duration-ms) > 450 && duration <= 30000) ms = duration+300;
            long due = now+ms;
            var center = id is >= 45800 and <= 45839 ? Sea : id is >= 46600 and <= 46799 or 47762 ? Sword : Fire;
            if (!Near(src,center,32) || !float.IsFinite(rot)) return false;
            Enter(center);
            Vector2 d = new(MathF.Sin(rot),MathF.Cos(rot));
            if (MathF.Abs(d.X)<0.001f) d = new(0, MathF.Sign(d.Y));
            if (MathF.Abs(d.Y)<0.001f) d = new(MathF.Sign(d.X),0);
            var p = Ground(id) ? dest : src;
            if (!Near(p,center,32)) return false;
            switch (id)
            {
                case >= 45805 and <= 45808:
                    Waves.RemoveAll(w => w.Id == id && Vector2.Distance(w.Shape.P, src+Inward(src)*20)<0.5f);
                    Add(id,Area.Front(src,Inward(src),4,40),due); break;
                case 45810:
                    Waves.RemoveAll(w => w.Id==id && Vector2.Distance(w.Shape.P,p)<0.5f);
                    Add(id,Area.Circle(p,12),due); break;
                case 45835: Add(id,Area.Circle(p,5),due); break;
                case 45818:
                    if (spearStart == 0 || now-spearStart>3000) { Waves.RemoveAll(w=>w.Id==id); spearStart=now; }
                    p = XZ(Sea) + Vector2.Round((src-XZ(Sea))/8)*8;
                    Add(id, Area.Box(p,Vector2.UnitY,4,4),due,35500); break;
                case 45820:
                    d = Inward(src);
                    // 起点沿击退反方向扩展水坑，同时检查落点是否越界。
                    Add(id, Area.Front(XZ(Sea)-d*5,d,20,25),due);
                    foreach (var w in Waves.Where(w=>w.Id==45818 && w.End>now).ToArray())
                        Add(id,Area.Box(w.Shape.P-d*12.5f,d,4,16.5f),due);
                    break;
                case 45824:
                    for (int i=0; i<5; i++) Add(id,Area.Box(p+8*i*d,d,20,4),due+i*2060);
                    break;
                case 45827: Add(id,Area.Cone(p,d),due); break;
                case 45829: case 45832:
                    Add(id,id==45829 ? Area.Circle(p,10) : Area.Circle(p,40,10),due);
                    Add(id==45829 ? 45833u : 45830u,id==45829 ? Area.Circle(p,40,10) : Area.Circle(p,10),due+3100);
                    break;
                // 后续冲刺半场由独立读条处理。
                case 45426: case 45427: case 47025: case 47026:
                case 45428: case 45429: case 46946: case 46947:
                    Add(id,Area.Front(p,FireStripDirection(id,p,d),2,40),due); break;
                case 45461: case 45462:
                    wheel=due; icons.Clear(); right=id==45461;
                    Add(id, Area.Front(p,right ? Vector2.UnitX : -Vector2.UnitX,2,40),due); break;
                case 45432: case 45433: case 46950: case 46951: case 47020: case 47021:
                    if (!Near(dest,Fire) || Vector2.DistanceSquared(src,dest)<1) return false;
                    var move = Vector2.Normalize(dest-src);
                    var side = new Vector2(move.Y,-move.X) * (id is 45433 or 46951 or 47021 ? 1 : -1);
                    Add(id,Area.Front(src,side,65,65),due); break;
                case 45447: Add(id,Area.Circle(p,60,7.7f),due); break;
                case 45499: case 47397: case 45043: Add(id,Area.Cross(p,d,5),due); break;
                case 45487: Add(id,Area.Circle(p,8),due); break;
                case 45526:
                    if (flameEnd < now) flameEnd=due+16100;
                    Add(id,Area.Circle(p,10),due,Math.Max(0,flameEnd-due)); break;
                case 46655: Add(id,Area.Cone(p,d),due); break;
                case 46662: case 46664: Add(id,Area.Circle(p,8),due); break;
                case 46663: case 46665: Add(id,Area.Circle(p,60,8),due); break;
                case 46747: case 46667: Add(id,Area.Circle(p,8),due,id==46747 ? 16100 : 0); break;
                case 46669: case 46671: Add(id,Area.Cross(p,d,4),due); break;
                case 46676: Add(id,Area.Circle(p,10),due); break;
                case 46680: Add(id,Area.Front(p,d,40,80),due); break;
                case 46673: case 47762: case 46683:
                    Add(id,id==46673 ? Area.Cone(p,d) : Area.Front(p,d,id==47762 ? 10 : 5,40),due,0,DirectionBit(d)); break;
                case 46681:
                    d=Vector2.UnitX;
                    for (int i=0;i<4;i++)
                    {
                        var offset = new Vector2(d.Y,-d.X);
                        Add(id,Area.Front(XZ(Sword)+15*offset,d,5,20),due+1000,47000);
                        d = new(-d.Y,d.X);
                    }
                    break;
            }
            return true;
        }

        // 临近的一轮与仍在场的地面伤害合并。选中同一轮的短读条一起撤图。
        internal (List<Area> Danger, bool Green, long Next, uint[] Ids) Frame(long now,int? forMask=null,bool ignoreKnockback=false)
        {
            if (Waves.RemoveAll(w=>w.Expire <= now)>0) LastEnd=now;
            var danger = new List<Area>();
            var visible=ignoreKnockback ? Waves.Where(w=>w.Id!=45820).ToList() : Waves;
            if (visible.Count == 0) return (danger,false,0,[]);
            var active = visible.Where(w=>w.Release <= now).ToList();
            var future = visible.Where(w=>w.Release > now).OrderBy(w=>w.Due).ToList();
            var batch = new List<Wave>();
            long next = visible.Min(w=>w.Expire);
            if (future.Count>0)
            {
                long first = future[0].Due;
                foreach (var w in future)
                {
                    long gap = w.Due-first;
                    if (gap <= 500 || (gap <= 1450 && future[0].Id==47762 && w.Id==46747)) batch.Add(w);
                }
                next = Math.Min(next,batch.Min(w=>w.Release));
            }
            bool green = true;
            if (batch.Any(w=>w.Bit!=0) && MaskUntil>now) next=Math.Min(next,MaskUntil);
            var all = active.Concat(batch).ToList();
            foreach (var w in all)
            {
                if (w.Bit != 0)
                {
                    if ((forMask ?? Mask)==0 || (forMask==null && now>=MaskUntil)) { green = false; continue; }
                    if ((w.Bit & (forMask ?? Mask)) == 0) continue;
                }
                danger.Add(w.Shape);
            }
            int Count(uint id) => all.Count(w=>w.Id==id);
            foreach (uint id in all.Select(w=>w.Id).Distinct())
            {
                int count=Count(id);
                if (Personal(id) && (count<4 || all.Where(w=>w.Id==id).Aggregate(0,(m,w)=>m|w.Bit)!=15)) green=false;
                if (id is >=45805 and <=45808 && count<2 || id==45810 && count<7 ||
                    id is 45824 or 45827 && count<2 || id==45463 && icons.Count<4 ||
                    id==46747 && count<2 || id==46667 && count<2 ||
                    id==45813 && all.Any(w=>w.Id==45813 && !w.Followup) && Count(45814)<4 || id==45814 && (count<4 || Count(45813)==0) || id==45818 && count<5 ||
                    id==45820 && Count(45818)<5 || id==45487 && count<4 ||
                    id==46655 && count<2 || id==46676 && count<3 || id==46671 && count<2 ||
                    id==47397 && count<3 || id==45499 && count<2 || id==45043 && Count(46950)+Count(46951)<2 ||
                    id==45499 && Count(45432)+Count(45433)<1 || id is 45461 or 45462 ||
                    id is 46950 or 46951 && Count(46950)+Count(46951)<2 ||
                    id is 47020 or 47021 && Count(47020)+Count(47021)<2) green=false;
            }
            return (danger,green && danger.Count>0,next,all.Select(w=>w.Id).Distinct().ToArray());
        }
    }

    // 正值代表在危险区外。所有计算只用世界 X/Z，绘图时恢复场地高度。
    internal readonly record struct Area(Vector2 P, Vector2 Forward, float HalfWidth, float HalfLength, char Kind)
    {
        internal static Area Circle(Vector2 p, float radius, float inner = 0) => new(p, default, radius, inner, 'o');
        internal static Area Box(Vector2 p, Vector2 d, float w, float l) => new(p, d, w, l, 'b');
        internal static Area Front(Vector2 p, Vector2 d, float w, float length) => Box(p + d * (length / 2), d, w, length / 2);
        internal static Area Cross(Vector2 p, Vector2 d, float w) => new(p, d, w, 40, '+');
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
        const int N = 202;
        const float Step = 40f / (N - 2);
        internal static Vector3[] Rectangle(Area box,float y)
        {
            var along=box.Forward*box.HalfLength;
            var across=new Vector2(box.Forward.Y,-box.Forward.X)*box.HalfWidth;
            Vector3 Point(Vector2 v) => new(v.X,y,v.Y);
            return [Point(box.P-along-across),Point(box.P-along+across),
                Point(box.P+along+across),Point(box.P+along-across)];
        }
        internal static Vector3[] Border(Vector3 center) =>
            [center + new Vector3(-20,0,-20), center + new Vector3(20,0,-20),
             center + new Vector3(20,0,20), center + new Vector3(-20,0,20)];

        internal static List<Vector3[]> Trace(Vector3 center, List<Area> danger, float margin)
        {
            var origin = new Vector2(center.X, center.Z);
            var field = new float[N*N];
            Vector2 At(int x, int z) => origin + new Vector2((x - 0.5f)*Step - 20, (z - 0.5f)*Step - 20);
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
                    return origin + new Vector2(MathF.Sign(v.X-origin.X)*20, MathF.Sign(v.Y-origin.Y)*20);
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
