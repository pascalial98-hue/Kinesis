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
                    if(label.StartsWith("Penumbra.",StringComparison.Ordinal))ipc.Add(label);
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
            "all game audio and footstep calls must stay native");
        var api=calls.Where(x=>x.Contains("FFXIVClientStructs") || x.Contains("HookFrom") ||
            x.Contains("ICommandManager") || x.Contains("IpcSubscriber") || x.Contains("ISigScanner")).Distinct().Order().ToArray();
        string[] integration=calls.Where(x=>x.Contains(" -> Dalamud.") || x.Contains(" -> TypeSpecification.InvokeFunc") ||
            x.Contains(" -> System.IO.File") || x.Contains(" -> System.IO.Directory.")).Concat(control).Concat(ipc).Order().ToArray();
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
        Check(hooks.SequenceEqual(["LocalAnimation.Start"+hook,"Plugin.InstallGround"+hook,"Plugin.InstallGround"+hook]),"unexpected host hooks");
        var checks=calls.Where(x=>x.Contains("Marshal.GetDelegate")).ToArray();
        Check(checks.Count(x=>x=="Plugin.InstallGround -> System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer")==2 &&
            checks.Length==2,
            "only two input-permission queries are allowed");
        Check(!writes.Any(x=>x.Contains(" -> calli") || x.Contains(" -> cpblk") || x.Contains(" -> initblk")),"indirect native call/store");
        Check(!calls.Any(x=>x.Contains("GetIpcSubscriber") || x.Contains("GetIpcProvider") ||
            x.Contains(" -> TypeSpecification.InvokeFunc")) && ipc.Count==0,"unexpected IPC in built-in player");
        var graphics=methods.Where(x=>x.StartsWith("TerraFX.")).Order().ToArray();
        Check(graphics.SequenceEqual(File.ReadAllLines(Data("AllowedMedia.txt")).Order()),"unexpected media API");
        var integrationFile=Data("AllowedIntegration.txt");
        Check(File.Exists(integrationFile) && File.ReadAllLines(integrationFile).Order().SequenceEqual(integration),"unexpected adapter path");
        Check(nativeWrites.All(x=>x.StartsWith("LocalAnimation.Commit -> ") && x.Contains(".Havok.")),"store outside pose");
        var reviewed=File.ReadAllLines(Data("AllowedHost.txt")).ToHashSet(StringComparer.Ordinal);
        var imports=references.Concat(api).Concat(nativeWrites).ToArray();
        Check(reviewed.SetEquals(imports) && nativeWrites.Length==7,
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
        Console.WriteLine($"OK assembly audit {version}, 1 pose + 2 ground, zero footstep or game audio hooks (no game sound creation or game gain changes), {nativeWrites.Length} Havok component writes, 2 ground axis outputs. No packet, transform setter, key injection or native import references.");
    }
}
