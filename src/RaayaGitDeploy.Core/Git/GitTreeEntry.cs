namespace RaayaGitDeploy.Core.Git;

public sealed record GitTreeEntry(string Path, string Mode, string ObjectType)
{
    public bool IsRegularFile => ObjectType == "blob" && Mode is "100644" or "100755";
}
