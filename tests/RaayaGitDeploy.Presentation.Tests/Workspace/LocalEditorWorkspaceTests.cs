using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class LocalEditorWorkspaceTests
{
    [Fact]
    public void SameNameInDifferentFoldersHasDistinctAuthorityAndIndependentSave()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            Directory.CreateDirectory(Path.Combine(root,"src"));Directory.CreateDirectory(Path.Combine(root,"other"));
            File.WriteAllText(Path.Combine(root,"src","index.js"),"one");
            File.WriteAllText(Path.Combine(root,"other","index.js"),"two");
            var workspace=new LocalEditorWorkspace(root);
            var one=workspace.Open("src/index.js");var two=workspace.Open("other/index.js");
            Assert.NotEqual(one.Id,two.Id);Assert.Same(one,workspace.Open("src/index.js"));Assert.Equal(2,workspace.Documents.Count);
            Assert.Equal("one",File.ReadAllText(Path.Combine(root,"src","index.js")));
            Assert.Equal("two",File.ReadAllText(Path.Combine(root,"other","index.js")));
            workspace.Get(one.Id).File.Save("changed one");
            Assert.Equal("changed one",File.ReadAllText(Path.Combine(root,"src","index.js")));
            Assert.Equal("two",File.ReadAllText(Path.Combine(root,"other","index.js")));
            workspace.Get(two.Id).File.VerifyUnchanged();
            File.WriteAllText(Path.Combine(root,"other","index.js"),"external");
            Assert.Throws<InvalidOperationException>(()=>workspace.Get(two.Id).File.VerifyUnchanged());
            Assert.Throws<InvalidOperationException>(()=>workspace.Get(two.Id).File.Save("overwrite"));
            Assert.Equal("external",File.ReadAllText(Path.Combine(root,"other","index.js")));
            workspace.Close(one.Id);Assert.Throws<InvalidOperationException>(()=>workspace.Get(one.Id));
            Assert.Equal(two,Assert.Single(workspace.Documents));
            Assert.Throws<InvalidOperationException>(()=>workspace.Get("../other/index.js"));
        }finally{Directory.Delete(root,true);}
    }
    [Fact]
    public void BoundsAndUnsafePathsNeverCreateDocumentAuthority()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var workspace=new LocalEditorWorkspace(root);
            Assert.Throws<InvalidOperationException>(()=>workspace.Open("../outside.txt"));
            File.WriteAllBytes(Path.Combine(root,"binary"),[0,255,1]);
            Assert.ThrowsAny<Exception>(()=>workspace.Open("binary"));
            Assert.Empty(workspace.Documents);
            for(var i=0;i<LocalEditorWorkspace.MaximumDocuments;i++){
                File.WriteAllText(Path.Combine(root,$"{i}.txt"),"text");workspace.Open($"{i}.txt");
            }
            File.WriteAllText(Path.Combine(root,"overflow.txt"),"text");
            Assert.Throws<InvalidOperationException>(()=>workspace.Open("overflow.txt"));
            Assert.Equal(LocalEditorWorkspace.MaximumDocuments,workspace.Documents.Count);
            var first=workspace.Documents[0];workspace.Close(first.Id);
            Assert.NotNull(workspace.Open("overflow.txt"));
            Assert.Equal("text",File.ReadAllText(Path.Combine(root,"overflow.txt")));
        }finally{Directory.Delete(root,true);}
    }
}
