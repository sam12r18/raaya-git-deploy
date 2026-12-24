using RaayaGitDeploy.Core.Git;
using System.Security.Cryptography;
using System.Text.Json;

namespace RaayaGitDeploy.Infrastructure.GitCli;

public enum ProjectTestRunner { Laravel, Node, DotNet }
public enum ProjectTestState { Passed, Failed, Cancelled, Unverified }

public sealed record ProjectTestRule(string Id, string Name, ProjectTestRunner Runner, string WorkingDirectory,
    string TestDirectory, IReadOnlyList<string> Suffixes, string? DotNetTarget)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Fingerprint => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this))));
    public override string ToString() => Name;

    public static ProjectTestRule Normalize(ProjectTestRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Id) || rule.Id.Length > 64 || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 100 || !Enum.IsDefined(rule.Runner))
            throw new InvalidOperationException("Enter a valid test rule name and runner.");
        var working = TestPath.Normalize(rule.WorkingDirectory, allowRoot:true);
        var directory = TestPath.Normalize(rule.TestDirectory, allowRoot:true);
        var suffixes = (rule.Suffixes ?? []).Select(x=>x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (suffixes.Length is 0 or > 12 || suffixes.Any(s=>s.Length is 0 or > 48 || !s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-')))
            throw new InvalidOperationException("Enter literal filename suffixes, one per line (e.g. Test.php or .test.mjs). No shell operators or wildcards.");
        if (rule.Runner==ProjectTestRunner.Laravel&&suffixes.Any(s=>!s.EndsWith(".php",StringComparison.OrdinalIgnoreCase)) ||
            rule.Runner==ProjectTestRunner.Node&&suffixes.Any(s=>!new[]{".js",".mjs",".cjs"}.Any(ext=>s.EndsWith(ext,StringComparison.OrdinalIgnoreCase))) ||
            rule.Runner==ProjectTestRunner.DotNet&&suffixes.Any(s=>!s.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Test suffixes must match the selected runner's file type.");
        string? dotnet=null;
        if(rule.Runner==ProjectTestRunner.DotNet)
        {
            dotnet=TestPath.Normalize(rule.DotNetTarget??"",allowRoot:false);
            if(!new[]{".csproj",".sln",".slnx"}.Any(ext=>dotnet.EndsWith(ext,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Choose a specific .csproj, .sln or .slnx relative to the working directory.");
        }
        return rule with{Name=rule.Name.Trim(),WorkingDirectory=working,TestDirectory=directory,Suffixes=suffixes,DotNetTarget=dotnet};
    }
}

public sealed record ProjectTestCommand(string Executable,IReadOnlyList<string> Arguments,string WorkingDirectory,IReadOnlyDictionary<string,string> Environment,string? RepositoryRoot=null)
{
    public string Display => Executable + " " + string.Join(" ",Arguments.Select(value=>"'"+value.Replace("'","''",StringComparison.Ordinal)+"'"));
}

public sealed record ProjectTestPlan(GitRepositoryContext Context,IReadOnlyList<string> SelectedCommits,ProjectTestRule Rule,bool FullSuite,
    IReadOnlyList<string> TestPaths,IReadOnlyList<ProjectTestCommand> Commands,string SafetyFingerprint)
{
    public string Display => string.Join(System.Environment.NewLine,Commands.Select(c=>c.Display));
}

public sealed record ProjectTestRunRecord(string RuleId,string RuleName,string RuleFingerprint,string TestedHead,IReadOnlyList<string> SelectedCommits,
    bool FullSuite,DateTimeOffset StartedAt,DateTimeOffset FinishedAt,ProjectTestState State,int? ExitCode,IReadOnlyList<string> TestPaths,IReadOnlyList<string> Commands)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => $"{State} · HEAD {TestedHead[..Math.Min(8,TestedHead.Length)]} · {FinishedAt.ToLocalTime():yyyy-MM-dd HH:mm}" + (ExitCode is int exit ? $" · exit {exit}" : "");
}

internal static class TestPath
{
    internal static string Normalize(string input,bool allowRoot)
    {
        var value=input?.Trim().Replace('\\','/')??"";
        if(allowRoot&&value==".")return ".";
        if(string.IsNullOrWhiteSpace(value)||Path.IsPathRooted(value)||value.Contains(':')||value.Any(char.IsControl)||value.IndexOfAny(['*','?','"','<','>','|'])>=0||
            value.Split('/').Any(s=>s is "" or "." or ".."||s.TrimEnd(' ','.')!=s||s.Equals(".git",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Use a regular repository-relative path; . means its root. Git metadata and traversal are not allowed.");
        return value;
    }
    internal static string Combine(string left,string right)=>left=="."?right:right=="."?left:$"{left}/{right}";
    internal static string Resolve(string root,string relative,bool directory)
    {
        var path=Path.GetFullPath(root);
        if(!Directory.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Repository root is unavailable or a symbolic link.");
        var normalized=Normalize(relative,directory);
        if(normalized!=".")foreach(var part in normalized.Split('/'))
        {
            path=Path.Combine(path,part);
            if(!File.Exists(path)&&!Directory.Exists(path))throw new InvalidOperationException($"Test path is missing: {relative}");
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("Test paths cannot use symbolic links or junctions.");
        }
        if(directory?!Directory.Exists(path):!File.Exists(path))throw new InvalidOperationException($"Wrong test path type: {relative}");
        return path;
    }
    internal static bool Within(string directory,string path)=>directory=="."||path.StartsWith(directory+"/",OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
}
