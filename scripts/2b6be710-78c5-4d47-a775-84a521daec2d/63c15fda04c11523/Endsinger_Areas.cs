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

    [ScriptType(name:"终极之战 · 机制提示与队序分工",territorys:[998],guid:"2b6be710-78c5-4d47-a775-84a521daec2d",version:"0.1.1.0",author:"FA",
        note:"默认仅提示。傲慢按统一队序分配点名，高优先级西、低优先级东，单人居中。支持预览和可选 TP。其他机制手动，战斗静默模式使用。")]
    public class EndsingerEx
    {
        [UserSetting("优先级（全队统一可达鸭队序，高到低）")] public string Priority {get;set;}="12345678";
        [UserSetting("预览点名落点")] public bool Preview {get;set;}
        [UserSetting("自动 TP（仅傲慢点名，全队统一队序）")] public bool AutoTP {get;set;}
        readonly MarkPlan gate=new();
        const string Prefix="FA_End998_";
        public void Init(ScriptAccessory a){gate.Reset();a.Method.RemoveDraw("^"+Prefix);}
        [ScriptMethod(name:"重开清理",eventType:EventTypeEnum.CombatChanged,userControl:false)]
        public void Reset(Event e,ScriptAccessory a)=>Init(a);

        [ScriptMethod(name:"机制读条",eventType:EventTypeEnum.StartCasting,userControl:false)]
        public void Cast(Event e,ScriptAccessory a)
        {
            if(e.SourceId<0x40000000)return; uint id=e.ActionId;
            long now=Environment.TickCount64;
            var s=e.SourcePosition;
            string hint=id switch{
                28662=>"哀歌 · 全屏伤害，观察天体",28666 or 28675=>"红色天体 · 远离撞击点",
                28667 or 28677=>"蓝色天体 · 注意击退与分离",28668 or 28678 or 28689=>"分离 · 去头部背面",
                28669=>"宿命 · 注意回溯",28679=>"绝望合唱 · 观察头部",
                28680=>"流溢 · 记忆本轮位置",28683=>"神学宿命 · 核对回溯次数",
                28690=>"绝望侵蚀 · 记忆个人机制",28692 or 28696=>"脓液弹 · 分散",
                28694 or 28698=>"博爱 · 分摊",28699 or 29361=>"绝望轮唱 · 观察头部",
                28701=>"绝望的锁链 · 拉断",28704=>"反诘 · 避开两侧",28706=>"反诘 · 离开中线",
                28713=>"星座 · 注意连线",28716=>"傲慢 · 被点名者远离队友并减伤",28718=>"终末 · 全屏减伤",
                28719=>"反讽 · 分散",29379=>"终末狂热 · 注意连续伤害",_=>""};
            if(hint.Length>0)a.Method.TextInfo(hint,2600,false);
            int ms=e.TryGet("DurationMilliseconds",out var v)&&int.TryParse(v,out int d)&&d>0&&d<30000?d:0;
            if(id is 28666 or 28675 or 28681 or 28687 or 28700 or 28717 or 28720)
            {
                var red=a.Data.GetDefaultDrawProperties();red.Name=Prefix+"Danger"+e.SourceId;red.Wave=false;
                red.Scale=new(id is 28666 or 28675?30:id is 28717 or 28720?6:15);
                if(id is 28717 or 28720)red.Owner=(uint)e.TargetId;else red.Position=s;
                red.Color=new(1,0.12f,0.05f,0.28f);red.DestoryAt=ms>0?ms:2000;
                a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,red);
            }
            if(!Preview&&!AutoTP)return;
            var ids=a.Data.PartyList.ToArray();
            if(ids.Length==0 && a.Data.Me!=0)ids=[a.Data.Me];
            if(gate.Observe(id,now,ms,(uint)e.TargetId,ids,Priority,a.Data.Me) is not Vector2 p)return;
            if(a.Data.Objects.SearchByEntityId(a.Data.Me) is not KodakkuAssist.Data.IBattleChara c || c.IsDead ||
                (c.StatusFlags&StatusFlags.InCombat)==0 || !(Vector2.Distance(new(c.Position.X,c.Position.Z),new(100,100))<20.5f))return;
            if(!a.Data.Objects.Any(o=>o.DataId==0x38bf&&!o.IsDead&&o.IsTargetable))return;
            
            var dp=a.Data.GetDefaultDrawProperties();dp.Name=Prefix+"Goal";dp.Wave=false;
            dp.Position=new(p.X,s.Y,p.Y);dp.Color=new(0,1,0.82f,0.9f);dp.Scale=new(0.85f);dp.DestoryAt=ms;
            a.Method.SendDraw(DrawModeEnum.Dx11,DrawTypeEnum.Circle,dp);
            if(!AutoTP)return;
            try{
                var service=typeof(ScriptAccessory).Assembly.GetType("KodakkuAssist.Data.Service",true);
                var pi=service.GetProperty("PluginInterface",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)?.GetValue(null) as Dalamud.Plugin.IDalamudPluginInterface;
                if(pi!=null&&pi.GetIpcSubscriber<bool>("FAMove.IsReady").InvokeFunc()&&pi.GetIpcSubscriber<float,float,bool>("FAMove.TeleportXZ").InvokeFunc(p.X,p.Y))return;
            }catch(Exception ex){a.Log.Debug(ex.Message);}
            a.Method.TextInfo("TP 未执行，手动分散",2500,false);
        }
    }
}

