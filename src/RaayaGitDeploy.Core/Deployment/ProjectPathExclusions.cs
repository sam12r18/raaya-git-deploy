namespace RaayaGitDeploy.Core.Deployment;

/// <summary>Repository-relative literal path prefixes. A prefix never matches a sibling name.</summary>
public static class ProjectPathExclusions
{
    public static IReadOnlyList<string> Normalize(IEnumerable<string>? paths)
    {
        if(paths is null)return [];
        var values=new List<string>();
        foreach(var raw in paths)
        {
            if(string.IsNullOrWhiteSpace(raw))throw new ArgumentException("Exclusion paths cannot be empty.");
            var path=raw.Trim().Replace('\\','/').TrimEnd('/');
            if(path.Length==0||path.Length>4096||path.StartsWith('/')||path.Any(c=>char.IsControl(c)||c is ':' or '*' or '?' or '<' or '>' or '|' or '"')||
                path.Split('/').Any(s=>s is "" or "." or ".."||s.EndsWith(' ')||s.EndsWith('.')))
                throw new ArgumentException($"Exclusion must be a literal repository-relative file or folder: {raw}");
            if(!values.Contains(path,StringComparer.OrdinalIgnoreCase))values.Add(path);
            if(values.Count>200)throw new ArgumentException("A project supports at most 200 exclusion paths.");
        }
        return values.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string? Match(IReadOnlyList<string> normalizedRules,string relativePath)
    {
        var path=relativePath.Replace('\\','/');
        return normalizedRules.FirstOrDefault(rule=>path.Equals(rule,StringComparison.OrdinalIgnoreCase)||
            path.StartsWith(rule+"/",StringComparison.OrdinalIgnoreCase));
    }

    public static string Reason(string rule)=>$"Excluded by project rule: {rule}";
}
