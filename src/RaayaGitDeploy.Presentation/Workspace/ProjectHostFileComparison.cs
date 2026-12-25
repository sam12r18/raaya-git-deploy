using System.Text;
using RaayaGitDeploy.Core.Deployment;

namespace RaayaGitDeploy.Presentation.Workspace;

public enum HostFileComparisonKind { Equal, Different, Missing, Binary, LocalTooLarge, RemoteTooLarge, Unverifiable, Unmapped, AccessDenied }
public sealed record HostFileComparison(HostFileComparisonKind Kind,string RemotePath,string Detail,string Diff="");

/// <summary>Compares a bounded local text snapshot to the actual mapped host file. No writes.</summary>
public static class ProjectHostFileComparison
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static async Task<HostFileComparison> CompareAsync(string root,string relative,ServerProfile target,
        IReadOnlyList<string> exclusions,IRemoteFolderBrowser folders,IRemoteFilePreviewReader reader,CancellationToken ct)
    {
        if(ProjectFileBrowser.IsSensitivePath(relative))
            throw new InvalidOperationException("Sensitive paths cannot be compared with the host.");
        var file=ProjectFileBrowser.ValidateFile(root,relative);
        var plan=new DeploymentPlanner().Plan(root,target,[new DeploymentQueueItem(relative,DeploymentQueueSource.ProjectBrowser)],dryRun:true,exclusions:exclusions);
        var operation=plan.Operations.Single();
        if(operation.Kind!=DeploymentOperationKind.Upload||string.IsNullOrWhiteSpace(operation.RemotePath))
            return new(HostFileComparisonKind.Unmapped,string.Empty,"This file is excluded or has no valid project destination mapping.");
        var remotePath=operation.RemotePath;
        async Task<RemoteFilePreview> Local()
        {
            _=ProjectFileBrowser.ValidateFile(root,relative);
            await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,8192,true);
            if(stream.Length>BoundedFilePreview.Limit)return new(RemoteFilePreviewKind.TooLarge);
            return await BoundedFilePreview.ReadAsync(stream,ct).ConfigureAwait(false);
        }
        var local=await Local().ConfigureAwait(false);
        if(local.Kind==RemoteFilePreviewKind.TooLarge)return new(HostFileComparisonKind.LocalTooLarge,remotePath,"Local file exceeds the 256 KiB comparison limit.");
        var parent=remotePath[..Math.Max(1,remotePath.LastIndexOf('/'))];
        _=await MappingFolderPaths.ListVerifiedRemoteAsync(folders,target,parent,ct).ConfigureAwait(false);
        var remote=await reader.ReadFilePreviewAsync(target,remotePath,ct).ConfigureAwait(false);
        if(remote.Kind==RemoteFilePreviewKind.AccessDenied)return new(HostFileComparisonKind.AccessDenied,remotePath,"The host denied permission to read the mapped file.");
        if(remote.Kind==RemoteFilePreviewKind.Missing)return new(HostFileComparisonKind.Missing,remotePath,"The file is missing from the verified remote folder listing.");
        if(remote.Kind==RemoteFilePreviewKind.TooLarge)return new(HostFileComparisonKind.RemoteTooLarge,remotePath,"Remote file exceeds the 256 KiB comparison limit.");
        if(remote.Kind!=RemoteFilePreviewKind.Content||remote.Bytes is null||local.Bytes is null)
            return new(HostFileComparisonKind.Unverifiable,remotePath,"The host did not verify a regular readable file. It may be a folder, a link, an inaccessible or ambiguous entry.");
        var again=await Local().ConfigureAwait(false);
        if(again.Bytes is null||!again.Bytes.AsSpan().SequenceEqual(local.Bytes))
            throw new InvalidOperationException("The local file changed during comparison. Compare again.");
        var equal=local.Bytes.AsSpan().SequenceEqual(remote.Bytes);
        if(!TryText(local.Bytes,out var localText)||!TryText(remote.Bytes,out var remoteText))
            return new(HostFileComparisonKind.Binary,remotePath,equal?"Binary or unsupported text; bytes are identical.":"Binary or unsupported text; bytes differ. Text diff unavailable.");
        if(equal)return new(HostFileComparisonKind.Equal,remotePath,"The local and host file bytes are identical.");
        return new(HostFileComparisonKind.Different,remotePath,
            localText==remoteText?"Bytes differ only in text encoding marker or line endings.":"The local and actual host contents differ.",
            CreateDiff(remoteText,localText));
    }

    private static bool TryText(byte[] bytes,out string text)
    {
        text="";
        try
        {
            var bom=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf});
            text=Utf8.GetString(bytes,bom?3:0,bytes.Length-(bom?3:0));
            if(text.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t')))return false;
            text=text.Replace("\r\n","\n",StringComparison.Ordinal);
            return !text.Contains('\r');
        }
        catch(DecoderFallbackException){return false;}
    }

    // Trim common leading/trailing lines; exact LCS for a bounded changed region,
    // otherwise give a readable bounded replacement block instead of unbounded work.
    public static string CreateDiff(string host,string local)
    {
        if(host==local)return "Text lines are identical; byte representation differs.";
        var old=host.Split('\n');var fresh=local.Split('\n');
        var start=0;
        while(start<old.Length&&start<fresh.Length&&old[start]==fresh[start])start++;
        var tail=0;
        while(tail<old.Length-start&&tail<fresh.Length-start&&old[old.Length-1-tail]==fresh[fresh.Length-1-tail])tail++;
        var m=old.Length-start-tail;var n=fresh.Length-start-tail;
        var result=new StringBuilder("--- HOST (actual remote file)\n+++ LOCAL (working file)\n");
        result.Append("@@ -").Append(start+1).Append(',').Append(m).Append(" +").Append(start+1).Append(',').Append(n).Append(" @@\n");
        const int cap=256*1024;
        bool Add(char prefix,string line)
        {
            if(result.Length+line.Length+2>cap)return false;
            result.Append(prefix).Append(line).Append('\n');return true;
        }
        if((long)(m+1)*(n+1)<=500000)
        {
            var lcs=new int[m+1,n+1];
            for(var i=m-1;i>=0;i--)
                for(var j=n-1;j>=0;j--)
                    lcs[i,j]=old[start+i]==fresh[start+j]?lcs[i+1,j+1]+1:Math.Max(lcs[i+1,j],lcs[i,j+1]);
            var a=0;var b=0;
            while(a<m||b<n)
            {
                bool ok;
                if(a<m&&b<n&&old[start+a]==fresh[start+b]){ok=Add(' ',old[start+a]);a++;b++;}
                else if(a<m&&(b==n||lcs[a+1,b]>=lcs[a,b+1]))ok=Add('-',old[start+a++]);
                else ok=Add('+',fresh[start+b++]);
                if(!ok){result.Append("\n[Diff display limit reached]");break;}
            }
        }
        else
        {
            result.Append("[Large changed block; shown as a bounded replacement]\n");
            for(var i=0;i<m;i++)if(result.Length+old[start+i].Length+2>cap/2||!Add('-',old[start+i])){result.Append("[Host excerpt truncated]\n");break;}
            for(var j=0;j<n;j++)if(!Add('+',fresh[start+j])){result.Append("[Local excerpt truncated]\n");break;}
        }
        return result.ToString();
    }
}
