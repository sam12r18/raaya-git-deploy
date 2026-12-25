# Windows SFTP with password
The Servers / Host connections form supports SFTP / SSH with either an existing private key path or username + password. Password credentials use the Windows DPAPI CurrentUser boundary, with a different opaque reference prefix; no password is stored in servers.json, command arguments, or project destination settings. Enter the password once; leaving the masked field blank for the exact saved host/account/port/method reuses the saved secret. Entering a replacement makes a fresh protected reference. Test Connection uses an in-memory lease for newly entered passwords; Save persists them. Existing FTP, FTPS and SSH private-key choices remain.

For a new password-SSH host, enter host, port, username and password. Test Connection or Save first observes the server's SHA256 host key in a separate SSH.NET key-exchange session containing no password or private key. The probe explicitly rejects trust and never authenticates; it does not run commands, list files or record the key. Review the shown endpoint, key algorithm, and fingerprint, then explicitly choose Trust this host key or Cancel. Compare with the Linux administrator through an independent trusted channel where possible. Cancel sends no password. A first-use observation is not proof of identity.

The optional Advanced host-key field accepts a manually verified fingerprint. It is compared with the automatically discovered key: mismatch blocks the connection. For example, an administrator can use the read-only command below for an Ed25519 host public key, or the actual advertised algorithm's equivalent:

    ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub -E sha256

No Linux shell command is required from the application user. Saved SHA256 known-host keys are reused across accounts on the exact same host and port; contradictory or changed known keys are blocked (no automatic replacement). The existing legacy known-hosts MD5 record is checked read-only during discovery and remains enforced during authentication. The authenticated SSH.NET password connection always rechecks the exact SHA256 key before sending credentials, using the same default host-key algorithms. Test success means the actual authenticated connection succeeded, not just discovery. Test does not save the connection or password; after explicit trust, existing known-host recording applies during a real test. Save persists the selected connection and its pin without an automatic upload.

Android already supports password or key through its encrypted platform secret store and independently verified SSH SHA256 fingerprint; no Android change here.

Validation: synthetic host-key policy/store tests added; Windows build and Test Connection UAT with a real authorized host remain required.
