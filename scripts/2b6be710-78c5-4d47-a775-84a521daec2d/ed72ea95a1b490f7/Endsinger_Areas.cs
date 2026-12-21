using System;
using System.Linq;
using System.Reflection;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using KodakkuAssist.Data;
using KodakkuAssist.Module.Draw;
using KodakkuAssist.Module.Draw.Manager;
using KodakkuAssist.Module.GameEvent;
using KodakkuAssist.Script;

namespace FA.Endsinger
{
    internal sealed class MarkPlan
    {
        long start=-10000,blocked;
        uint first;
        uint[] order=[];
        public void Reset(){ start=-10000; blocked=0; first=0; order=[]; }
        public static uint[] Order(uint[] team,string priority)
        {
            if(team.Length==0 || team.Contains(0u) || team.Distinct().Count()!=team.Length ||
               priority==null || string.Concat(priority.OrderBy(c=>c))!="12345678")return [];
            return priority.Where(c=>c-'1'<team.Length).Select(c=>team[c-'1']).ToArray();
        }
        public Vector2? Observe(uint id,long now,int ms,uint target,uint[] team,string priority,uint me)
        {
            if(id==28716){
                order=Order(team,priority);start=now;first=0;return null;
            }
            if(id!=28717){blocked=Math.Max(blocked,now+ms+500);return null;}
            if(now<blocked || now-start is <300 or >2200 || ms<1500 || !order.Contains(me) ||
                !order.Contains(target) || !order.SequenceEqual(Order(team,priority)))
            { start=-10000;return null; }
            if(first==0 && order.Length>1){first=target;return null;}
            if(first==target)return null;
            start=-10000;
            if(first==0)return new Vector2(100,96);
            if(me!=target && me!=first)return null;
            uint other=me==target?first:target;
            return new Vector2(Array.IndexOf(order,me)<Array.IndexOf(order,other)?92:108,96);
        }
    }

