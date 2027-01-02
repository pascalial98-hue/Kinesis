using Kinesis;

internal static class IdleChecks
{
    private static void Require(bool ok,string why)
    {
        if(!ok)throw new InvalidDataException("Idle continuity: "+why);
    }
    internal static void Run()
    {
        foreach(var kit in Catalog.Kits)CheckKit(new MotionBank(kit));
    }

    private static void CheckKit(MotionBank bank)
    {
        var graph=new AnimationGraph(bank);
        var bridge=new PhaseBridge();
        var guard=new IdleContinuity();
        var settings=Settings.Default with {AutoPaw=true,IdleDelay=1,BuiltInIdle=true,Profile=MotionProfile.Authored};
        AnimationFrame frame=default;
        Bindings idle=default;
        idle.Add("cbnm_id0\0"u8,0,2,1,true,201);
        int resets=0;
        IdleRepair Next(float dt,Bindings live,bool hidden=false)
        {
            var step=guard.Plan(frame,live,default,dt,0,true,hidden);
            if(step.Kind==IdleRepair.Hidden)return step.Kind;
            if(!step.Resolve(bridge,frame,live,false,true,0,out var playback,out var jump))
            {
                graph.Clear();bridge.Reset();guard.Reset();frame=default;resets++;
                return step.Kind;
            }
            var input=new FrameInput(step.Delta,default,0,1,0,0,float.NaN,playback,StrideKey.None,Jump:jump);
            var next=step.Tick(graph,input,settings,default);
            Require(!frame.Active || next.Active,"unexpected loss of active graph");
            frame=next;
            return step.Kind;
        }
        for(int i=0;i<6;i++)Next(.063f,idle);
        Require(frame.State.Node==Node.Idle && Next(.151f,idle)==IdleRepair.Stall,"delay");
        for(int i=0;i<12;i++)Next(.063f,idle);
        Require(frame.State.Node==Node.PawIntro && Next(.151f,idle)==IdleRepair.Stall,"intro");
        for(int i=0;i<140;i++)Next(.063f,idle);
        Require(frame.State.Node==Node.Story,"story");
        int session=frame.State.Serial;
        float start=frame.Age;
        // The reported recovery intervals. One lost frame used to restart
        // the 1 s countdown, then replay the entire intro.
        foreach(float dt in new[]{.095f,.096f,.151f,.072f,.063f,.249f,.7f})
        {
            float age=frame.Age;
            Next(dt,idle);
            Require(Math.Abs(frame.Age-age-Math.Min(.25f,dt))<.0001f,"clock");
        }
        Require(Next(.063f,default)==IdleRepair.Empty && Next(.072f,default)==IdleRepair.Empty,"two empty samples");
        float frozen=frame.Age;
        Require(Next(.063f,default,true)==IdleRepair.Hidden && frame.Age==frozen,"hidden rig");
        Next(.063f,idle);
        Require(resets==0 && frame.State.Serial==session && frame.State.Node==Node.Story && frame.Age>start,"restart");
        // Simulate sustained low refresh including a whole story wrap.
        for(int i=0;i<1200;i++)
        {
            Next(.151f,idle);
            Require(frame.State.Serial==session && frame.State.Node==Node.Story && !frame.Input.Travel.Active,"low fps");
        }
        Require(frame.Cycle>=2 && resets==0,"loop");
        var emote=idle;emote.Add("cbem_test\0"u8,0,2,1,true,201);
        var mixed=idle;mixed.Add("cbnm_02f_lp0\0"u8,0,40/60f,1,true,201);
        var jump=idle;jump.Add("cbnm_jump_1\0"u8,0,JumpSignal.Duration(AirCue.Launch),1,true,201);
        foreach(var sample in new[]{emote,mixed,jump})
            Require(guard.Plan(frame,sample,default,.151f,0,true).Kind==IdleRepair.None,"blocked or moving");
        foreach(var keys in new[]{new ObservedStride(StrideKey.Forward,false),new(StrideKey.None,true),new(StrideKey.None,false,true)})
            Require(guard.Plan(frame,idle,keys,.151f,0,true).Kind==IdleRepair.None,"input");
        Require(guard.Plan(frame,idle,default,.151f,.6f,true).Kind==IdleRepair.None,"displacement");
        Require(guard.Plan(frame,idle,default,.151f,0,false).Kind==IdleRepair.None,"nonlocal or disabled");
        foreach(float dt in new[]{float.NaN,0,-.1f,1.01f,float.PositiveInfinity})
            Require(guard.Plan(frame,idle,default,dt,0,true).Kind==IdleRepair.None,"invalid dt");
        foreach(Node n in Enum.GetValues<Node>().Where(n=>n!=Node.Off && !IdleContinuity.Standing(n)))
            Require(guard.Plan(frame with {State=frame.State with {Node=n}},idle,default,.151f,0,true).Kind==IdleRepair.None,"non-idle "+n);
        Require(Next(.1f,default,true)==IdleRepair.Hidden && Next(.15f,default)==IdleRepair.Empty,"combined budget");
        Require(Next(.01f,default)==IdleRepair.Timeout && resets==1,"timeout");
        for(int i=0;i<75;i++)Next(.151f,idle);
        Require(frame.State.Node==Node.Story && resets==1,"low-fps reacquire");
        Next(.016f,emote);
        Require(!frame.Active && resets==2,"unrelated action release");
        Console.WriteLine($"OK idle {bank.Kit.Id}: delay, intro, 151 ms stall, 1200 slow frames, loop, combined empty/hidden timeout, input and emote veto.");
    }
}
