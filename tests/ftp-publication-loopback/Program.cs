using RaayaGitDeploy.Infrastructure.Deployment;
using RaayaGitDeploy.Core.Deployment;

foreach (var (path, expected, content) in new (string,RemoteBlobReadKind,string?)[]
{
    ("/public_html/index.php", RemoteBlobReadKind.Content, "data"),
    ("/public_html/second.php", RemoteBlobReadKind.Content, "evil"),
    ("/public_html/missing.php", RemoteBlobReadKind.Missing, null)
})
{
    await using var adapter=new FluentFtpClientAdapter(args[1]);
    using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(15));
    await adapter.ConnectAsync("127.0.0.1",int.Parse(args[0]),new FtpCredential("fixture","fixture"),true,ct.Token);
    var result=await adapter.ReadBlobAsync(path,4,ct.Token);
    if(result.Kind!=expected || (content is not null && (result.Bytes is null||System.Text.Encoding.UTF8.GetString(result.Bytes)!=content)))
        throw new InvalidOperationException("Unexpected comparison result: "+path+" "+result.Kind);
    Console.WriteLine("PASS "+path+" "+result.Kind);
}
