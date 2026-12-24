using System.Diagnostics;

namespace RaayaGitDeploy.Infrastructure.GitCli;

/// <summary>Local structured subprocess execution, no shell and no inherited application credentials.</summary>
public sealed class ProjectTestProcess : IProjectTestProcess
{
    private static readonly string[] Inherited = ["PATH","Path","SystemRoot","WINDIR","TEMP","TMP","TMPDIR","USERPROFILE","HOME","APPDATA","LOCALAPPDATA","DOTNET_ROOT","DOTNET_ROOT(x86)","NUGET_PACKAGES","PROGRAMFILES","PROGRAMFILES(X86)","PATHEXT"];
    public async Task<int> ExecuteAsync(ProjectTestCommand command,IProgress<string>? output,CancellationToken token)
    {
        if(command.Executable is not ("php" or "node" or "dotnet"))throw new InvalidOperationException("Only built-in test runners are allowed.");
        var start=new ProcessStartInfo{FileName=ResolveExecutable(command.Executable,command.RepositoryRoot??command.WorkingDirectory),WorkingDirectory=command.WorkingDirectory,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in command.Arguments)start.ArgumentList.Add(arg);
        start.Environment.Clear();
        foreach(var key in Inherited)if(Environment.GetEnvironmentVariable(key) is { } value)start.Environment[key]=value;
        foreach(var (key,value) in command.Environment)start.Environment[key]=value;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var running=new Process{StartInfo=start};timeout.Token.ThrowIfCancellationRequested();
        if(!running.Start())throw new InvalidOperationException("Could not start the configured test runner.");
        using var registration=timeout.Token.Register(()=>{try{if(!running.HasExited)running.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
        var stdout=ReadAsync(running.StandardOutput,output,timeout.Token);var stderr=ReadAsync(running.StandardError,output,timeout.Token);
        await running.WaitForExitAsync(timeout.Token);await Task.WhenAll(stdout,stderr);timeout.Token.ThrowIfCancellationRequested();return running.ExitCode;
    }
    private static async Task ReadAsync(StreamReader reader,IProgress<string>? output,CancellationToken token)
    {
        var buffer=new char[4096];int read;
        while((read=await reader.ReadAsync(buffer.AsMemory(),token))>0)output?.Report(new string(buffer,0,read));
    }
    private static string ResolveExecutable(string name,string repositoryRoot)
    {
        var executable=OperatingSystem.IsWindows()?name+".exe":name;
        foreach(var entry in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries))
        {
            var directory=entry.Trim().Trim('"');if(!Path.IsPathFullyQualified(directory))continue;
            var candidate=Path.GetFullPath(Path.Combine(directory,executable));
            var relative=Path.GetRelativePath(Path.GetFullPath(repositoryRoot),candidate);
            if(!Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))continue;
            if(File.Exists(candidate))return candidate;
        }
        throw new InvalidOperationException($"'{name}' was not found on PATH. Install or configure the local test runner first.");
    }
}
