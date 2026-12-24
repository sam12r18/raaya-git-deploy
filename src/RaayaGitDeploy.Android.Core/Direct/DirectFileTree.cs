namespace RaayaGitDeploy.Android.Core.Direct;

public sealed record DirectFileTreeNode(string Name,string Path,bool IsFolder,int FileCount,IReadOnlyList<DirectFileTreeNode> Children);
public static class DirectFileTree
{
    private sealed class Node(string name,string path,bool folder)
    {
        public string Name { get; }=name;
        public string Path { get; }=path;
        public bool Folder { get; }=folder;
        public Dictionary<(string,bool),Node> Children { get; }=[];
    }

    public static IReadOnlyList<DirectFileTreeNode> Build(IEnumerable<string> paths)
    {
        var root=new Node("","",true);
        foreach(var path in paths.Distinct(StringComparer.Ordinal))
        {
            if(string.IsNullOrEmpty(path))continue;
            var parts=path.Split('/');
            var parent=root;var prefix="";
            for(int i=0;i<parts.Length;i++)
            {
                var name=parts[i];prefix=i==0?name:prefix+"/"+name;
                var folder=i<parts.Length-1;var key=(name,folder);
                if(!parent.Children.TryGetValue(key,out var child))parent.Children[key]=child=new Node(name,prefix,folder);
                parent=child;
            }
        }
        return Freeze(root);
    }

    private static IReadOnlyList<DirectFileTreeNode> Freeze(Node node)=>node.Children.Values
        .OrderBy(x=>x.Folder?0:1).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Name,StringComparer.Ordinal)
        .Select(x=>{var children=Freeze(x);return new DirectFileTreeNode(x.Name,x.Path,x.Folder,x.Folder?children.Sum(c=>c.FileCount):1,children);}).ToArray();
}
