namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Native authority for an editor session: opaque ids never identify arbitrary paths.</summary>
public sealed class LocalEditorWorkspace(string root)
{
    public const int MaximumDocuments=12;
    public string Root {get;}=Path.GetFullPath(root);
    public sealed record Document(string Id,string Path,LocalCodeDocument File);
    private readonly List<Document> _documents=[];
    public IReadOnlyList<Document> Documents=>_documents.AsReadOnly();
    public Document? FindPath(string path)=>_documents.FirstOrDefault(d=>string.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase));
    public Document Get(string id)=>_documents.Single(d=>d.Id==id);
    public Document Open(string path)
    {
        if(FindPath(path) is {} opened)return opened;
        if(_documents.Count>=MaximumDocuments)throw new InvalidOperationException("Close a tab before opening another file (12 open files maximum).");
        var doc=new Document(Guid.NewGuid().ToString("N"),path,LocalCodeDocument.Open(Root,path));
        _documents.Add(doc);return doc;
    }
    public void Close(string id)=>_documents.Remove(Get(id));
}
