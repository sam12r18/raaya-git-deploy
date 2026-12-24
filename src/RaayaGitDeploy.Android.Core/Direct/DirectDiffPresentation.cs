using System.Globalization;
using System.Text.RegularExpressions;

namespace RaayaGitDeploy.Android.Core.Direct;

public enum DirectGitHubFileDiffStatus
{
    Available, PatchUnavailable, PartialPatch, DisplayTruncated, FileNotFound, SearchIncomplete
}

public enum DirectDiffLineKind { Hunk, Added, Deleted, Context, Metadata }

/// <summary>Raw unified diff line (including its original prefix), with only justified line numbers.</summary>
public sealed record DirectDiffLine(DirectDiffLineKind Kind,int? OldLine,int? NewLine,string Text);

/// <summary>Ephemeral result for the opened diff only; File.Patch never contains patch text.</summary>
public sealed record DirectGitHubFileDiff(string CommitSha,string Path,DirectGitHubFile? File,
    DirectGitHubFileDiffStatus Status,IReadOnlyList<DirectDiffLine> Lines,bool IsPatchComplete,bool IsDisplayTruncated);

/// <summary>Pure analysis of GitHub's supplied patch. Never reconstructs missing hunks or lines.</summary>
public static class DirectDiffPresentation
{
    // Native mobile views cannot safely render a row for every line of an enormous diff.
    public const int MaxDisplayedLines=1000,MaxDisplayedCharacters=120_000,MaxLineCharacters=4096;
    private const int MaxAnalyzedCharacters=2_000_000,MaxAnalyzedLines=100_000;
    private static readonly Regex HunkPattern=new(@"\A@@ -([0-9]+)(?:,([0-9]+))? \+([0-9]+)(?:,([0-9]+))? @@(?:[ \t].*)?\r?\z",RegexOptions.CultureInvariant);

    public static DirectGitHubFileDiff Describe(string commitSha,DirectGitHubFile file,string? patch)
    {
        file=file with{Patch=null};
        if(string.IsNullOrEmpty(patch))
            return new(commitSha,file.Path,file,DirectGitHubFileDiffStatus.PatchUnavailable,[],false,false);

        var rows=new List<DirectDiffLine>();
        var source=patch.AsSpan(0,Math.Min(patch.Length,MaxAnalyzedCharacters));
        bool seenHunk=false,validHunk=false,invalid=false,displayTruncated=false,analysisTruncated=source.Length<patch.Length;
        long oldPosition=0,newPosition=0,oldRemaining=0,newRemaining=0,additions=0,deletions=0;
        var start=0;var displayedCharacters=0;var analyzedLines=0;bool previousNumberedLine=false;
        while(start<source.Length)
        {
            if(++analyzedLines>MaxAnalyzedLines){analysisTruncated=true;break;}
            var tail=source[start..];var separator=tail.IndexOf('\n');
            // If input was capped midway through a line, do not pretend its incomplete prefix is
            // an actual unified diff line. Normal terminal newlines also do not invent blank rows.
            if(separator<0&&source.Length<patch.Length){analysisTruncated=true;break;}
            var line=separator<0?tail:tail[..separator];
            start+=separator<0?tail.Length:separator+1;
            var kind=DirectDiffLineKind.Metadata;
            int? oldNumber=null,newNumber=null;
            bool numberedLine=false;

            if(line.StartsWith("@@".AsSpan(),StringComparison.Ordinal))
            {
                if(validHunk&&(oldRemaining!=0||newRemaining!=0))invalid=true;
                kind=DirectDiffLineKind.Hunk;
                validHunk=TryReadHunk(line,out oldPosition,out oldRemaining,out newPosition,out newRemaining);
                seenHunk=true;
                if(!validHunk)invalid=true;
            }
            else if(line.SequenceEqual("\\ No newline at end of file".AsSpan())||
                    line.SequenceEqual("\\ No newline at end of file\r".AsSpan()))
            {
                // A newline marker describes the preceding textual line and consumes no number.
                if(!previousNumberedLine)invalid=true;
            }
            else if(validHunk&&line.Length>0)
            {
                switch(line[0])
                {
                    case ' ' when oldRemaining>0&&newRemaining>0:
                        oldNumber=(int)oldPosition++;newNumber=(int)newPosition++;oldRemaining--;newRemaining--;
                        kind=DirectDiffLineKind.Context;numberedLine=true;break;
                    case '-' when oldRemaining>0:
                        oldNumber=(int)oldPosition++;oldRemaining--;deletions++;
                        kind=DirectDiffLineKind.Deleted;numberedLine=true;break;
                    case '+' when newRemaining>0:
                        newNumber=(int)newPosition++;newRemaining--;additions++;
                        kind=DirectDiffLineKind.Added;numberedLine=true;break;
                    default:invalid=true;break;
                }
            }
            else
            {
                // GitHub normally returns hunks without file headers. Full unified patches can
                // include these ordinary headers before the first hunk; they have no numbers.
                if(seenHunk||!(line.StartsWith("diff --git ".AsSpan(),StringComparison.Ordinal)||
                   line.StartsWith("index ".AsSpan(),StringComparison.Ordinal)||
                   line.StartsWith("--- ".AsSpan(),StringComparison.Ordinal)||
                   line.StartsWith("+++ ".AsSpan(),StringComparison.Ordinal)))invalid=true;
            }
            previousNumberedLine=numberedLine;

            // Display the original prefix of complete lines only, never slice an individual
            // line or skip a long line and falsely suggest that later content was adjacent.
            if(!displayTruncated)
            {
                if(rows.Count>=MaxDisplayedLines||line.Length>MaxLineCharacters||
                    displayedCharacters+line.Length>MaxDisplayedCharacters)displayTruncated=true;
                else
                {
                    rows.Add(new(kind,oldNumber,newNumber,line.ToString()));
                    displayedCharacters+=line.Length;
                }
            }
        }
        if(analysisTruncated)displayTruncated=true;
        var complete=seenHunk&&validHunk&&!invalid&&!analysisTruncated&&oldRemaining==0&&newRemaining==0&&
            additions==file.Additions&&deletions==file.Deletions;
        var status=displayTruncated?DirectGitHubFileDiffStatus.DisplayTruncated:
            complete?DirectGitHubFileDiffStatus.Available:DirectGitHubFileDiffStatus.PartialPatch;
        return new(commitSha,file.Path,file,status,rows.ToArray(),complete,displayTruncated);
    }

    private static bool TryReadHunk(ReadOnlySpan<char> line,out long oldStart,out long oldCount,out long newStart,out long newCount)
    {
        oldStart=oldCount=newStart=newCount=0;
        if(line.Length>MaxLineCharacters)return false;
        var match=HunkPattern.Match(line.ToString());
        if(!match.Success)return false;
        return ReadNumber(match.Groups[1],out oldStart)&&ReadCount(match.Groups[2],out oldCount)&&
            ReadNumber(match.Groups[3],out newStart)&&ReadCount(match.Groups[4],out newCount)&&
            (oldCount>0||newCount>0)&&ValidRange(oldStart,oldCount)&&ValidRange(newStart,newCount);
    }

    private static bool ReadNumber(Group group,out long value)=>
        long.TryParse(group.ValueSpan,NumberStyles.None,CultureInfo.InvariantCulture,out value)&&value<=int.MaxValue;
    private static bool ReadCount(Group group,out long value)
    {if(!group.Success){value=1;return true;}return ReadNumber(group,out value);}
    private static bool ValidRange(long start,long count)=>
        count==0||start>0&&start+count-1<=int.MaxValue;
}
