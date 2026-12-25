using Microsoft.Extensions.DependencyInjection;
using RaayaGitDeploy.App.Services;
using RaayaGitDeploy.Core.Commands;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Core.Git;
using RaayaGitDeploy.Core.Terminal;
using RaayaGitDeploy.Infrastructure.Commands;
using RaayaGitDeploy.Infrastructure.Deployment;
using RaayaGitDeploy.Infrastructure.GitCli;
using RaayaGitDeploy.Infrastructure.Terminal;
using RaayaGitDeploy.Presentation.Commands;
using RaayaGitDeploy.Presentation.Deployment;
using RaayaGitDeploy.Presentation.Terminal;
using RaayaGitDeploy.Presentation.Workspace;

namespace RaayaGitDeploy.App.Bootstrap;

public static class ServiceRegistration
{
    public static IServiceCollection AddRaayaGitDeployServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IGitProcessRunner, GitProcessRunner>();
        services.AddSingleton<IGitRepositoryService, GitRepositoryService>();
        services.AddSingleton<IGitMutationService, GitMutationService>();
        services.AddSingleton<IGitUpdateService, GitUpdateService>();
        services.AddTransient<ITerminalProcessAdapter, WindowsConPtyProcessAdapter>();
        services.AddTransient<ITerminalSessionFactory>(provider => new ConPtyTerminalSessionFactory(() => provider.GetRequiredService<ITerminalProcessAdapter>()));
        services.AddTransient<TerminalViewModel>();
        services.AddSingleton<ISavedCommandStore>(_ => new JsonSavedCommandStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaayaGitDeploy", "commands.json")));
        services.AddTransient<ICommandExecutionService>(_ => new TerminalCommandExecutionService(new ConPtyTerminalSessionFactory(() => new PowerShellProcessAdapter())));
        services.AddTransient<CommandsViewModel>();

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RaayaGitDeploy");
        services.AddSingleton<ILastRepositoryStore>(_ => new JsonLastRepositoryStore(Path.Combine(appData, "workspace.json")));
        services.AddSingleton<IServerProfileStore>(_ => new JsonServerProfileStore(Path.Combine(appData, "servers.json")));
        services.AddSingleton<IDeploymentHistoryStore>(_ => new JsonDeploymentHistoryStore(Path.Combine(appData, "deployment-history.json")));
        services.AddTransient<DeploymentBaselineService>();
        services.AddTransient<DeploymentBaselineOnboardingService>();
        services.AddSingleton<IHostKeyVerifier>(_ => new TofuHostKeyVerifier(Path.Combine(appData, "known-hosts")));
        services.AddSingleton<ISshHostKeyProbe,SshHostKeyProbe>();
        services.AddTransient<ISftpClientAdapter>(_ => throw new InvalidOperationException("Resolve SFTP adapters through the profile factory."));
        services.AddSingleton(_ => new DesktopFtpCredentialStore(Path.Combine(appData, "ftp-credentials")));
        services.AddSingleton<IRemoteTransport>(provider =>
        {
            var credentials=provider.GetRequiredService<DesktopFtpCredentialStore>();
            var sftp = new SftpRemoteTransport(async (profile,ct)=>
            {
                var password=profile.AuthenticationMode==ServerAuthenticationMode.SshPassword
                    ?(await credentials.ResolveAsync(profile,ct).ConfigureAwait(false)).Password:null;
                return new SshNetSftpClientAdapter(profile,password);
            },provider.GetRequiredService<IHostKeyVerifier>());
            var ftp = new FtpRemoteTransport(profile => new FluentFtpClientAdapter(profile.FtpsCertificateSha256, profile.FtpsCertificateAutoPinned), provider.GetRequiredService<DesktopFtpCredentialStore>(), provider.GetRequiredService<IServerProfileStore>());
            return new RemoteTransportRouter(new Dictionary<ServerTransportKind, IRemoteTransport>
            {
                [ServerTransportKind.Sftp] = sftp,
                [ServerTransportKind.Ftp] = ftp,
                [ServerTransportKind.Ftps] = ftp
            });
        });
        services.AddSingleton<IRemoteBlobReader>(provider=>(IRemoteBlobReader)provider.GetRequiredService<IRemoteTransport>());
        services.AddTransient<DesktopCommitPublicationService>();
        services.AddTransient<DeploymentQueueViewModel>();
        services.AddTransient<ServersViewModel>();
        services.AddTransient<DeploymentPlanner>();
        services.AddTransient<DeploymentDryRunViewModel>();
        services.AddTransient<DeploymentExecutor>();
        services.AddTransient<DeploymentWorkspaceViewModel>();
        services.AddTransient<RepositoryWorkspaceViewModel>();
        services.AddTransient<RepositoryCommitWorkflow>();
        return services;
    }
}
