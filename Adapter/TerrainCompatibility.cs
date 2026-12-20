// SPDX-License-Identifier: AGPL-3.0-or-later
using Dalamud.Plugin;
using System.Security.Cryptography;

namespace Kinesis;

internal sealed class TerrainCompatibility
{
    public const string Build = "2026.11.25.0000.0000";
    public const string Sha = "15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4";
    private readonly Task<string?> check;
    private readonly string baseDir;
    private long nextProbe;
    private bool fullProfile;
    internal string? Reason { get; private set; } = "正在确认客户端版本";
    public TerrainCompatibility()
    {
        var path = Environment.ProcessPath ?? "";
        baseDir = Path.GetDirectoryName(path) ?? "";
        check=Task.Run(()=>Verify(path));
    }
    private static string? Verify(string path)
    {
        try
        {
            if (!Path.GetFileName(path).Equals("ffxiv_dx11.exe",StringComparison.OrdinalIgnoreCase)) return "仅支持国服 DX11";
            string file = Path.Combine(Path.GetDirectoryName(path)!,"ffxivgame.ver");
            var version=File.ReadAllText(file).Trim();
            if(version!=Build) return $"客户端 {version} 尚未验证";
            using var fs = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if (!Convert.ToHexString(SHA256.HashData(fs)).Equals(Sha,StringComparison.Ordinal)) return "客户端文件已改变，暂停贴地";
            return null;
        }
        catch(Exception ex) { return "版本检查失败  " + ex.Message; }
    }
    internal bool Ready(IDalamudPluginInterface pi)
    {
        if(!check.IsCompletedSuccessfully) return false;
        if(check.Result!=null) { Reason=check.Result;return false; }
        var now=Environment.TickCount64;
        if(now>=nextProbe)
        {
            nextProbe=now+1000;
            fullProfile=File.Exists(Path.Combine(baseDir,"Lightwarden.addon64")) ||
                pi.InstalledPlugins.Any(p=>p.IsLoaded &&
                    (p.InternalName.Equals("Lightwarden",StringComparison.OrdinalIgnoreCase) ||
                     (p.InternalName.Equals("LivingWorld",StringComparison.OrdinalIgnoreCase) &&
                      (p.Version == null || p.Version < new Version(0,2,0,0)))));
        }
        Reason=fullProfile?"检测到旧版 Living World 或 Lightwarden，暂停贴地":null;
        return Reason==null;
    }
}
