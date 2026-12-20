using Dalamud.Configuration;

namespace Kinesis;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version {get;set;}=2;
    public string Kit=Catalog.DefaultId;
    public Dictionary<string,float> KitHeightsCm=new(StringComparer.Ordinal);
    internal float HeightCm
    {
        get=>KitHeightsCm.TryGetValue(Kit,out float cm)?HeightTrim.Clamp(cm):0;
        set
        {
            float cm=HeightTrim.Clamp(value);
            if(cm==0)KitHeightsCm.Remove(Kit);
            else KitHeightsCm[Kit]=cm;
        }
    }
    public bool KitChosen;
    public bool Enabled=true, Idle=true, InertialTravel=true;
    public int Volume=22;
    public float IdleSeconds=3.5f;

    internal readonly TerrainOptions Terrain=new();
    internal bool Advance=>InertialTravel;
    internal bool TurnDelay=>InertialTravel;
    internal bool Turns=>true;
    internal bool Dash=>true;
    internal bool Transitions=>true;
    internal bool JumpMotion=>true;
    internal bool SoftDash=>true;
    internal bool CameraTurns=>true;
    internal bool WaitFullTurn=>true;
    internal float AdvanceGain=>1;
    internal Gains Values=>new(true,.50f,.51f,.84f);
    internal Settings Options()=>Settings.Default with { AutoPaw=Idle,IdleDelay=IdleSeconds,
        LongRecovery=true,BuiltInIdle=true,Profile=MotionProfile.Authored };
    internal void Normalize()
    {
        string validKit=Catalog.Resolve(Kit).Id;
        if(!string.Equals(Catalog.CurrentId(Kit),validKit,StringComparison.OrdinalIgnoreCase))KitChosen=false;
        Kit=validKit;
        KitHeightsCm??=new(StringComparer.Ordinal);
        if(KitHeightsCm.Remove(Catalog.LegacyId,out float legacy))KitHeightsCm.TryAdd(Catalog.First.Id,legacy);
        foreach(var id in KitHeightsCm.Keys.ToArray())
        {
            float cm=HeightTrim.Clamp(KitHeightsCm[id]);
            if(cm==0)KitHeightsCm.Remove(id);
            else KitHeightsCm[id]=cm;
        }
        if(Version<2)Version=2;
        Volume=Math.Clamp(Volume,0,100);
        IdleSeconds=float.IsFinite(IdleSeconds)?Math.Clamp(IdleSeconds,1,15):3.5f;
        Terrain.Clamp();
    }
}
