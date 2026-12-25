using System.Text;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.Presentation.Tests.Workspace;

public sealed class LocalCodeDocumentTests
{
    [Fact]
    public void PreserveBomAndNewlinesAndRejectExternalChange()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var path=Path.Combine(root,"src.js");var encoding=new UTF8Encoding(true);
            File.WriteAllText(path,"first\r\nsecond\r\n",encoding);
            var document=LocalCodeDocument.Open(root,"src.js");
            Assert.Equal("first\nsecond\n",document.Text);
            document.Save("edited\nsecond\n");
            Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("edited\r\nsecond\r\n")).ToArray(),File.ReadAllBytes(path));
            File.WriteAllText(path,"external");
            Assert.Throws<InvalidOperationException>(()=>document.Save("overwrite"));
            Assert.Equal("external",File.ReadAllText(path));
        } finally {Directory.Delete(root,true);}
    }

    [Fact]
    public void RejectUnsafeBinaryOversizeAndMixedLineEndings()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            File.WriteAllBytes(Path.Combine(root,"binary"),[0,255,1]);
            Assert.ThrowsAny<Exception>(()=>LocalCodeDocument.Open(root,"binary"));
            File.WriteAllText(Path.Combine(root,"large"),new string('x',LocalCodeDocument.MaxBytes+1));
            Assert.Throws<InvalidOperationException>(()=>LocalCodeDocument.Open(root,"large"));
            File.WriteAllText(Path.Combine(root,"mixed"),"one\r\ntwo\n");
            Assert.Throws<InvalidOperationException>(()=>LocalCodeDocument.Open(root,"mixed"));
            Directory.CreateDirectory(Path.Combine(root,".git"));File.WriteAllText(Path.Combine(root,".git","config"),"config");
            Assert.Throws<InvalidOperationException>(()=>LocalCodeDocument.Open(root,".git/config"));
            Assert.Throws<InvalidOperationException>(()=>LocalCodeDocument.Open(root,"../outside"));
            File.WriteAllText(Path.Combine(root,"safe"),"original");
            var document=LocalCodeDocument.Open(root,"safe");
            Assert.Throws<InvalidOperationException>(()=>document.Save(new string('x',LocalCodeDocument.MaxBytes+1)));
            Assert.Equal("original",File.ReadAllText(Path.Combine(root,"safe")));
        }finally{Directory.Delete(root,true);}
    }
}
