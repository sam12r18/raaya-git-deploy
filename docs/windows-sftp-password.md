# Windows SFTP with password
The Servers / Host connections form supports SFTP / SSH with either the existing private key path or username + password. Password credentials use the same Windows DPAPI CurrentUser boundary, with a different opaque reference prefix; no password is stored in servers.json, command arguments, or project destination settings. Enter the password once; leaving the masked field blank for the exact saved host/account/port/method reuses the saved secret. Entering a replacement makes a fresh protected reference. Test Connection uses an in-memory lease for newly entered passwords; Save persists them. Existing FTP, FTPS and SSH private-key choices remain.

For password SSH, the independently verified SHA256 server host-key fingerprint is mandatory. In Linux, the administrator can obtain the Ed25519 host public-key fingerprint (if that is the advertised algorithm) with the read-only command:

    ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub -E sha256

For RSA or ECDSA hosts, identify the actual advertised host key and independently verify its corresponding public-key fingerprint. Do not copy a fingerprint from an unverified network or bypass a mismatch. SSH.NET checks the expected SHA256 during host-key verification before any password authentication; the existing pinned known-hosts check also continues to apply. An existing mismatched known-hosts pin does not silently reset. No remote file or shell action occurs while configuring a host. Project destinations and mappings remain independent of authentication.

Android already supports password or key through its encrypted platform secret store and independently verified SSH SHA256 fingerprint; no duplicate Android change is needed.

Validation: fake/DPAPI/policy tests added; Windows build and Test Connection UAT with a real authorized host remain required.
