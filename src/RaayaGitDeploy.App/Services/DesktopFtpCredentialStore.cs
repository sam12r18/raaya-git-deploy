using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text.Json;
using RaayaGitDeploy.Core.Deployment;
using RaayaGitDeploy.Infrastructure.Deployment;

namespace RaayaGitDeploy.App.Services;

/// <summary>Windows-only FTP/FTPS and SSH password boundary. Profile JSON contains an opaque reference only.</summary>
[SupportedOSPlatform("windows")]
public sealed class DesktopFtpCredentialStore(string directory) : IFtpCredentialResolver
{
    private const string Prefix = "ftp:";
    private const string SshPrefix = "ssh-password:";
    private readonly ConcurrentDictionary<string, ScopedSecret> _temporary = new();

    public static string NewReference() => Prefix + Guid.NewGuid().ToString("N");
    public static string NewSshPasswordReference()=>SshPrefix+Guid.NewGuid().ToString("N");
    private static bool IsFtpReference(string? reference)=>
        reference is not null&&reference.StartsWith(Prefix,StringComparison.Ordinal)&&Guid.TryParseExact(reference[Prefix.Length..],"N",out _);
    public static bool IsManagedReference(string? reference)=>IsFtpReference(reference)||ServerProfilePolicy.IsSshPasswordReference(reference);
    private static bool ReferenceMatchesAuthentication(ServerProfile profile)=>
        profile.Transport==ServerTransportKind.Sftp
            ? profile.AuthenticationMode==ServerAuthenticationMode.SshPassword&&ServerProfilePolicy.IsSshPasswordReference(profile.KeyReference)
            : (profile.Transport is ServerTransportKind.Ftp or ServerTransportKind.Ftps) &&
                profile.AuthenticationMode==ServerAuthenticationMode.ExternalCredentialReference&&IsFtpReference(profile.KeyReference);

    /// <summary>Indicates that a protected file is available; actual DPAPI decryption and account validation still happen at use.</summary>
    public bool HasSavedPassword(ServerProfile profile) =>
        ReferenceMatchesAuthentication(profile)&&File.Exists(GetPath(profile.KeyReference));

    public async Task SaveAsync(ServerProfile profile, string password, CancellationToken cancellationToken)
    {
        var secret = CreateSecret(profile, password);
        var path = GetPath(profile.KeyReference);
        Directory.CreateDirectory(directory);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(secret);
        try
        {
            var protectedBytes = ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser);
            // New immutable references mean a failed profile save cannot overwrite an existing credential.
            var temp = path + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, protectedBytes, cancellationToken);
                File.Move(temp, path, overwrite: false);
            }
            finally { File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public IDisposable UseTemporary(ServerProfile profile, string password)
    {
        var secret = CreateSecret(profile, password);
        _ = GetPath(profile.KeyReference);
        if (!_temporary.TryAdd(profile.KeyReference, secret))
            throw new InvalidOperationException("A test with this credential is already running.");
        return new TemporaryLease(_temporary, profile.KeyReference);
    }

    public async ValueTask<FtpCredential> ResolveAsync(ServerProfile profile, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(!ReferenceMatchesAuthentication(profile))throw new InvalidOperationException("The protected password reference does not match this authentication method.");
        var path = GetPath(profile.KeyReference);
        if (_temporary.TryGetValue(profile.KeyReference, out var temporary))
            return Validate(profile, temporary);
        if (!File.Exists(path)) throw new InvalidOperationException("No protected password is available. Enter the account password and save the connection.");
        var encrypted = await File.ReadAllBytesAsync(path, cancellationToken);
        var plaintext = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try
        {
            var secret = JsonSerializer.Deserialize<ScopedSecret>(plaintext)
                ?? throw new InvalidOperationException("The saved credential is invalid.");
            return Validate(profile, secret);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public void Delete(string reference)
    {
        if (IsManagedReference(reference)) File.Delete(GetPath(reference));
    }

    private string GetPath(string reference)
    {
        if (!IsManagedReference(reference))
            throw new InvalidOperationException("Enter a password to create a protected credential reference.");
        return Path.Combine(directory,ServerProfilePolicy.IsSshPasswordReference(reference)
            ?"ssh-"+reference[SshPrefix.Length..]+".dpapi":reference[Prefix.Length..]+".dpapi");
    }

    private static ScopedSecret CreateSecret(ServerProfile profile, string password)
    {
        if(!ReferenceMatchesAuthentication(profile))throw new InvalidOperationException("The protected password reference does not match this authentication method.");
        if(string.IsNullOrEmpty(password)||password.Length>8192)throw new ArgumentException("A valid account password is required.",nameof(password));
        return new ScopedSecret(profile.Host, profile.Port, profile.Username, profile.Transport, password);
    }

    private static FtpCredential Validate(ServerProfile profile, ScopedSecret secret)
    {
        if (!string.Equals(profile.Host, secret.Host, StringComparison.OrdinalIgnoreCase) ||
            profile.Port != secret.Port || profile.Username != secret.Username || profile.Transport != secret.Transport)
            throw new InvalidOperationException("The server address or account changed. Enter its password again.");
        return new FtpCredential(secret.Username, secret.Password);
    }

    private sealed record ScopedSecret(string Host, int Port, string Username, ServerTransportKind Transport, string Password);
    private sealed class TemporaryLease(ConcurrentDictionary<string, ScopedSecret> entries, string reference) : IDisposable
    {
        public void Dispose() => entries.TryRemove(reference, out _);
    }
}
