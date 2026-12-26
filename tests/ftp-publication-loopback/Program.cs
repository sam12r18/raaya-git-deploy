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

// Actual FluentFTP STOR over explicit TLS: shorter and zero-length writes must
// truncate the synthetic existing file. Core workspace must complete both reviews.
var profile=ServerProfilePolicy.Create("fixture","Loopback","127.0.0.1",int.Parse(args[0]),"fixture","/public_html","fixture",
    ServerTransportKind.Ftps,ftpsCertificateSha256:args[1]) with{UsesProjectDestination=true};
var transport=new FtpRemoteTransport(_=>new FluentFtpClientAdapter(args[1]),new FixtureCredentialResolver());
var workspace=new RemoteProjectFileWorkspace(profile,transport,_=>Task.FromResult(profile));
using var saveCt=new CancellationTokenSource(TimeSpan.FromSeconds(50));
foreach(var replacement in new[]{"P=x",""})
{
    var original=await workspace.OpenAsync("/public_html/.env",saveCt.Token);
    var review=workspace.PrepareReview(original,replacement);
    workspace.ConfirmFirstReview(review);
    var result=await workspace.SaveReviewedAsync(review,replacement,true,saveCt.Token);
    var saved=await workspace.OpenAsync("/public_html/.env",saveCt.Token);
    if(result!=RemoteEditorSaveState.Verified||saved.Text!=replacement)
        throw new InvalidOperationException("FTPS reviewed direct write/readback mismatch.");
    Console.WriteLine("PASS direct FTPS STOR and exact readback, length "+replacement.Length);
}
sealed class FixtureCredentialResolver:IFtpCredentialResolver
{
    public ValueTask<FtpCredential> ResolveAsync(ServerProfile profile,CancellationToken ct)=>ValueTask.FromResult(new FtpCredential("fixture","fixture"));
}
