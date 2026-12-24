using FluentFTP;

namespace RaayaGitDeploy.Infrastructure.Deployment;

/// <summary>Match a single exact name from the already requested parent listing, not a physical server path prefix.</summary>
public static class FtpPublicationListing
{
    private static string Name(string path)=>path[(path.LastIndexOf('/')+1)..];
    public static bool HasExactName(string path,IEnumerable<FtpListItem> listing) =>
        listing.Any(item=>string.Equals(item.Name,Name(path),StringComparison.Ordinal)
            ||string.Equals(item.FullName,path,StringComparison.Ordinal));

    public static FtpListItem? FindExactFile(string path,IEnumerable<FtpListItem> listing)
    {
        var items=listing.Where(item=>string.Equals(item.Name,Name(path),StringComparison.Ordinal)
            ||string.Equals(item.FullName,path,StringComparison.Ordinal)).Take(2).ToArray();
        return items.Length==1&&items[0].Type==FtpObjectType.File?items[0]:null;
    }
}
