using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using static AssertMotion;

// Inspect the shipped binary without loading it or invoking any game code.
internal static class AssemblyAudit
{
    private static readonly Dictionary<ushort,OpCode> Codes=typeof(OpCodes).GetFields(BindingFlags.Public|BindingFlags.Static)
        .Where(x=>x.FieldType==typeof(OpCode)).Select(x=>(OpCode)x.GetValue(null)!)
        .ToDictionary(o=>unchecked((ushort)o.Value));
    internal static void CheckDll(string folder)
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../.."));
        var dll=Path.Combine(root,"bin/Release/net10.0-windows7.0/Kinesis.dll");
        var bytes=File.ReadAllBytes(dll);
        using var pe=new PEReader(new MemoryStream(bytes));
        var m=pe.GetMetadataReader();
        string Name(StringHandle h)=>m.GetString(h);
        string TypeName(EntityHandle h)
        {
            if(h.Kind==HandleKind.TypeReference)
            {
                var t=m.GetTypeReference((TypeReferenceHandle)h);
                return (t.ResolutionScope.Kind==HandleKind.TypeReference?TypeName(t.ResolutionScope):Name(t.Namespace))+"."+Name(t.Name);
            }
            if(h.Kind==HandleKind.TypeDefinition)return Name(m.GetTypeDefinition((TypeDefinitionHandle)h).Name);
            return h.Kind.ToString();
        }
        string Member(MemberReferenceHandle h)
        {
            var v=m.GetMemberReference(h);return TypeName(v.Parent)+"."+Name(v.Name);
        }
        var references=m.AssemblyReferences.Select(r=>Name(m.GetAssemblyReference(r).Name)).Order().ToArray();
        var types=m.TypeReferences.Select(r=>TypeName(r)).Order().ToArray();
        var methods=m.MemberReferences.Select(Member).Distinct().Order().ToArray();
        var defs=m.TypeDefinitions.Select(r=>TypeName(r)).ToArray();
        var writes=new List<string>();var calls=new List<string>();
        var ipc=new HashSet<string>();
        var channels=new List<string>();
        var control=new List<string>();
        foreach(var t in m.TypeDefinitions)
        foreach(var mh in m.GetTypeDefinition(t).GetMethods())
        {
            var method=m.GetMethodDefinition(mh);
            string owner=TypeName(t)+"."+Name(method.Name);
            Check((method.Attributes&MethodAttributes.PinvokeImpl)==0,"native import "+owner);
            if(method.RelativeVirtualAddress==0)continue;
            var il=pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
            for(int i=0;i<il.Length;)
            {
                ushort id=il[i++];
                if(id==254)id=(ushort)(0xfe00+il[i++]);
                var op=Codes[id];
                int n=op.OperandType switch
                {
                    OperandType.InlineNone=>0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar=>1,
                    OperandType.InlineVar=>2,
                    OperandType.InlineI8 or OperandType.InlineR=>8,
                    OperandType.InlineSwitch=>4+4*BitConverter.ToInt32(il,i),
                    _=>4
                };
                if(op==OpCodes.Stfld || op==OpCodes.Stsfld || op.OperandType==OperandType.InlineMethod)
                {
                    var h=MetadataTokens.EntityHandle(BitConverter.ToInt32(il,i));
                    if(h.Kind==HandleKind.MethodSpecification)h=m.GetMethodSpecification((MethodSpecificationHandle)h).Method;
                    if(h.Kind==HandleKind.MemberReference)
                    {
                        string x=Member((MemberReferenceHandle)h);
                        if(op.OperandType==OperandType.InlineMethod)calls.Add(owner+" -> "+x);
                        else writes.Add(owner+" -> "+x);
                    }
                }
                if(op==OpCodes.Ldstr)
                {
                    var token=BitConverter.ToInt32(il,i)&0x00ffffff;
                    string label=m.GetUserString(MetadataTokens.UserStringHandle(token));
                    if(label.StartsWith("Penumbra.",StringComparison.Ordinal)){ipc.Add(label);channels.Add(owner+" "+label);}
                }
                if(op==OpCodes.Stobj || op==OpCodes.Initobj || op==OpCodes.Cpobj)
                {
                    var h=MetadataTokens.EntityHandle(BitConverter.ToInt32(il,i));
                    string name=TypeName(h);
                    Check(!name.Contains("FFXIVClientStructs"),"native bulk write "+owner);
                    if(owner.StartsWith("LocalAnimation.") || owner.StartsWith("Plugin.") || owner.StartsWith("GamePhase."))
                        control.Add(owner+" -> "+op.Name+" "+name);
                }
                if(op==OpCodes.Calli || op==OpCodes.Cpblk || op==OpCodes.Initblk || op.Name!.StartsWith("stind.",StringComparison.Ordinal))
                    writes.Add(owner+" -> "+op.Name);
                i+=n;
            }
        }
        Check(!defs.Any(x=>x is "StepAudioProbe" or "StepTrace" or "StepConductor" or "ActorCall" or "SoundCall") &&
            !calls.Any(x=>x.Contains("FFXIVClientStructs.FFXIV.Client.Sound.") || x.Contains("PlayFootstep")),
            "no mixer calls or synthesized game footsteps");
        var api=calls.Where(x=>x.Contains("FFXIVClientStructs") || x.Contains("HookFrom") ||
            x.Contains("ICommandManager") || x.Contains("IpcSubscriber") || x.Contains("ISigScanner")).Distinct().Order().ToArray();
        string[] integration=calls.Where(x=>x.Contains(" -> Dalamud.") || x.Contains(" -> TypeSpecification.InvokeFunc") ||
            x.Contains(" -> System.IO.File") || x.Contains(" -> System.IO.Directory.") ||
            x.Contains(" -> System.IO.RandomAccess.") || x.Contains(" -> System.Environment.GetFolderPath")).Concat(control).Concat(ipc).Order().ToArray();
        var resources=m.ManifestResources.Select(id=>Name(m.GetManifestResource(id).Name)).ToArray();
        Check(resources.Count(x=>x.StartsWith("Kinesis.Pack."))==2 &&
            resources.Contains("Kinesis.Pack.lz2") && resources.Contains("Kinesis.Pack.idx") &&
            !resources.Any(x=>x.EndsWith(".gz")),"single offline motion archive");
        File.WriteAllLines(Path.Combine(folder,"integration.txt"),integration);
        string hash=Convert.ToHexString(SHA256.HashData(bytes));
        var nativeWrites=writes.Where(x=>x.Contains("FFXIVClientStructs")).ToArray();
        var version=m.GetAssemblyDefinition().Version;
        File.WriteAllLines(Path.Combine(folder,"assembly-audit.txt"),
            new[]{"Plugin version "+version,"SHA256 "+hash,"","ASSEMBLIES"}.Concat(references)
                .Concat(["","CLIENT CALLS"]).Concat(api).Concat(["","EXTERNAL STORES AND INDIRECT INSTRUCTIONS"]).Concat(writes.Distinct().Order())
                .Concat(["","EXTERNAL MEMBERS"]).Concat(methods));
        string[] retired=["GroundInput","GroundStep","BrakeLimit","PivotStep","PivotTravel","StepTravel","Turning","Locomotion","Director","PoseMixer"];
        Check(defs.Intersect(retired).Count()==0 && defs.Contains("AnimationGraph") && defs.Contains("PosePipeline"),"retired controller compiled");
        foreach(var entry in types.Concat(methods).Concat(references))
        {
            foreach(string needle in new[]{"System.Net","System.Diagnostics.Process","System.Reflection.Emit","NativeLibrary","Marshal.Write","SendInput","SetKeyState","SetVelocity","SendChat",
                "GameNetwork","NetworkModule","PacketDispatcher","ActionManager","ExecuteCommand","ProcessCommand","SendPacket","SendAction","SendMessage","SetPosition","SetRotation","SetSpeed"})
                Check(!entry.Contains(needle,StringComparison.OrdinalIgnoreCase) ||
                    (needle=="ExecuteCommand" && entry=="TerraFX.Interop.DirectX.ID3D11DeviceContext.ExecuteCommandList"),
                    "unexpected reference "+entry);
        }
        string[] hooks=calls.Where(x=>x.Contains("HookFrom")).Order().ToArray();
        const string hook=" -> Dalamud.Plugin.Services.IGameInteropProvider.HookFromAddress";
        Check(hooks.SequenceEqual(["LocalAnimation.Start"+hook,"Plugin.InstallGround"+hook,"Plugin.InstallGround"+hook,"RideFootsteps.Prepare"+hook]),"unexpected host hooks");
        var checks=calls.Where(x=>x.Contains("Marshal.GetDelegate")).ToArray();
        Check(checks.Count(x=>x=="Plugin.InstallGround -> System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer")==2 &&
            checks.Length==2,
            "only two input-permission queries are allowed");
        Check(!writes.Any(x=>x.Contains(" -> calli") || x.Contains(" -> cpblk") || x.Contains(" -> initblk")),"indirect native call/store");
        var allowedChannels=new[]{"Idle03Pen.Lookup Penumbra.GetCollection","Idle03Pen.Lookup Penumbra.GetCollectionForObject.V5",
            "Idle03Pen.Lookup Penumbra.GetModDirectory","Idle03Pen.Register Penumbra.AddTemporaryMod.V5",
            "Idle03Pen.Remove Penumbra.RemoveTemporaryMod.V5","Idle03Pen.Resolve Penumbra.ResolvePlayerPaths",
            "PropHost.Collection Penumbra.GetCollection",
            "PropHost.Register Penumbra.AddTemporaryMod.V5","PropHost.Remove Penumbra.RemoveTemporaryMod.V5",
            "PropHost.Resolve Penumbra.ResolveDefaultPath"};
        Check(channels.Order().SequenceEqual(allowedChannels) && !calls.Any(x=>x.Contains("GetIpcProvider")) &&
            !references.Any(x=>x.StartsWith("Penumbra")),"unexpected IPC or hard plugin reference");
        foreach(var suffix in new[]{" -> Dalamud.Plugin.IDalamudPluginInterface.GetIpcSubscriber"," -> TypeSpecification.InvokeFunc"})
            Check(calls.Where(x=>x.EndsWith(suffix)).Order().SequenceEqual(allowedChannels.Select(x=>x.Split(' ')[0]+suffix)
                .Concat(suffix.EndsWith(".InvokeFunc")?new[]{"Idle03Pen.Lookup"+suffix}:Array.Empty<string>()).Order()),
                "unexpected IPC caller");
        var graphics=methods.Where(x=>x.StartsWith("TerraFX.")).Order().ToArray();
        Check(graphics.SequenceEqual(File.ReadAllLines(Data("AllowedMedia.txt")).Order()),"unexpected media API");
        var integrationFile=Data("AllowedIntegration.txt");
        Check(File.Exists(integrationFile) && File.ReadAllLines(integrationFile).Order().SequenceEqual(integration),"unexpected adapter path");
        const string alpha="Plugin.ApplyVeil -> FFXIVClientStructs.FFXIV.Client.Game.Character.Character.Alpha";
        var boneStores=nativeWrites.Where(x=>x.StartsWith("LocalAnimation.Commit -> ") && x.Contains(".Havok.")).ToArray();
        const string own="PropHost.Move -> FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject.";
        Check(boneStores.Length==7 && nativeWrites.Except(boneStores).Order().SequenceEqual(
            new[]{alpha,own+"Position",own+"Rotation",own+"Scale"}.Order()),"unexpected external stores");
        Check(!writes.Any(x=>x.StartsWith("PropHost.") && x.Contains(" -> stind.")) &&
            calls.Count(x=>x.EndsWith(".BgObject.Create"))==1 && calls.Count(x=>x.EndsWith(".BgObject.Dtor"))==1 &&
            calls.Count(x=>x.EndsWith(".BgObject.CleanupRender"))==1,"scene lifetime or indirect store changed");
        Check(nativeWrites.Count(x=>x==alpha)==1 && !calls.Any(x=>x.EndsWith(".CharacterBase.SetTransparency")),
            "unreviewed character appearance path");
        var reviewed=File.ReadAllLines(Data("AllowedHost.txt")).ToHashSet(StringComparer.Ordinal);
        var imports=references.Concat(api).Concat(nativeWrites).ToArray();
        Check(reviewed.SetEquals(imports) && nativeWrites.Length==11,
            "host boundary changed: "+string.Join(", ",imports.Where(x=>!reviewed.Contains(x))));
        var indirect=writes.Where(x=>(x.StartsWith("LocalAnimation.") || x.StartsWith("Plugin.") || x.StartsWith("GamePhase.")) &&
            x.Contains(" -> stind.")).Order().ToArray();
        Check(indirect.SequenceEqual(["Plugin.Allowed -> stind.ref","Plugin.Allowed -> stind.ref","Plugin.Allowed -> stind.ref","Plugin.Ground -> stind.r4","Plugin.Ground -> stind.r4"]),
            "unexpected indirect write in adapter: "+string.Join(" | ",indirect));
        foreach(var code in Directory.EnumerateFiles(Path.Combine(root,"Runtime"),"*.cs"))
        {
            var source=File.ReadAllText(code);
            Check(!new[]{"FFXIVClientStructs","Dalamud.","System.Net.","System.Diagnostics.Process","unsafe ","DllImport","LibraryImport","File.Write","InvokeFunc("}.Any(source.Contains),
                "non-local dependency in pure animation code");
        }
        Console.WriteLine($"OK assembly audit {version}, 1 pose + 2 ground + 1 local airborne footfall filter, zero sound mixer hooks, {boneStores.Length} Havok component writes, 3 owned BG stores, 1 checked character opacity store, 10 Penumbra IPC subscribers, 2 ground axis outputs. No packet, actor transform setter, key injection or native import references.");
    }
}
