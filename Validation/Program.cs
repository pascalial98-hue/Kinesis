var output = Path.GetFullPath(args.Single());
Directory.CreateDirectory(output);
AssemblyAudit.CheckDll(output);

internal static class AssertMotion
{
    internal static string Data(string file) =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Data", file));

    internal static void Check(bool success, string message)
    {
        if (!success) throw new InvalidDataException(message);
    }
}
