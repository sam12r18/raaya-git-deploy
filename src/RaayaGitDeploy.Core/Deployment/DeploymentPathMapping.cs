namespace RaayaGitDeploy.Core.Deployment;

/// <summary>A local folder prefix maps to a destination folder, stripping the local prefix.</summary>
public sealed record DeploymentPathMapping(string LocalPrefix, string RemoteDirectory);

public static class DeploymentPathMappings
{
    public static IReadOnlyList<DeploymentPathMapping> Parse(string text, string connectionRoot)
    {
        var rules = new List<DeploymentPathMapping>();
        foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split("=>", StringSplitOptions.TrimEntries);
            if (fields.Length != 2) throw new ArgumentException("Use one mapping per line: local/folder => /remote/folder");
            rules.Add(new DeploymentPathMapping(fields[0], fields[1]));
        }
        return Normalize(rules, connectionRoot);
    }

    public static IReadOnlyList<DeploymentPathMapping> Normalize(IEnumerable<DeploymentPathMapping>? rules, string connectionRoot)
    {
        var root = RemoteDirectory(connectionRoot);
        var normalized = new List<DeploymentPathMapping>();
        var localPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules ?? [])
        {
            var prefix = rule.LocalPrefix.Trim().Replace('\\','/').TrimEnd('/');
            if (prefix != "." && (prefix.Length == 0 || prefix.StartsWith('/') || prefix.Contains(':') ||
                prefix.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.Any(char.IsControl))))
                throw new ArgumentException("The local mapping prefix must be a repository-relative directory, or . for the repository root.");
            if (!localPrefixes.Add(prefix)) throw new ArgumentException($"Duplicate local folder mapping: {prefix}");
            var target = RemoteDirectory(rule.RemoteDirectory);
            if (root != "/" && target != root && !target.StartsWith(root + "/",StringComparison.Ordinal))
                throw new ArgumentException($"The mapped folder must remain inside the connection root: {target}");
            normalized.Add(new DeploymentPathMapping(prefix, target));
        }
        return normalized.OrderByDescending(rule=>rule.LocalPrefix == "."?0:rule.LocalPrefix.Length)
            .ThenBy(rule=>rule.LocalPrefix,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string Resolve(IReadOnlyList<DeploymentPathMapping> rules, string relativePath) =>
        TryResolve(rules, relativePath) ?? throw new InvalidOperationException($"No destination folder mapping for: {relativePath}.");

    /// <summary>Only a valid path without a matching rule returns null. Protected paths and invalid rules remain errors.</summary>
    public static string? TryResolve(IReadOnlyList<DeploymentPathMapping> rules, string relativePath)
    {
        var (destination, protectedReason) = ResolveForPlan(rules, relativePath);
        if (protectedReason is not null) throw new InvalidOperationException(protectedReason);
        return destination;
    }

    /// <summary>Classify protected files for a reviewable skip without assigning a remote destination.
    /// Malformed paths are still errors; the strict resolver above still rejects protected files.</summary>
    internal static (string? Destination, string? ProtectedReason) ResolveForPlan(
        IReadOnlyList<DeploymentPathMapping> rules, string relativePath)
    {
        var path = relativePath.Replace('\\','/');
        if (path.StartsWith('/') || path.Contains(':') || path.Split('/').Any(part => part is "" or "." or ".." || part.Any(char.IsControl)))
            throw new InvalidOperationException($"Invalid repository-relative mapping path: {path}");
        if (path.Split('/').Any(part => part.Equals(".git",StringComparison.OrdinalIgnoreCase) ||
            part.Equals(".env",StringComparison.OrdinalIgnoreCase) || part.StartsWith(".env.",StringComparison.OrdinalIgnoreCase)))
            return (null, $"Protected local path cannot be deployed through a folder mapping: {path}");
        foreach(var rule in rules)
        {
            string? remainder = rule.LocalPrefix == "." ? path :
                path.StartsWith(rule.LocalPrefix + "/",StringComparison.OrdinalIgnoreCase) ? path[(rule.LocalPrefix.Length+1)..] : null;
            if (string.IsNullOrEmpty(remainder)) continue;
            return (rule.RemoteDirectory.TrimEnd('/') + "/" + remainder, null);
        }
        return (null, null);
    }

    public static string RemoteDirectory(string input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var path=input.Trim().Replace('\\','/');
        if(!path.StartsWith('/') || path.Split('/').Any(part=>part is "." or ".." || part.Any(char.IsControl)))
            throw new ArgumentException("Remote mapping folders must be absolute paths visible to the connected FTP/SFTP account.");
        var segments = path.Split('/',StringSplitOptions.RemoveEmptyEntries);
        return segments.Length==0?"/":"/"+string.Join('/',segments);
    }
}