    internal sealed class Arena
    {
        static readonly Vector2 Center=new(100,100);
        Vector2? red,front;
        long gatherUntil,redEnd,headEnd,quartetEnd,towers,chain,block,markEnd,sideEnd;
        Vector2? mark;
        readonly System.Collections.Generic.Dictionary<int,(Vector2 pos,bool ring)> corners=new();
        uint peer;
        uint[] lineup=[];
        bool released,combo,waitingForLink;
        int lane;
        public bool Busy(long now)=>now<redEnd||now<headEnd||now<quartetEnd||now<towers||now<markEnd||now<block;
        public bool Linked(long now)=>peer!=0 && now<chain && !released;
        public bool InTower(long now)=>now<towers && lane!=0;
        public bool HasTowers(long now)=>now<towers;
        public bool Cast(uint id,Vector2 x,float angle,long now,int ms,uint[] order)
        {
            if(ms<=0)return false;
            long until=now+ms+650;
            switch(id)
            {
                case 28666:case 28675:
                    if(!(Vector2.Distance(x,Center) is >17 and <22)){block=until;return true;}
                    red=x;redEnd=until;break;
                case 28668:case 28678:case 28689:
                    if(!float.IsFinite(angle)||!(Vector2.Distance(x,Center)<2)){block=until;return true;}
                    front=new(MathF.Sin(angle),MathF.Cos(angle));headEnd=until;
                    combo=id!=28668 || quartetEnd>now;break;
                case 28679:case 28683: // Wait for all four corner casts plus the center.
                    quartetEnd=now+18000;corners.Clear();break;
                case 28681:case 28682:case 28687:case 28688:
                    if(quartetEnd<=now)corners.Clear();
                    quartetEnd=until;combo=true;
                    if(Math.Abs(Math.Abs(x.X-100)-10)<1 && Math.Abs(Math.Abs(x.Y-100)-10)<1)
                        corners[(x.X>100?1:0)+(x.Y>100?2:0)]=(x,id is 28682 or 28688);
                    break;
                case 28713:
                    if(now<towers)return false;
                    towers=now+23000;lineup=order;lane=0;peer=0;released=waitingForLink=false;chain=0;break;
                case 28701:
                    if(now>=towers)return false;
                    chain=towers;waitingForLink=order.Length>1;gatherUntil=now+ms+450;break;
                case 28704:case 28705:case 28706:
                    if(now>=towers)return false;
                    lane=id==28706?1:-1;sideEnd=until;towers=until;break;
                default:return false;
            }
            return true;
        }
        public bool Link(uint from,uint to,uint me,long now)
        {
            if(now>=towers||released||from==to||!lineup.Contains(from)||!lineup.Contains(to)||
                (me!=from && me!=to))return false;
            peer=me==from?to:from;chain=towers;return true;
        }
        public bool Release(uint who,uint me,long now)
        {
            if(now>=towers || released || chain==0 || (who!=me && (who==0 || who!=peer)))return false;
            released=true;return true;
        }
        public void Buster(Vector2 p,long end){mark=p;markEnd=end;}
        public bool Resolve(uint id,long now)
        {
            switch(id){
                case 28666:case 28675:redEnd=Math.Min(redEnd,now+130);break;
                case 28668:case 28678:case 28689:headEnd=Math.Min(headEnd,now+130);break;
                case 28704:case 28705:case 28706:if(lane==0)return false;towers=Math.Min(towers,now+160);break;
                default:return false;
            }
            return true;
        }
        public Vector2? Goal(long now,Vector2 here,uint me,uint[] order)
        {

            if(now<block)return null;
            if(now<towers && now>=redEnd && now>=headEnd)
            {
                int rank=Array.IndexOf(lineup,me);
                if(rank<0 || !order.SequenceEqual(lineup))return null;
                if(Linked(now))
                {
                    // Stretch each pair on opposite sides. Never return on a timer alone.
                    int sign=rank<Array.IndexOf(lineup,peer)?-1:1;
                    return new Vector2(100+sign*18,100);
                }
                if(waitingForLink && !released)return now<gatherUntil && lane==0?Center:null;
                if(lane==0 || now>=sideEnd)return null;

                return new Vector2(100+(rank%2==0?-1:1)*(7+2*lane),87+9*(rank/2));
            }
            if(now<markEnd)return now<redEnd || now<headEnd || now<quartetEnd?null:mark;
            bool star=now<redEnd, head=now<headEnd, group=now<quartetEnd;
            if(group || head && combo)
            {
                if(star||!head||!group||corners.Count!=4||corners.Values.Count(c=>c.ring)!=2)return null;
                var safe=corners.Values.Where(c=>c.ring && Vector2.Dot(c.pos-Center,front!.Value)<-3 &&
                    corners.Values.All(z=>z.ring||Vector2.Distance(z.pos,c.pos)>16)).ToArray();
                return safe.Length==1?safe[0].pos:null;
            }
            if(!star&&!head)return null;
            bool Safe(Vector2 p)=>Vector2.Distance(p,Center)<18.5f &&
                (!star||Vector2.Distance(p,red!.Value)>=31.5f) &&
                (!head||Vector2.Dot(p-Center,front!.Value)<=-3);
            if(Safe(here))return here;
            Vector2? best=null;float score=float.MaxValue;
            for(int i=-18;i<=18;i++)for(int j=-18;j<=18;j++){
                var p=Center+new Vector2(i,j);
                if(!Safe(p))continue;
                float cost=Vector2.Distance(p,new(100,80))+0.22f*Vector2.Distance(p,here)
                    +0.15f*Vector2.Distance(p,Center);
                if(cost<score){score=cost;best=p;}
            }
            return best;
        }
    }

