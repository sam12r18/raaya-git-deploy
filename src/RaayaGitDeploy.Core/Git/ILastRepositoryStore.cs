namespace RaayaGitDeploy.Core.Git;

public interface ILastRepositoryStore
{
    Task<string?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(string repositoryPath, CancellationToken cancellationToken);
}
