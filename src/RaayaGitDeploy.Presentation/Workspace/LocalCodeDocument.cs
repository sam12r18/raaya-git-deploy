using System.Text;

namespace RaayaGitDeploy.Presentation.Workspace;

/// <summary>Existing local file only; exact baseline check before atomic replacement. Never copies historical text into a checkout.</summary>
public sealed class LocalCodeDocument
{
    public const int MaxBytes=256*1024;
    private static readonly UTF8Encoding Utf8=new(false,true);
    private byte[] _baseline;
    private readonly string _root;
    private readonly string _relative;
    private readonly bool _bom;
    private readonly bool _crlf;
    public string Text {get;private set;}
    private LocalCodeDocument(string root,string relative,byte[] baseline,string text,bool bom,bool crlf)
    { _root=root;_relative=relative;_baseline=baseline;Text=text;_bom=bom;_crlf=crlf; }
    private static byte[] Read(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>MaxBytes)throw new InvalidOperationException("Text editor limit is 256 KiB.");
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidOperationException("File changed while reading.");
        return bytes;
    }
    private static void ValidateText(string text)
    {
        if(text.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t')))
            throw new InvalidOperationException("Binary or unsupported text is not editable.");
    }
    public static LocalCodeDocument Open(string root,string relative)
    {
        var path=ProjectFileBrowser.ValidateFile(root,relative);
        var bytes=Read(path);var bom=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf});
        var text=Utf8.GetString(bytes,bom?3:0,bytes.Length-(bom?3:0));ValidateText(text);
        var crlf=text.Contains("\r\n",StringComparison.Ordinal);
        var normalized=text.Replace("\r\n","\n",StringComparison.Ordinal);
        if(normalized.Contains('\r')||(crlf&&text.Replace("\r\n","",StringComparison.Ordinal).Contains('\n')))
            throw new InvalidOperationException("Mixed or unsupported line endings; use the external editor.");
        return new(root,relative,bytes,normalized,bom,crlf);
    }
    public void VerifyUnchanged()
    {
        if(!Read(ProjectFileBrowser.ValidateFile(_root,_relative)).AsSpan().SequenceEqual(_baseline))
            throw new InvalidOperationException("File changed on disk. Reopen the working copy before continuing.");
    }
    public void Save(string newText)
    {
        ValidateText(newText);
        if(newText.Contains('\r'))throw new InvalidOperationException("Unexpected line endings from editor.");
        var encoded=Utf8.GetBytes(_crlf?newText.Replace("\n","\r\n",StringComparison.Ordinal):newText);
        if(encoded.Length+(_bom?3:0)>MaxBytes)throw new InvalidOperationException("Text editor limit is 256 KiB.");
        var bytes=_bom?new byte[]{0xef,0xbb,0xbf}.Concat(encoded).ToArray():encoded;
        var path=ProjectFileBrowser.ValidateFile(_root,_relative);
        if(!Read(path).AsSpan().SequenceEqual(_baseline))throw new InvalidOperationException("File changed on disk. Save refused; reopen the working copy.");
        if(newText==Text)return;
        var temp=Path.Combine(Path.GetDirectoryName(path)!, ".raaya-editor-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}
            if(ProjectFileBrowser.ValidateFile(_root,_relative)!=path||!Read(path).AsSpan().SequenceEqual(_baseline))
                throw new InvalidOperationException("File changed on disk. Save refused; reopen the working copy.");
            File.Replace(temp,path,null);
            _baseline=bytes;Text=newText;
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
