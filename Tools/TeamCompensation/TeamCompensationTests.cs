using System;
using System.Collections.Generic;
using UnityEngine;

internal static class TeamCompensationTests
{
    private static int count;
    private static void Near(float actual,float expected,string message)
    {if(Math.Abs(actual-expected)>.001f)throw new Exception(message+": "+actual+" expected "+expected);count++;}
    public static int Main()
    {
        foreach(var c in new[]{(1,1,1f,1f),(1,2,1.6f,1.25f),(2,3,1.3f,1.125f),(3,4,1.2f,1.083333f),(2,1,1f,1f),(0,3,1f,1f),(1,15,2.5f,1.75f)})
        {var b=TeamCompensation.Multipliers(c.Item1,c.Item2);Near(b.Health,c.Item3,"Health multiplier");Near(b.Damage,c.Item4,"Damage multiplier");}
        Near(TeamCompensation.PreserveHealthFraction(80,160,100),50,"Removing bonus preserves health fraction");
        Near(TeamCompensation.PreserveHealthFraction(50,100,160),80,"Adding bonus preserves health fraction");
        Near(TeamCompensation.PreserveHealthFraction(0,100,160),0,"Never resurrect eliminated player");
        float hp=50;for(int i=0;i<10;i++){hp=TeamCompensation.PreserveHealthFraction(hp,100,160);hp=TeamCompensation.PreserveHealthFraction(hp,160,100);}Near(hp,50,"No stacking or health gain from reconnect oscillation");
        var statuses=new FormStatusSet();
        statuses.Apply(new FormMechanic{kind="shield",duration=10,strength=20},null,0);
        Near(statuses.Damage(40,0,true,_=>{},1.25f),30,"Scale incoming hit before shield (50 - 20)");
        statuses=new FormStatusSet();statuses.Apply(new FormMechanic{kind="mark",duration=10,damage=8},null,0);
        Near(statuses.Damage(12,0,true,_=>{},1.25f),25,"Mark bonus scales once");
        Near(statuses.Damage(12,0,true,_=>{},1.25f),15,"Consumed mark cannot deal damage again");
        statuses=new FormStatusSet();statuses.Apply(new FormMechanic{kind="shield",duration=10,strength=20},null,0);
        Near(statuses.Damage(8,0,false,_=>{},1.25f),0,"Shield absorbs scaled periodic damage");
        Near(statuses.Damage(16,0,false,_=>{},1.25f),10,"Remaining shield is spent consistently");
        // Exercise the real world hit path, with the same adjusted flag used by MatchArena.
        foreach(byte scope in new byte[]{1,2})
        {
            float dealt=0;var attacker=new NetworkFox{OwnerClientId=1,ArenaTeam=1,ArenaDamageMultiplier=1.25f,TrialPosition=Vector2.zero};
            var actors=new List<FormCombatWorld.Actor>{new(2,2,new Vector2(.5f,0),.2f)};
            var world=new FormCombatWorld(scope,()=>0,()=>actors,(owner,actor,at,dir,amount,push,direct,shot,tick)=>{dealt+=amount;return true;},(a,b,d,r)=>d,(a,b)=>true,_=>{});
            var attack=new FormAttack{enabled=true,damage=20,shape="circle",radius=1,reach=1,angle=360,effects=Array.Empty<FormMechanic>()};
            world.Strike(attacker,attack,Vector2.zero,Vector2.right,1,1);
            Near(dealt,scope==2?25:20,"World only scales competitive arena damage");
        }
        Console.WriteLine("PASS "+count+" compensation and damage checks");return 0;
    }
}