    [ScriptType(name:"终极之战 · 天体、锁链与队序分工",territorys:[998],guid:"2b6be710-78c5-4d47-a775-84a521daec2d",version:"0.2.0.0",author:"FA",
        note:"默认开启自动 TP，需 BPFA 战斗静默和防击退。全队统一优先级。红色天体、半场、锁链、星座塔及傲慢。缺员有空塔，其他机制手动。")]
    public class EndsingerEx
    {
        [UserSetting("优先级（全队统一可达鸭队序，高到低）")] public string Priority {get;set;}="12345678";
        [UserSetting("预览落点（仅预览请关闭自动 TP）")] public bool Preview {get;set;}
        [UserSetting("自动 TP（全队统一队序）")] public bool AutoTP {get;set;}=true;
        [UserSetting("绘制危险范围与落点")] public bool Draw {get;set;}=true;
        readonly MarkPlan gate=new();
        Arena arena=new();
        const string Prefix="FA_End998_";
        readonly object sync=new();
        int ticket;
        long lastSend,returnUntil,manualUntil,opening;
        Vector2 last;
        bool failed;
        uint[] Team(ScriptAccessory a)
        {
            var ids=a.Data.PartyList.ToArray();
            return ids.Length==0 && a.Data.Me!=0?[a.Data.Me]:ids;
        }
        public void Init(ScriptAccessory a)
        {
            lock(sync){
                ++ticket;arena=new();gate.Reset();lastSend=opening=returnUntil=manualUntil=0;
                failed=false;a.Method.RemoveDraw("^"+Prefix);
            }
        }
        [ScriptMethod(name:"战斗重置",eventType:EventTypeEnum.CombatChanged,userControl:false)]
        public void Reset(Event e,ScriptAccessory a)
        {
            lock(sync){Init(a);opening=Environment.TickCount64+3000;Schedule(a,180);}
        }
        static bool Chain(Event e)=>e.TryGet("Id",out var raw)&&uint.TryParse(raw,
            System.Globalization.NumberStyles.HexNumber,null,out var id)&&id==0xA3;
        [ScriptMethod(name:"锁链",eventType:EventTypeEnum.Tether,userControl:false)]
        public void Link(Event e,ScriptAccessory a)
        {
            if(!Chain(e))return;
            lock(sync)if(arena.Link((uint)e.SourceId,(uint)e.TargetId,a.Data.Me,Environment.TickCount64))Schedule(a,30);
        }
        [ScriptMethod(name:"断链",eventType:EventTypeEnum.TetherRemove,userControl:false)]
        public void Unlink(Event e,ScriptAccessory a)
        {
            if(!Chain(e))return;
            lock(sync)if(arena.Release((uint)e.SourceId,a.Data.Me,Environment.TickCount64))Schedule(a,60);
        }
        [ScriptMethod(name:"锁链状态消失",eventType:EventTypeEnum.StatusRemove,userControl:false)]
        public void Lose(Event e,ScriptAccessory a)
        {
            if(e.StatusId!=3009 || e.TargetId!=a.Data.Me)return;
            lock(sync)if(arena.Release(a.Data.Me,a.Data.Me,Environment.TickCount64))Schedule(a,60);
        }
        [ScriptMethod(name:"机制结算",eventType:EventTypeEnum.ActionEffect,userControl:false)]
        public void Hit(Event e,ScriptAccessory a)
        {
            if(e.SourceId<0x40000000)return;
            lock(sync)if(arena.Resolve(e.ActionId,Environment.TickCount64))Schedule(a,200);
        }
        [ScriptMethod(name:"机制读条",eventType:EventTypeEnum.StartCasting,userControl:false)]
        public void Cast(Event e,ScriptAccessory a)
        {
            if(e.SourceId<0x40000000)return;
            uint id=e.ActionId;
            var s=e.SourcePosition;
            int ms=e.TryGet("DurationMilliseconds",out var v)&&int.TryParse(v,out int d)&&d>0&&d<30000?d:0;
            if(Draw && id is (28666 or 28675 or 28681 or 28687 or 28700 or 28717 or 28720))
            {
                var red=a.Data.GetDefaultDrawProperties();red.Name=Prefix+"Danger"+e.SourceId;red.Wave=false;
                red.Scale=new(id is 28666 or 28675?30:id is 28717 or 28720?6:15);
                if(id is 28717 or 28720)red.Owner=(uint)e.TargetId;else red.Position=s;
                red.Color=new(1,0.12f,0.05f,0.28f);red.DestoryAt=ms>0?ms:2000;
                a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,red);
            }
            lock(sync){
                long now=Environment.TickCount64;
                var ids=Team(a);
                if(id is 28719 or 28720 or 28690 or 28691 or 28692 or 28694 or 28696 or 28698 or 28700)
                    manualUntil=Math.Max(manualUntil,now+ms+800);
                if(gate.Observe(id,now,ms,(uint)e.TargetId,ids,Priority,a.Data.Me) is Vector2 buster){
                    arena.Buster(buster,now+ms+600);Schedule(a,50);return;
                }
                if(arena.Cast(id,new(s.X,s.Z),e.SourceRotation,now,ms,MarkPlan.Order(ids,Priority))){
                    opening=0;Schedule(a,id==28689?35:95);
                }
            }
        }
        void Schedule(ScriptAccessory a,int delay)
        {
            int mine=++ticket;
            if(!Preview&&!AutoTP)return;
            a.Method.RunDelayed(delay,()=>a.Method.RunOnMainThreadAsync(()=>
            {
                lock(sync){
                    if(mine!=ticket||(!Preview&&!AutoTP))return;
                    long now=Environment.TickCount64;
                    if(a.Data.Objects.SearchByEntityId(a.Data.Me) is not KodakkuAssist.Data.IBattleChara c ||
                       c.IsDead || (c.StatusFlags&StatusFlags.InCombat)==0){Init(a);return;}
                    var here=new Vector2(c.Position.X,c.Position.Z);
                    if(!(Vector2.Distance(here,new(100,100))<20.5f))return;
                    var boss=a.Data.Objects.FirstOrDefault(o=>o.DataId==0x38bf&&!o.IsDead);
                    if(boss==null)return;
                    var order=MarkPlan.Order(Team(a),Priority);
                    var goal=arena.Goal(now,here,a.Data.Me,order);
                    if(goal!=null && !arena.Linked(now) && (!arena.HasTowers(now)||arena.InTower(now)) && now>=manualUntil)
                        returnUntil=now+1200;
                    if(goal==null && !arena.Busy(now) && now>=manualUntil && (now<opening||now<returnUntil)
                        && boss.IsTargetable && boss is KodakkuAssist.Data.IBattleChara enemy &&
                        (enemy.StatusFlags&StatusFlags.InCombat)!=0){
                        var center=new Vector2(boss.Position.X,boss.Position.Z);
                        if(Vector2.Distance(center,here)>boss.HitboxRadius+3 && Vector2.Distance(center,new(100,80))<3)
                            goal=new Vector2(100,Math.Clamp(80+boss.HitboxRadius+2,84,98));
                        opening=returnUntil=0;
                    }
                    a.Method.RemoveDraw("^"+Prefix+"Goal");
                    if(goal is not Vector2 p)return;
                    if(Draw && (Preview||AutoTP)){
                        var dp=a.Data.GetDefaultDrawProperties();dp.Name=Prefix+"Goal";dp.Wave=false;
                        dp.Position=new(p.X,c.Position.Y,p.Y);dp.Color=new(0,1,0.82f,0.9f);dp.Scale=new(0.8f);dp.DestoryAt=1400;
                        a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,dp);
                    }
                    if(arena.Busy(now) && !arena.Linked(now))Schedule(a,220);
                    if(!AutoTP||failed||Vector2.Distance(here,p)<0.65f||(now-lastSend<700&&Vector2.Distance(last,p)<0.5f))return;
                    try{
                        var service=typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service",true);
                        var pi=service.GetProperty("PluginInterface",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null) as Dalamud.Plugin.IDalamudPluginInterface;
                        if(pi!=null&&pi.GetIpcSubscriber<bool>("FAMove.IsReady").InvokeFunc()&&pi.GetIpcSubscriber<float,float,bool>("FAMove.TeleportXZ").InvokeFunc(p.X,p.Y)){
                            last=p;lastSend=now;return;
                        }
                    }catch(Exception ex){a.Log.Debug(ex.Message);}
                    failed=true;a.Log.Debug("[终极之战] TP 未获执行，本次战斗转为手动。");
                }
            }));
        }
    }
}
