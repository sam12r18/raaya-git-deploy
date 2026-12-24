namespace RaayaGitDeploy.Core.Git;

public sealed record CommitGraphLine(int FromLane, double FromY, int ToLane, double ToY, int ColorIndex);
public sealed record CommitGraphRow(int NodeLane, int NodeColorIndex, int LaneCount, IReadOnlyList<CommitGraphLine> Lines)
{
    public static CommitGraphRow Empty { get; } = new(0,0,1,[]);
    public double Width => 10 + LaneCount * 13;
}

/// <summary>Builds graph edges from real parent SHAs in child-before-parent order. A line extending
/// past the last visible row represents an older parent outside the history window.</summary>
public static class CommitGraphLayout
{
    private sealed record Lane(string Sha, int Color);

    public static IReadOnlyList<GitCommitInfo> Build(IReadOnlyList<GitCommitInfo> commits)
    {
        var active = new List<Lane>();
        var graph = new List<CommitGraphRow>(commits.Count);
        int color = 0, maxLanes = 1;
        foreach (var commit in commits)
        {
            var before = active.ToArray();
            int node = active.FindIndex(lane => lane.Sha == commit.Sha);
            bool alreadyActive = node >= 0;
            if (!alreadyActive)
            {
                node = active.Count;
                active.Add(new(commit.Sha,color++));
            }
            int nodeColor = active[node].Color;
            active.RemoveAt(node);
            var parents = commit.ParentShas.Distinct(StringComparer.Ordinal).ToArray();
            int insertion = Math.Min(node,active.Count);
            for (int p=0; p<parents.Length; p++)
                if (!active.Any(lane => lane.Sha == parents[p]))
                    active.Insert(insertion++,new(parents[p],p==0?nodeColor:color++));
            var lines = new List<CommitGraphLine>();
            for (int i=0; i<before.Length; i++)
            {
                if (alreadyActive && i==node) lines.Add(new(i,0,node,.5,nodeColor));
                else
                {
                    var next = active.FindIndex(lane => lane.Sha == before[i].Sha);
                    if (next>=0) lines.Add(new(i,0,next,1,before[i].Color));
                }
            }
            foreach (var parent in parents)
            {
                int next = active.FindIndex(lane => lane.Sha == parent);
                lines.Add(new(node,.5,next,1,active[next].Color));
            }
            var count=Math.Max(node+1,Math.Max(before.Length,active.Count));
            maxLanes=Math.Max(maxLanes,count);
            graph.Add(new(node,nodeColor,count,lines));
        }
        // Every row uses the same subject-column origin; visual edges line up between rows.
        return commits.Select((commit,index)=>commit with {Graph=graph[index] with {LaneCount=maxLanes}}).ToArray();
    }
}
